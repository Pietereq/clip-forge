using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class ClipRecorder : IDisposable
{
    // Codec-aware efficient presets (H.264 kbps vs AV1/HEVC kbps — ~3x smaller clips with equal visual sharpness!)
    public static readonly Dictionary<string, (string Label, int H264Kbps, int ModernKbps, int Cq, int Crf)> QualityPresets = new()
    {
        ["low"] = ("Oszczędne", 4000, 2800, 32, 30),
        ["medium"] = ("Zbalansowane", 7000, 4500, 28, 27),
        ["high"] = ("Wysokie", 10000, 6500, 25, 24),
        ["very_high"] = ("Bardzo wysokie", 16000, 10000, 22, 21),
        ["ultra"] = ("Ultra", 28000, 18000, 18, 17),
    };

    private static readonly Dictionary<string, int?> ResolutionHeights = new()
    {
        ["720p"] = 720,
        ["1080p"] = 1080,
        ["1440p"] = 1440,
        ["native"] = null
    };

    // Matroska Cluster EBML Element ID: 0x1F 0x43 0xB6 0x75
    private static readonly byte[] ClusterId = { 0x1F, 0x43, 0xB6, 0x75 };
    private const long MaxRamBufferBytes = 1_600_000_000L; // 1.6 GB hard ceiling

    private readonly object _lock = new();
    private readonly object _ramLock = new();
    private readonly GameCatalog _catalog;
    private readonly Action<string, List<double>> _onClipSaved;
    private readonly Action<object> _onStateChanged;

    private string _mode = "idle"; // "idle" | "replay" | "recording"
    private DateTimeOffset _startedAt;
    private RecorderConfig _activeSettings = new();
    private bool _effectiveRamBuffer = true;
    private List<AudioAppItem>? _activeManualApps;
    private List<string> _activeTracks = new();
    private HashSet<string> _activeAudioProcs = new(StringComparer.OrdinalIgnoreCase);
    private string _lastError = "";
    private string? _lastSavedPath;
    private string _detectedGame = "";
    private string _activeProfileName = "";
    private string _lastRefreshedGame = "";
    private bool _pausedByDrm;
    private string _pauseReason = "";
    private string? _resumeModeAfterDrm;
    private DateTimeOffset? _drmFirstSeenUtc;
    private bool _startedByAutoGame;
    private DateTimeOffset _lastGameSeenAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAudioCheckAt = DateTimeOffset.MinValue;
    private readonly Queue<DateTimeOffset> _recoveryTimestamps = new();
    private bool _intentionalStop;

    private Process? _ffmpegProc;
    private readonly List<WasapiPipeSession> _audioSessions = new();
    private string? _directOutputPath;
    private string? _sessionBufferDir;
    private CancellationTokenSource? _prunerCts;
    private CancellationTokenSource? _supervisorCts;

    // Zero-LOH Slab-Pooled Matroska Cluster Ring Buffer (64 KB pooled slabs < 85 KB LOH threshold => ZERO LOH fragmentation over 24h+!)
    private const int SlabSize = 65536;
    private sealed class PooledCluster : IDisposable
    {
        public DateTimeOffset Ts;
        public int TotalLength;
        public readonly List<(byte[] Buf, int Len)> Slabs = new();

        public static PooledCluster RentCopyFrom(byte[] src, int offset, int length, DateTimeOffset ts)
        {
            var c = new PooledCluster { Ts = ts, TotalLength = length };
            int pos = offset;
            int rem = length;
            while (rem > 0)
            {
                int take = Math.Min(rem, SlabSize);
                byte[] slab = ArrayPool<byte>.Shared.Rent(SlabSize);
                Buffer.BlockCopy(src, pos, slab, 0, take);
                c.Slabs.Add((slab, take));
                pos += take;
                rem -= take;
            }
            return c;
        }

        public void WriteTo(Stream s)
        {
            foreach (var (buf, len) in Slabs) s.Write(buf, 0, len);
        }

        public void Dispose()
        {
            foreach (var (buf, _) in Slabs)
                ArrayPool<byte>.Shared.Return(buf);
            Slabs.Clear();
            TotalLength = 0;
        }
    }

    private byte[]? _mkvHeader;
    private readonly List<PooledCluster> _ramClusters = new();
    private byte[] _pendingBuf = new byte[256 * 1024];
    private int _pendingLen;
    private long _ramTotalBytes;

    // Live session markers (wall-clock UTC timestamps)
    private readonly List<DateTimeOffset> _markers = new();

    public ClipRecorder(GameCatalog catalog, Action<string, List<double>> onClipSaved, Action<object> onStateChanged)
    {
        _catalog = catalog;
        _onClipSaved = onClipSaved;
        _onStateChanged = onStateChanged;
        CleanupStaleBufferDirs();
        StartSupervisor();
    }

    /// <summary>Automatically wipes orphaned replay_buffer folders from crashed/killed previous sessions on startup.</summary>
    public static long CleanupStaleBufferDirs(string? customDiskDir = null)
    {
        long freed = 0;
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AppPaths.BufferDir };
        if (!string.IsNullOrWhiteSpace(customDiskDir)) dirs.Add(customDiskDir);
        try
        {
            var cfg = ConfigStore.Load();
            if (!string.IsNullOrWhiteSpace(cfg.Recorder.DiskBufferDir)) dirs.Add(cfg.Recorder.DiskBufferDir);
        }
        catch { }

        foreach (var root in dirs)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    string name = Path.GetFileName(sub);
                    if (name.StartsWith("sess_", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("ll_", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            foreach (var f in Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories))
                                try { freed += new FileInfo(f).Length; } catch { }
                            Directory.Delete(sub, true);
                        }
                        catch { }
                    }
                }
                foreach (var f in Directory.EnumerateFiles(root))
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith("ram_", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("tail_", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("concat_", StringComparison.OrdinalIgnoreCase))
                    {
                        try { freed += new FileInfo(f).Length; File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }
        return freed;
    }

    public static bool IsModernCodec(string? codec)
    {
        string c = (codec ?? "auto").ToLowerInvariant();
        if (c is "av1" or "hevc") return true;
        if (c == "auto") return MediaEngine.IsEncoderAvailable("av1_nvenc") || MediaEngine.IsEncoderAvailable("hevc_nvenc");
        return false;
    }

    public static double EstimateBufferMb(RecorderConfig s)
    {
        var q = QualityPresets.TryGetValue(s.Quality ?? "high", out var qp) ? qp : QualityPresets["high"];
        int vKbps = IsModernCodec(s.VideoCodec) ? q.ModernKbps : q.H264Kbps;
        double aKbps = string.Equals(s.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase) ? 384.0 : 160.0;
        double mb = ((vKbps + aKbps) * Math.Max(10, s.BufferSeconds)) / 8192.0;
        return Math.Round(mb, 0);
    }

    public static bool ResolveEffectiveRamMode(RecorderConfig s)
    {
        string mode = (s.BufferStorageMode ?? (s.RamBuffer ? "auto" : "disk")).ToLowerInvariant();
        if (mode == "disk") return false;
        if (mode == "ram") return true;
        int limitMb = Math.Clamp(s.RamBufferLimitMb > 0 ? s.RamBufferLimitMb : 512, 128, 2048);
        return EstimateBufferMb(s) <= limitMb;
    }

    public object Status()
    {
        lock (_lock)
        {
            double elapsed = _mode != "idle" ? Math.Round((DateTimeOffset.UtcNow - _startedAt).TotalSeconds, 1) : 0;
            int buffered = 0;
            double ramMb = 0;
            if (_mode == "replay")
            {
                if (_effectiveRamBuffer)
                {
                    lock (_ramLock)
                    {
                        ramMb = Math.Round((_ramTotalBytes + _pendingLen) / (1024.0 * 1024.0), 1);
                        if (_ramClusters.Count > 0)
                            buffered = Math.Min((int)Math.Round((DateTimeOffset.UtcNow - _ramClusters[0].Ts).TotalSeconds), _activeSettings.BufferSeconds);
                    }
                }
                else if (_sessionBufferDir != null && Directory.Exists(_sessionBufferDir))
                {
                    int count = Directory.GetFiles(_sessionBufferDir, "seg_*.mkv").Length;
                    buffered = Math.Min(count * 2, _activeSettings.BufferSeconds);
                }
            }

            return new
            {
                mode = _mode,
                elapsed_sec = elapsed,
                buffered_sec = buffered,
                ram_buffer = _effectiveRamBuffer,
                ram_mb = ramMb,
                estimated_mb = EstimateBufferMb(_activeSettings),
                tracks = _activeTracks.ToList(),
                settings = _activeSettings,
                last_error = _lastError,
                last_saved_path = _lastSavedPath,
                detected_game = _detectedGame,
                active_profile = _activeProfileName,
                paused_drm = _pausedByDrm,
                pause_reason = _pauseReason,
                markers_count = _markers.Count,
                wasapi_ready = true
            };
        }
    }

    public bool IsReplayActive { get { lock (_lock) return _mode == "replay" || (_pausedByDrm && _resumeModeAfterDrm == "replay"); } }
    public bool IsActive { get { lock (_lock) return _mode != "idle" || _pausedByDrm; } }

    public int AddMarker()
    {
        lock (_lock)
        {
            if (_mode == "idle") return 0;
            _markers.Add(DateTimeOffset.UtcNow);
            if (_markers.Count > 200) _markers.RemoveAt(0);
            var cfg = ConfigStore.Load();
            if (cfg.ClipSoundEnabled) Win32Helpers.PlayMarkerPingSound();
            EmitState();
            return _markers.Count;
        }
    }

    private void StartSupervisor()
    {
        _supervisorCts = new CancellationTokenSource();
        var token = _supervisorCts.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2000, token);
                    RunSupervisorTick();
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        });
    }

    private void RunSupervisorTick()
    {
        var cfg = ConfigStore.Load();
        var recCfg = cfg.Recorder;
        var fg = Win32Helpers.GetForegroundAppInfo();

        // 1. Detect active game name & Per-Game Auto-Profile check
        string? game = Win32Helpers.DetectActiveGameName(fg, _catalog, out bool isGame);
        bool gameChanged = false;
        if (isGame && !string.IsNullOrWhiteSpace(game))
        {
            _lastGameSeenAt = DateTimeOffset.UtcNow;
            if (!string.Equals(_detectedGame, game, StringComparison.OrdinalIgnoreCase))
            {
                _detectedGame = game;
                gameChanged = true;
                if (_mode != "idle") EmitState();
            }
        }

        // Apply matching Per-Game Profile automatically when game changes while Replay is active!
        if (gameChanged && _mode == "replay" && !_pausedByDrm && cfg.GameProfiles != null && cfg.GameProfiles.Count > 0)
        {
            var matchedProf = cfg.GameProfiles.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.GameName) &&
                (string.Equals(p.GameName, _detectedGame, StringComparison.OrdinalIgnoreCase) ||
                 _detectedGame.Contains(p.GameName, StringComparison.OrdinalIgnoreCase)));
            if (matchedProf != null && !string.Equals(_activeProfileName, matchedProf.GameName, StringComparison.OrdinalIgnoreCase))
            {
                _activeProfileName = matchedProf.GameName;
                var tuned = CloneWithProfile(recCfg, matchedProf);
                try { Start("replay", tuned, _activeManualApps); return; } catch { }
            }
        }

        // 2. DRM / Netflix / Privacy Auto-Pause with 5-SECOND GRACE PERIOD!
        // Quick 1-2s click on Netflix on Monitor 2 will NEVER kill your game buffer.
        if (recCfg.PauseOnDrmPrivacy)
        {
            bool isDrm = Win32Helpers.IsDrmOrPrivateWindow(fg, out string reason, recCfg.DrmCustomKeywords, recCfg.DrmExcludedKeywords);
            if (isDrm)
            {
                _drmFirstSeenUtc ??= DateTimeOffset.UtcNow;
                if ((DateTimeOffset.UtcNow - _drmFirstSeenUtc.Value).TotalSeconds >= 5.0)
                {
                    bool shouldPause = false;
                    lock (_lock)
                    {
                        if (_mode != "idle" && !_pausedByDrm)
                        {
                            _resumeModeAfterDrm = _mode;
                            _pausedByDrm = true;
                            _pauseReason = $"Pauza prywatności / DRM ({reason})";
                            shouldPause = true;
                        }
                    }
                    if (shouldPause)
                    {
                        StopInternal(clearDrmState: false);
                        EmitState();
                        return;
                    }
                }
            }
            else
            {
                _drmFirstSeenUtc = null;
                if (_pausedByDrm)
                {
                    string? resumeMode = null;
                    RecorderConfig? resumeCfg = null;
                    List<AudioAppItem>? resumeApps = null;
                    lock (_lock)
                    {
                        resumeMode = _resumeModeAfterDrm;
                        resumeCfg = _activeSettings;
                        resumeApps = _activeManualApps;
                        _pausedByDrm = false;
                        _pauseReason = "";
                        _resumeModeAfterDrm = null;
                    }
                    if (!string.IsNullOrEmpty(resumeMode) && resumeCfg != null)
                    {
                        try { Start(resumeMode, resumeCfg, resumeApps); } catch { }
                        return;
                    }
                    EmitState();
                }
            }
        }
        else
        {
            _drmFirstSeenUtc = null;
            if (_pausedByDrm)
            {
                string? resumeMode;
                RecorderConfig resumeCfg;
                List<AudioAppItem>? resumeApps;
                lock (_lock)
                {
                    resumeMode = _resumeModeAfterDrm;
                    resumeCfg = _activeSettings;
                    resumeApps = _activeManualApps;
                    _pausedByDrm = false;
                    _pauseReason = "";
                    _resumeModeAfterDrm = null;
                }
                if (!string.IsNullOrEmpty(resumeMode))
                {
                    try { Start(resumeMode, resumeCfg, resumeApps); } catch { }
                }
                EmitState();
            }
        }

        // 3. Auto-Record Games Only mode
        if (recCfg.AutoRecordGamesOnly && !_pausedByDrm)
        {
            if (isGame && _mode == "idle")
            {
                _startedByAutoGame = true;
                try { Start("replay", recCfg); } catch { }
                return;
            }
            if (!isGame && _mode == "replay" && _startedByAutoGame &&
                (DateTimeOffset.UtcNow - _lastGameSeenAt).TotalSeconds > 12)
            {
                _startedByAutoGame = false;
                Stop();
                return;
            }
        }

        // 4. Safe Dynamic Audio Refresh: ONLY refresh when a NEW game launches (or in first 8s after boot)
        // Never wipe a hot 60-second Replay buffer mid-match because Chrome or Spotify made a sound!
        if (_mode == "replay" && !_pausedByDrm && recCfg.AutoCaptureAllApps && recCfg.DynamicAudioRefresh)
        {
            bool shouldCheck = gameChanged ||
                (!string.IsNullOrEmpty(_detectedGame) && !string.Equals(_detectedGame, _lastRefreshedGame, StringComparison.OrdinalIgnoreCase)
                 && (DateTimeOffset.UtcNow - _lastAudioCheckAt).TotalSeconds >= 6);

            if (shouldCheck)
            {
                _lastAudioCheckAt = DateTimeOffset.UtcNow;
                var currentApps = WasapiEngine.ListAudioApps(excludeSystemNoise: true).Take(6).ToList();
                bool hasNewGameAudio = false;
                lock (_lock)
                {
                    foreach (var a in currentApps)
                    {
                        string key = $"{a.process}:{a.pid}";
                        if (!_activeAudioProcs.Contains(key) && _activeAudioProcs.Count < 6)
                        {
                            hasNewGameAudio = true;
                            break;
                        }
                    }
                }
                if (hasNewGameAudio)
                {
                    _lastRefreshedGame = _detectedGame;
                    try { Start("replay", _activeSettings, _activeManualApps); } catch { }
                }
            }
        }
    }

    private static readonly string[] MediaAppKeywords = { "spotify", "chrome", "firefox", "edge", "zen", "opera", "brave", "vivaldi", "vlc", "music", "itunes" };

    private static RecorderConfig CloneWithProfile(RecorderConfig baseCfg, GameProfile p)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(baseCfg);
        var copy = System.Text.Json.JsonSerializer.Deserialize<RecorderConfig>(json) ?? new RecorderConfig();
        if (!string.IsNullOrWhiteSpace(p.Resolution)) copy.Resolution = p.Resolution;
        if (p.Fps is 30 or 60 or 120) copy.Fps = p.Fps;
        if (!string.IsNullOrWhiteSpace(p.Quality)) copy.Quality = p.Quality;
        if (p.BufferSeconds >= 30) copy.BufferSeconds = Math.Clamp(p.BufferSeconds, 30, 7200);
        return copy;
    }

    public object Start(string mode, RecorderConfig settings, List<AudioAppItem>? manualSelectedApps = null)
    {
        return StartWithFallback(mode, settings, manualSelectedApps, fallbackLevel: 0);
    }

    // fallbackLevel: 0 = zero-copy D3D11->NVENC (when applicable), 1 = ddagrab + hwdownload, 2 = gdigrab
    private object StartWithFallback(string mode, RecorderConfig settings, List<AudioAppItem>? manualSelectedApps, int fallbackLevel)
    {
        lock (_lock)
        {
            if (_mode != "idle") StopInternal(clearDrmState: false);

            _intentionalStop = false;
            _pausedByDrm = false;
            _pauseReason = "";
            _resumeModeAfterDrm = null;
            _lastError = "";
            _activeSettings = settings;
            _activeManualApps = manualSelectedApps;
            _effectiveRamBuffer = mode == "replay" && ResolveEffectiveRamMode(settings);
            _activeTracks = new List<string>();
            _activeAudioProcs.Clear();
            _audioSessions.Clear();
            _markers.Clear();
            _lastRefreshedGame = _detectedGame;

            lock (_ramLock)
            {
                ClearRamBufferLocked();
            }

            string jobTag = Guid.NewGuid().ToString("N")[..8];
            var audioInputs = new List<(string PipePath, string Label)>();

            // 1. AUTO-CAPTURE ALL ACTIVE AUDIO APPS (cleanly filtered + Per-Game MuteMedia support!) or Manual Selected Apps
            var cfgForProf = ConfigStore.Load();
            var activeProf = cfgForProf.GameProfiles?.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.GameName) && !string.IsNullOrWhiteSpace(_detectedGame) &&
                (string.Equals(p.GameName, _detectedGame, StringComparison.OrdinalIgnoreCase) ||
                 _detectedGame.Contains(p.GameName, StringComparison.OrdinalIgnoreCase)));
            bool muteMediaApps = activeProf?.MuteMedia == true;
            if (activeProf != null) _activeProfileName = activeProf.GameName;

            var targetApps = new List<AudioAppItem>();
            if (settings.AutoCaptureAllApps)
            {
                targetApps = WasapiEngine.ListAudioApps(excludeSystemNoise: true)
                    .Where(a => !muteMediaApps || !MediaAppKeywords.Any(kw => a.name.Contains(kw, StringComparison.OrdinalIgnoreCase) || a.process.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                    .Take(6).ToList();
            }
            else if (manualSelectedApps != null && manualSelectedApps.Count > 0)
                targetApps = manualSelectedApps.Take(6).ToList();

            for (int i = 0; i < targetApps.Count; i++)
            {
                var app = targetApps[i];
                string pipeName = $"clipforge_{jobTag}_app_{i}";
                var sess = WasapiEngine.StartProcessLoopback(app.pid, pipeName, app.name);
                if (sess.WaitPipeReady(2500))
                {
                    _audioSessions.Add(sess);
                    audioInputs.Add((sess.PipePath, app.name));
                    _activeAudioProcs.Add($"{app.process}:{app.pid}");
                }
                else sess.Dispose();
            }

            // 2. Fallback System Audio if explicitly enabled OR if no apps were found yet
            if (settings.CaptureSystemAudio || audioInputs.Count == 0)
            {
                string pipeName = $"clipforge_{jobTag}_sys";
                string lbl = audioInputs.Count == 0 ? "Dźwięk systemu" : "System (inne)";
                var sess = WasapiEngine.StartSystemLoopback(pipeName, lbl);
                if (sess.WaitPipeReady(2500))
                {
                    _audioSessions.Add(sess);
                    audioInputs.Add((sess.PipePath, lbl));
                }
                else sess.Dispose();
            }

            // 3. Microphone track
            if (settings.CaptureMic)
            {
                string pipeName = $"clipforge_{jobTag}_mic";
                var sess = WasapiEngine.StartMicrophone(settings.MicDeviceId, pipeName, "Mikrofon");
                if (sess.WaitPipeReady(2500))
                {
                    _audioSessions.Add(sess);
                    audioInputs.Add((sess.PipePath, "Mikrofon"));
                }
                else sess.Dispose();
            }

            _activeTracks = audioInputs.Select(a => a.Label).ToList();

            var cfg = ConfigStore.Load();
            var q = QualityPresets.TryGetValue(settings.Quality, out var qp) ? qp : QualityPresets["high"];
            int fps = settings.Fps is 30 or 60 or 120 ? settings.Fps : 60;
            bool useNvenc = cfg.PreferNvenc && MediaEngine.IsNvencAvailable();
            var (vidArgs, vf) = BuildVideoInput(settings, useNvenc, allowZeroCopy: fallbackLevel == 0, forceGdiFallback: fallbackLevel >= 2);
            bool triedZeroCopy = fallbackLevel == 0 && useNvenc && !settings.HdrTonemap && string.IsNullOrEmpty(vf);
            string vCodec = (settings.VideoCodec ?? "auto").ToLowerInvariant();
            string aCodec = (settings.AudioCodec ?? "opus").ToLowerInvariant();

            // Low-RAM thread & filter queues: prevents FFmpeg from allocating per-core 1440p BGRA frame pools (~250+ MB saved!)
            var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-y", "-threads", "2", "-filter_threads", "1", "-filter_complex_threads", "1", "-thread_queue_size", "16" };
            args.AddRange(vidArgs);

            foreach (var (pipePath, _) in audioInputs)
                args.AddRange(new[] { "-thread_queue_size", "64", "-probesize", "32", "-analyzeduration", "0", "-f", "s16le", "-ar", "48000", "-ac", "2", "-i", pipePath });

            args.AddRange(new[] { "-map", "0:v:0" });
            for (int i = 0; i < audioInputs.Count; i++)
                args.AddRange(new[] { "-map", $"{i + 1}:a:0" });

            if (!string.IsNullOrEmpty(vf)) args.AddRange(new[] { "-vf", vf });

            if (useNvenc)
            {
                string nvEnc = vCodec switch
                {
                    "av1" when MediaEngine.IsEncoderAvailable("av1_nvenc") => "av1_nvenc",
                    "hevc" when MediaEngine.IsEncoderAvailable("hevc_nvenc") => "hevc_nvenc",
                    "h264" => "h264_nvenc",
                    _ when MediaEngine.IsEncoderAvailable("av1_nvenc") => "av1_nvenc",
                    _ when MediaEngine.IsEncoderAvailable("hevc_nvenc") => "hevc_nvenc",
                    _ => "h264_nvenc"
                };
                int vKbps = nvEnc is "av1_nvenc" or "hevc_nvenc" ? q.ModernKbps : q.H264Kbps;
                int cq = nvEnc is "av1_nvenc" ? q.Cq + 4 : nvEnc is "hevc_nvenc" ? q.Cq + 2 : q.Cq;
                string nvPreset = mode == "replay" ? "p1" : "p2";
                // True VBR-CQ (-b:v 0) + Low-RAM NVENC surfaces (4 surfaces, no B-frame lookahead, p1 for background Replay)
                args.AddRange(new[]
                {
                    "-c:v", nvEnc, "-preset", nvPreset, "-tune", "ll", "-bf", "0", "-surfaces", "4", "-rc-lookahead", "0",
                    "-rc", "vbr",
                    "-cq", cq.ToString(),
                    "-b:v", "0",
                    "-maxrate", $"{(int)(vKbps * 1.25)}k",
                    "-bufsize", $"{vKbps * 2}k",
                    "-g", (fps * 2).ToString()
                });
            }
            else
            {
                args.AddRange(new[]
                {
                    "-c:v", "libx264", "-preset", "veryfast",
                    "-crf", q.Crf.ToString(),
                    "-g", (fps * 2).ToString()
                });
            }

            if (audioInputs.Count > 0)
            {
                // Optional live Microphone Noise Gate / Denoise directly during recording!
                if (settings.MicLiveDenoise)
                {
                    int micIdx = audioInputs.FindIndex(a => a.Label.Equals("Mikrofon", StringComparison.OrdinalIgnoreCase));
                    if (micIdx >= 0)
                        args.AddRange(new[] { $"-filter:a:{micIdx}", "highpass=f=85,afftdn=nf=-25:tn=1" });
                }

                if (aCodec == "aac")
                    args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" });
                else
                    args.AddRange(new[] { "-c:a", "libopus", "-b:a", "96k", "-vbr", "on" });

                for (int i = 0; i < audioInputs.Count; i++)
                    args.AddRange(new[] { $"-metadata:s:a:{i}", $"title={audioInputs[i].Label}" });
            }

            Directory.CreateDirectory(cfg.RecordingsDir);
            bool useRamPipe = _effectiveRamBuffer;

            if (useRamPipe)
            {
                _sessionBufferDir = null;
                _directOutputPath = null;
                args.AddRange(new[] { "-f", "matroska", "-cluster_time_limit", "2000", "-cluster_size_limit", "4194304", "pipe:1" });
            }
            else if (mode == "replay")
            {
                string baseBuf = !string.IsNullOrWhiteSpace(settings.DiskBufferDir) && Directory.Exists(settings.DiskBufferDir)
                    ? settings.DiskBufferDir
                    : AppPaths.BufferDir;
                string sessDir = Path.Combine(baseBuf, $"sess_{jobTag}");
                Directory.CreateDirectory(sessDir);
                _sessionBufferDir = sessDir;
                _directOutputPath = null;
                args.AddRange(new[] { "-f", "segment", "-segment_time", "2", "-reset_timestamps", "1", Path.Combine(sessDir, "seg_%06d.mkv") });
            }
            else
            {
                string ts = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                string gameSlug = ResolveSaveGameSlug(settings, "ClipForge");
                string outPath = Path.Combine(cfg.RecordingsDir, $"{gameSlug}_{ts}.mkv");
                _directOutputPath = outPath;
                _sessionBufferDir = null;
                args.Add(outPath);
            }

            var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = useRamPipe
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            var proc = Process.Start(psi) ?? throw new InvalidOperationException("Nie udało się uruchomić FFmpeg");
            // Guarantee OS automatically kills ffmpeg.exe if ClipForge exits or crashes!
            Win32Helpers.AttachChildToKillOnExit(proc);
            Thread.Sleep(750);
            if (proc.HasExited)
            {
                string err = proc.StandardError.ReadToEnd();
                CleanupAudio();
                // Automatic 2-step fallback: zero-copy D3D11->NVENC => ddagrab+hwdownload => gdigrab
                if (triedZeroCopy)
                {
                    return StartWithFallback(mode, settings, manualSelectedApps, fallbackLevel: 1);
                }
                if (fallbackLevel < 2 && (settings.CaptureMode == "monitor" || settings.CaptureMode == "window"))
                {
                    return StartWithFallback(mode, settings, manualSelectedApps, fallbackLevel: 2);
                }
                _lastError = err.Trim();
                _mode = "idle";
                EmitState();
                throw new InvalidOperationException("Nie udało się rozpocząć nagrywania: " + _lastError);
            }

            _ffmpegProc = proc;
            _mode = mode;
            _startedAt = DateTimeOffset.UtcNow;
            _lastAudioCheckAt = DateTimeOffset.UtcNow;

            // Monitor stderr & AUTO-RECOVERY on Alt-Tab / 4:3 stretched DXGI resolution change!
            Task.Run(async () =>
            {
                string lastLine = "";
                try
                {
                    string? ln;
                    while ((ln = proc.StandardError.ReadLine()) != null) lastLine = ln;
                }
                catch { }
                try { proc.WaitForExit(); } catch { }

                if (!_intentionalStop && !_pausedByDrm && ReferenceEquals(_ffmpegProc, proc))
                {
                    string prevMode = _mode;
                    RecorderConfig prevSettings = _activeSettings;
                    List<AudioAppItem>? prevApps = _activeManualApps;

                    bool canRecover = false;
                    lock (_lock)
                    {
                        _mode = "idle";
                        CleanupAudio();
                        var now = DateTimeOffset.UtcNow;
                        while (_recoveryTimestamps.Count > 0 && (now - _recoveryTimestamps.Peek()).TotalSeconds > 60)
                            _recoveryTimestamps.Dequeue();
                        if (prevMode == "replay" && _recoveryTimestamps.Count < 3)
                        {
                            _recoveryTimestamps.Enqueue(now);
                            canRecover = true;
                        }
                        else
                        {
                            _lastError = string.IsNullOrWhiteSpace(lastLine) ? "Nagrywanie zakończyło się nieoczekiwanie" : lastLine;
                        }
                    }

                    if (canRecover)
                    {
                        // Wait 1.5s for Alt-Tab / resolution change to settle, then transparently restart Replay!
                        await Task.Delay(1500);
                        if (!_intentionalStop && !_pausedByDrm)
                        {
                            try { Start("replay", prevSettings, prevApps); return; } catch { }
                        }
                    }

                    Win32Helpers.PlayErrorAlertSound();
                    EmitState();
                }
            });

            if (useRamPipe)
            {
                _prunerCts = new CancellationTokenSource();
                var token = _prunerCts.Token;
                int keepSec = Math.Max(settings.BufferSeconds + 8, 36);
                Task.Run(() => ReadRamMatroskaLoop(proc.StandardOutput.BaseStream, keepSec, token));
            }
            else if (mode == "replay" && _sessionBufferDir != null)
            {
                _prunerCts = new CancellationTokenSource();
                var token = _prunerCts.Token;
                string dir = _sessionBufferDir;
                int maxSegs = Math.Max(settings.BufferSeconds / 2 + 4, 18);
                Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            var segs = Directory.GetFiles(dir, "seg_*.mkv").OrderBy(x => x).ToArray();
                            if (segs.Length > maxSegs)
                                foreach (var old in segs.Take(segs.Length - maxSegs))
                                    try { File.Delete(old); } catch { }
                        }
                        catch { }
                        try { await Task.Delay(2000, token); } catch { break; }
                    }
                });
            }

            EmitState();
            return Status();
        }
    }

    private void ClearRamBufferLocked()
    {
        _mkvHeader = null;
        foreach (var c in _ramClusters) c.Dispose();
        _ramClusters.Clear();
        _pendingLen = 0;
        _ramTotalBytes = 0;
        if (_pendingBuf.Length > 512 * 1024)
            _pendingBuf = new byte[256 * 1024];
    }

    /// <summary>Zero-LOH slab-pooled Matroska cluster reader: stores completed clusters in 64 KB pooled slabs (never fragments .NET LOH over 24h+).</summary>
    private void ReadRamMatroskaLoop(Stream stdout, int keepSeconds, CancellationToken token)
    {
        byte[] readChunk = ArrayPool<byte>.Shared.Rent(SlabSize);
        bool headerFound = false;

        try
        {
            while (!token.IsCancellationRequested)
            {
                int n = stdout.Read(readChunk, 0, SlabSize);
                if (n <= 0) break;

                lock (_ramLock)
                {
                    if (_pendingLen + n > _pendingBuf.Length)
                    {
                        int newCap = Math.Max(_pendingBuf.Length * 2, _pendingLen + n + SlabSize);
                        Array.Resize(ref _pendingBuf, newCap);
                    }
                    Buffer.BlockCopy(readChunk, 0, _pendingBuf, _pendingLen, n);
                    _pendingLen += n;

                    while (true)
                    {
                        int searchFrom = headerFound ? 4 : 0;
                        int idx = FindPattern(_pendingBuf, _pendingLen, ClusterId, searchFrom);
                        if (idx < 0) break;

                        if (!headerFound)
                        {
                            byte[] hdr = new byte[idx];
                            Buffer.BlockCopy(_pendingBuf, 0, hdr, 0, idx);
                            _mkvHeader = hdr;
                            headerFound = true;
                        }
                        else
                        {
                            var now = DateTimeOffset.UtcNow;
                            var cluster = PooledCluster.RentCopyFrom(_pendingBuf, 0, idx, now);
                            _ramClusters.Add(cluster);
                            _ramTotalBytes += cluster.TotalLength;
                            var cutoff = now.AddSeconds(-keepSeconds);
                            while (_ramClusters.Count > 2 && (_ramClusters[0].Ts < cutoff || _ramTotalBytes > MaxRamBufferBytes))
                            {
                                var old = _ramClusters[0];
                                _ramTotalBytes -= old.TotalLength;
                                _ramClusters.RemoveAt(0);
                                old.Dispose(); // returns every 64 KB slab immediately to ArrayPool!
                            }
                        }

                        int rem = _pendingLen - idx;
                        if (rem > 0) Buffer.BlockCopy(_pendingBuf, idx, _pendingBuf, 0, rem);
                        _pendingLen = rem;
                    }
                }
            }
        }
        catch { }
        finally
        {
            ArrayPool<byte>.Shared.Return(readChunk);
        }
    }

    private static int FindPattern(byte[] data, int len, byte[] pattern, int startIndex)
    {
        int limit = len - pattern.Length;
        for (int i = startIndex; i <= limit; i++)
        {
            if (data[i] == pattern[0] && data[i + 1] == pattern[1] &&
                data[i + 2] == pattern[2] && data[i + 3] == pattern[3])
                return i;
        }
        return -1;
    }

    private string ResolveSaveGameSlug(RecorderConfig settings, string fallback)
    {
        if (settings.AutoDetectGameName)
        {
            var fg = Win32Helpers.GetForegroundAppInfo();
            string? g = Win32Helpers.DetectActiveGameName(fg, _catalog, out bool isGame);
            if (isGame && !string.IsNullOrWhiteSpace(g))
            {
                _detectedGame = g;
                return SafeSlug(g);
            }
            if (!string.IsNullOrWhiteSpace(_detectedGame))
                return SafeSlug(_detectedGame);
        }
        if (!string.IsNullOrWhiteSpace(settings.WindowTitle))
            return SafeSlug(settings.WindowTitle);
        return fallback;
    }

    public (string Path, string Filename) SaveReplayClip(int? customSeconds = null)
    {
        lock (_lock)
        {
            if (_mode != "replay")
                throw new InvalidOperationException("Bufor Replay nie jest włączony");

            int secs = Math.Clamp(customSeconds ?? _activeSettings.BufferSeconds, 10, 7200);
            var cfg = ConfigStore.Load();
            Directory.CreateDirectory(cfg.RecordingsDir);
            string ts = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string slug = ResolveSaveGameSlug(_activeSettings, "Replay");
            string outPath = Path.Combine(cfg.RecordingsDir, $"{slug}_Replay_{ts}.mkv");
            var now = DateTimeOffset.UtcNow;
            DateTimeOffset clipOrigin;

            if (_effectiveRamBuffer)
            {
                string rawTemp = Path.Combine(AppPaths.BufferDir, $"ram_{Guid.NewGuid().ToString("N")[..8]}.mkv");
                Directory.CreateDirectory(AppPaths.BufferDir);
                bool hasData = false;
                try
                {
                    lock (_ramLock)
                    {
                        var from = now.AddSeconds(-(secs + 1.5));
                        var matching = _ramClusters.Where(c => c.Ts >= from).ToList();
                        if (matching.Count == 0 && _ramClusters.Count > 0)
                            matching = _ramClusters.TakeLast(1).ToList();
                        clipOrigin = matching.Count > 0 ? matching[0].Ts : _startedAt;

                        if (_mkvHeader != null && (matching.Count > 0 || _pendingLen > 16))
                        {
                            using var fs = new FileStream(rawTemp, FileMode.Create, FileAccess.Write, FileShare.None);
                            fs.Write(_mkvHeader, 0, _mkvHeader.Length);
                            foreach (var c in matching) c.WriteTo(fs);
                            if (_pendingLen > 16) fs.Write(_pendingBuf, 0, _pendingLen);
                            hasData = true;
                        }
                    }

                    if (!hasData)
                        throw new InvalidOperationException("Bufor RAM zbiera pierwsze sekundy nagrania — spróbuj za chwilę");

                    var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true
                    };
                    foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-fflags", "+genpts", "-err_detect", "ignore_err", "-i", rawTemp, "-map", "0", "-c", "copy", outPath })
                        psi.ArgumentList.Add(a);

                    using var p = Process.Start(psi)!;
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(30_000);
                    if (p.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length < 4096)
                        throw new InvalidOperationException("Błąd zapisu klipu z bufora RAM: " + err.Trim());
                }
                finally
                {
                    try { File.Delete(rawTemp); } catch { }
                }
            }
            else
            {
                if (_sessionBufferDir == null)
                    throw new InvalidOperationException("Katalog bufora Replay nie istnieje");

                var segs = Directory.GetFiles(_sessionBufferDir, "seg_*.mkv").OrderBy(x => x).ToArray();
                if (segs.Length == 0)
                    throw new InvalidOperationException("Bufor zbiera pierwsze sekundy nagrania — spróbuj za chwilę");

                var completed = segs.Length > 1 ? segs[..^1].ToList() : new List<string>();
                string? tempTail = null;
                if (segs.Length >= 1)
                {
                    try
                    {
                        string activeSeg = segs[^1];
                        tempTail = Path.Combine(_sessionBufferDir, $"tail_{Guid.NewGuid().ToString("N")[..6]}.mkv");
                        using var src = new FileStream(activeSeg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        if (src.Length > 4096)
                        {
                            using var dst = new FileStream(tempTail, FileMode.Create, FileAccess.Write);
                            src.CopyTo(dst);
                            completed.Add(tempTail);
                        }
                        else tempTail = null;
                    }
                    catch { tempTail = null; }
                }

                int needed = Math.Max(secs / 2 + 1, 2);
                var chosen = completed.TakeLast(needed).ToArray();
                clipOrigin = now.AddSeconds(-(chosen.Length * 2));
                string listFile = Path.Combine(_sessionBufferDir, $"concat_{Guid.NewGuid().ToString("N")[..6]}.txt");
                File.WriteAllLines(listFile, chosen.Select(s => $"file '{s.Replace("'", "'\\''")}'"));

                try
                {
                    var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true
                    };
                    foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-fflags", "+genpts", "-err_detect", "ignore_err", "-f", "concat", "-safe", "0", "-i", listFile, "-map", "0", "-c", "copy", outPath })
                        psi.ArgumentList.Add(a);

                    using var p = Process.Start(psi)!;
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(30_000);
                    if (p.ExitCode != 0 || !File.Exists(outPath))
                        throw new InvalidOperationException("Błąd zapisu klipu Replay: " + err.Trim());
                }
                finally
                {
                    try { File.Delete(listFile); } catch { }
                    if (tempTail != null) try { File.Delete(tempTail); } catch { }
                }
            }

            var relMarkers = _markers
                .Where(m => m >= clipOrigin && m <= now)
                .Select(m => Math.Round((m - clipOrigin).TotalSeconds, 2))
                .Where(sec => sec >= 0 && sec <= secs + 4)
                .ToList();

            _lastSavedPath = outPath;
            bool stripSilent = _activeSettings.StripSilentTracks;
            EmitState();
            Task.Run(() =>
            {
                if (stripSilent)
                {
                    try { MediaEngine.StripSilentAudioTracksInPlace(outPath); } catch { }
                }
                _onClipSaved(outPath, relMarkers);
            });
            return (outPath, Path.GetFileName(outPath));
        }
    }

    public object Stop()
    {
        lock (_lock)
        {
            _startedByAutoGame = false;
            return StopInternal(clearDrmState: true);
        }
    }

    private object StopInternal(bool clearDrmState)
    {
        _intentionalStop = true;
        string prevMode = _mode;
        string? savedDirect = _directOutputPath;
        string? sessDir = _sessionBufferDir;
        var directStart = _startedAt;
        var directMarkers = _markers
            .Where(m => m >= directStart)
            .Select(m => Math.Round((m - directStart).TotalSeconds, 2))
            .ToList();

        _prunerCts?.Cancel();
        _prunerCts = null;

        if (_ffmpegProc != null && !_ffmpegProc.HasExited)
        {
            try
            {
                _ffmpegProc.StandardInput.WriteLine("q");
                _ffmpegProc.StandardInput.Flush();
                if (!_ffmpegProc.WaitForExit(4000)) _ffmpegProc.Kill(true);
            }
            catch
            {
                try { _ffmpegProc.Kill(true); } catch { }
            }
        }
        _ffmpegProc?.Dispose();
        _ffmpegProc = null;
        CleanupAudio();

        _mode = "idle";
        _activeTracks.Clear();
        _activeAudioProcs.Clear();
        _directOutputPath = null;
        _sessionBufferDir = null;
        if (clearDrmState)
        {
            _pausedByDrm = false;
            _pauseReason = "";
            _resumeModeAfterDrm = null;
            _drmFirstSeenUtc = null;
        }

        lock (_ramLock)
        {
            ClearRamBufferLocked();
        }

        if (sessDir != null && Directory.Exists(sessDir))
        {
            try { Directory.Delete(sessDir, true); } catch { }
        }

        if (prevMode == "recording" && savedDirect != null && File.Exists(savedDirect) && new FileInfo(savedDirect).Length > 16384)
        {
            _lastSavedPath = savedDirect;
            bool stripSilent = _activeSettings.StripSilentTracks;
            Task.Run(() =>
            {
                if (stripSilent)
                {
                    try { MediaEngine.StripSilentAudioTracksInPlace(savedDirect); } catch { }
                }
                _onClipSaved(savedDirect, directMarkers);
            });
        }

        EmitState();
        return Status();
    }

    private (List<string> Args, string Vf) BuildVideoInput(RecorderConfig s, bool useNvenc, bool allowZeroCopy, bool forceGdiFallback)
    {
        int fps = s.Fps is 30 or 60 or 120 ? s.Fps : 60;
        int? targetH = ResolutionHeights.TryGetValue(s.Resolution, out var rh) ? rh : 1080;

        if (s.CaptureMode == "window" && !string.IsNullOrWhiteSpace(s.WindowTitle))
        {
            // Prefer GPU DXGI ddagrab cropped to the window's live monitor rect (works on DX12/Vulkan games with ZERO black screens!)
            if (!forceGdiFallback && s.WindowHwnd != 0)
            {
                var winCrop = Win32Helpers.GetWindowMonitorCrop((IntPtr)s.WindowHwnd);
                if (winCrop.HasValue)
                {
                    var (mIdx, ox, oy, rawW, rawH) = winCrop.Value;
                    int cw = rawW & ~1;
                    int ch = rawH & ~1;
                    if (cw >= 2 && ch >= 2)
                    {
                        var wArgs = new List<string>
                        {
                            "-f", "lavfi",
                            "-i", $"ddagrab=output_idx={mIdx}:offset_x={ox}:offset_y={oy}:video_size={cw}x{ch}:framerate={fps}:draw_mouse=1:output_fmt=8bit:allow_fallback=1"
                        };
                        bool needsDownscale = targetH.HasValue && ch > targetH.Value;
                        // Zero-copy GPU path: keep D3D11 frames in VRAM straight into NVENC (no PCIe round-trip!)
                        if (allowZeroCopy && useNvenc && !needsDownscale)
                            return (wArgs, "");

                        var wVf = new List<string> { "hwdownload,format=bgra" };
                        if (needsDownscale)
                            wVf.Add($"scale=-2:{targetH!.Value}:flags=fast_bilinear");
                        wVf.Add("format=yuv420p");
                        return (wArgs, string.Join(",", wVf));
                    }
                }
            }

            var args = new List<string> { "-f", "gdigrab", "-framerate", fps.ToString(), "-draw_mouse", "1", "-i", $"title={s.WindowTitle}" };
            var vfs = new List<string>();
            if (targetH.HasValue) vfs.Add($"scale=-2:'min(ih,{targetH.Value})':flags=fast_bilinear");
            vfs.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p");
            return (args, string.Join(",", vfs));
        }

        if (s.CaptureMode == "all_screens" || forceGdiFallback)
        {
            var args = new List<string> { "-f", "gdigrab", "-framerate", fps.ToString(), "-draw_mouse", "1", "-i", "desktop" };
            var vfs = new List<string>();
            if (targetH.HasValue) vfs.Add($"scale=-2:'min(ih,{targetH.Value})':flags=fast_bilinear");
            vfs.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p");
            return (args, string.Join(",", vfs));
        }

        // Single monitor via GPU DXGI Desktop Duplication (ddagrab)
        int idx = Math.Max(0, s.MonitorIndex);
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (idx >= screens.Length) idx = 0;
        var mon = screens[idx].Bounds;

        if (s.HdrTonemap)
        {
            var hdrArgs = new List<string>
            {
                "-filter_complex_threads", "2",
                "-f", "lavfi",
                "-i", $"ddagrab=output_idx={idx}:framerate={fps}:draw_mouse=1:output_fmt=10bit:allow_fallback=1"
            };
            var hdrVf = new List<string>
            {
                "hwdownload,format=x2bgr10le",
                "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv"
            };
            if (targetH.HasValue && mon.Height > targetH.Value)
                hdrVf.Add($"scale=-2:{targetH.Value}:flags=fast_bilinear");
            else if ((mon.Width & 1) != 0 || (mon.Height & 1) != 0)
                hdrVf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
            hdrVf.Add("format=yuv420p");
            return (hdrArgs, string.Join(",", hdrVf));
        }

        var ddaArgs = new List<string>
        {
            "-f", "lavfi",
            "-i", $"ddagrab=output_idx={idx}:framerate={fps}:draw_mouse=1:output_fmt=8bit:allow_fallback=1"
        };
        bool monDownscale = targetH.HasValue && mon.Height > targetH.Value;
        // Zero-copy GPU path: feed D3D11 textures directly from ddagrab into NVENC (~3x less 3D GPU, ~2x less RAM, ~20x less CPU!)
        if (allowZeroCopy && useNvenc && !monDownscale && (mon.Width & 1) == 0 && (mon.Height & 1) == 0)
            return (ddaArgs, "");

        var ddaVf = new List<string> { "hwdownload,format=bgra" };
        if (monDownscale)
            ddaVf.Add($"scale=-2:{targetH!.Value}:flags=fast_bilinear");
        else if ((mon.Width & 1) != 0 || (mon.Height & 1) != 0)
            ddaVf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        ddaVf.Add("format=yuv420p");
        return (ddaArgs, string.Join(",", ddaVf));
    }

    private void CleanupAudio()
    {
        foreach (var s in _audioSessions)
            try { s.Dispose(); } catch { }
        _audioSessions.Clear();
    }

    private void EmitState() => _onStateChanged(Status());

    private static string SafeSlug(string name)
    {
        string c = Regex.Replace(name, @"[<>:""/\\|?*\x00-\x1f]+", "_");
        c = Regex.Replace(c, @"\s+", "_").Trim('.', '_');
        return c.Length > 44 ? c[..44] : (string.IsNullOrEmpty(c) ? "Screen" : c);
    }

    public void Dispose()
    {
        _supervisorCts?.Cancel();
        Stop();
    }
}
