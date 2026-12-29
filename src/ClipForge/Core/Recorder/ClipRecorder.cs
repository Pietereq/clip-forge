using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace ClipForge.Core;

/// <summary>
/// Screen and sound capture: the rolling Replay buffer and ordinary recording.
/// This file holds the state and start/stop; the other parts cover saving, the supervisor and video input.
/// </summary>
public sealed partial class ClipRecorder : IDisposable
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

    private const int MaxAppTracks = 6;
    private const int TotalAppSlots = 8;
    // Capturing a single program's sound needs Windows build 20348 or newer
    private static readonly bool PerAppAudioSupported = Environment.OSVersion.Version.Build >= 20348;

    private readonly object _lock = new();
    private readonly GameCatalog _catalog;
    private readonly Action<string, List<double>> _onClipSaved;
    private readonly Channel<object> _stateEvents = Channel.CreateBounded<object>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private string _mode = "idle"; // "idle" | "replay" | "recording"
    private DateTimeOffset _startedAt;
    private RecorderConfig _baseSettings = new();   // as chosen by the user
    private RecorderConfig _activeSettings = new(); // with the per-game profile applied
    private bool _effectiveRamBuffer = true;
    private List<AudioAppItem>? _activeManualApps;
    private readonly HashSet<string> _activeAudioProcs = new(StringComparer.OrdinalIgnoreCase);
    private string _lastError = "";
    private string? _lastSavedPath;
    private string _activeProfileName = "";
    private bool _intentionalStop;

    private Process? _ffmpegProc;
    private EncoderChoice? _activeEncoder;
    private string _captureMethod = "";
    private CaptureStats _stats = new();
    private int _restarts;
    // One entry per audio track, in the order ffmpeg sees them
    private readonly List<WasapiPipeSession> _audioSessions = new();
    private readonly Dictionary<WasapiPipeSession, AudioAppItem> _slotOwners = new();
    private string? _directOutputPath;
    private string? _sessionBufferDir;
    private ReplayRing? _ring;
    private CancellationTokenSource? _prunerCts;
    private readonly List<DateTimeOffset> _markers = new();

    public ClipRecorder(GameCatalog catalog, Action<string, List<double>> onClipSaved, Action<object> onStateChanged)
    {
        _catalog = catalog;
        _onClipSaved = onClipSaved;
        CleanupStaleBufferDirs();

        // State goes out through a queue on its own task. Calling listeners directly while holding _lock
        // could deadlock with the window thread, which takes the same lock when it closes.
        _ = Task.Run(async () =>
        {
            await foreach (var st in _stateEvents.Reader.ReadAllAsync())
            {
                try { onStateChanged(st); }
                catch (Exception ex) { Log.Error("nagrywanie", "Błąd przy zgłaszaniu stanu nagrywania", ex); }
            }
        });
    }

    /// <summary>Begins watching for games. Separate from the constructor so the owner is fully built first.</summary>
    public void StartBackgroundWork()
    {
        RecoverUnfinishedRecordings();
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
        catch (Exception ignored) { Log.Ignored(ignored); }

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
                                try { freed += new FileInfo(f).Length; } catch (Exception ignored) { Log.Ignored(ignored); }
                            Directory.Delete(sub, true);
                        }
                        catch (Exception ex) { Log.Warn("nagrywanie", $"Nie udało się usunąć starego bufora {name}", ex); }
                    }
                }
                foreach (var f in Directory.EnumerateFiles(root))
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith("ram_", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("tail_", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("concat_", StringComparison.OrdinalIgnoreCase))
                    {
                        try { freed += new FileInfo(f).Length; File.Delete(f); } catch (Exception ignored) { Log.Ignored(ignored); }
                    }
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        return freed;
    }

    public static bool IsModernCodec(string? codec) =>
        EncoderCatalog.Resolve(ConfigStore.Load().EncoderPreference, codec).Codec is "av1" or "hevc";

    public static double EstimateBufferMb(RecorderConfig s)
    {
        var q = QualityPresets.TryGetValue(s.Quality ?? "high", out var qp) ? qp : QualityPresets["high"];
        int vKbps = IsModernCodec(s.VideoCodec) ? q.ModernKbps : q.H264Kbps;
        double aKbps = string.Equals(s.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase) ? 384.0 : 160.0;
        return Math.Round((vKbps + aKbps) * Math.Max(10, s.BufferSeconds) / 8192.0, 0);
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
                if (_ring != null)
                {
                    var (bytes, oldest) = _ring.Usage();
                    ramMb = Math.Round(bytes / (1024.0 * 1024.0), 1);
                    if (oldest.HasValue)
                        buffered = Math.Min((int)Math.Round((DateTimeOffset.UtcNow - oldest.Value).TotalSeconds), _activeSettings.BufferSeconds);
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
                tracks = _audioSessions.Where(s => s.IsAssigned).Select(s => s.TrackLabel).ToList(),
                settings = _activeSettings,
                last_error = _lastError,
                last_saved_path = _lastSavedPath,
                detected_game = _detectedGame,
                active_profile = _activeProfileName,
                paused_drm = _pausedByDrm,
                pause_reason = _pauseReason,
                markers_count = _markers.Count,
                encoder = _mode == "idle" ? "" : _activeEncoder?.Label ?? "",
                wasapi_ready = true
            };
        }
    }

    public object Diagnostics()
    {
        lock (_lock)
        {
            return new
            {
                active = _mode != "idle",
                mode = _mode,
                encoder = _activeEncoder?.Label ?? "",
                encoder_name = _activeEncoder?.Name ?? "",
                hardware = _activeEncoder?.IsHardware ?? false,
                capture_method = _captureMethod,
                running_sec = _mode != "idle" ? Math.Round((DateTimeOffset.UtcNow - _startedAt).TotalSeconds) : 0,
                restarts = _restarts,
                stats = _stats.Snapshot(),
                audio_tracks = _audioSessions.Where(s => s.IsAssigned).Select(s => new { name = s.TrackLabel, error = s.Error }).ToList(),
                free_audio_slots = _audioSessions.Count(s => !s.IsAssigned),
                last_error = _lastError
            };
        }
    }

    public bool IsReplayActive { get { lock (_lock) return _mode == "replay" || (_pausedByDrm && _resumeModeAfterDrm == "replay"); } }
    public bool IsActive { get { lock (_lock) return _mode != "idle" || _pausedByDrm; } }
    public bool IsRecording { get { lock (_lock) return _mode == "recording" || (_pausedByDrm && _resumeModeAfterDrm == "recording"); } }

    public int AddMarker()
    {
        int count;
        lock (_lock)
        {
            if (_mode == "idle") return 0;
            _markers.Add(DateTimeOffset.UtcNow);
            if (_markers.Count > 200) _markers.RemoveAt(0);
            count = _markers.Count;
            EmitState();
        }
        if (ConfigStore.Load().ClipSoundEnabled) Win32Helpers.PlayMarkerPingSound();
        return count;
    }

    private static readonly string[] MediaAppKeywords = { "spotify", "chrome", "firefox", "edge", "zen", "opera", "brave", "vivaldi", "vlc", "music", "itunes" };

    private static bool IsMediaApp(AudioAppItem a) => MediaAppKeywords.Any(kw =>
        a.name.Contains(kw, StringComparison.OrdinalIgnoreCase) || a.process.Contains(kw, StringComparison.OrdinalIgnoreCase));

    private static string AudioKey(AudioAppItem a) => $"{a.process}:{a.pid}";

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

    private static GameProfile? FindProfile(AppConfig cfg, string game) => string.IsNullOrWhiteSpace(game) ? null :
        cfg.GameProfiles.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.GameName) &&
            (string.Equals(p.GameName, game, StringComparison.OrdinalIgnoreCase) || game.Contains(p.GameName, StringComparison.OrdinalIgnoreCase)));

    public object Start(string mode, RecorderConfig settings, List<AudioAppItem>? manualSelectedApps = null)
    {
        lock (_lock)
        {
            _startedByAutoGame = false;
            return StartWithFallback(mode, settings, manualSelectedApps, fallbackLevel: 0);
        }
    }

    // fallbackLevel: 0 = frames stay on the graphics card, 1 = frames go through memory, 2 = slow GDI capture
    private object StartWithFallback(string mode, RecorderConfig settings, List<AudioAppItem>? manualSelectedApps, int fallbackLevel)
    {
        if (_mode != "idle") StopInternal(clearDrmState: false);

        var cfg = ConfigStore.Load();
        var profile = FindProfile(cfg, _detectedGame);
        _baseSettings = settings;
        if (mode == "replay" && profile != null) settings = CloneWithProfile(settings, profile);

        _intentionalStop = false;
        _pausedByDrm = false;
        _pauseReason = "";
        _resumeModeAfterDrm = null;
        _lastError = "";
        _activeSettings = settings;
        _activeProfileName = profile?.GameName ?? "";
        _activeManualApps = manualSelectedApps;
        _effectiveRamBuffer = mode == "replay" && ResolveEffectiveRamMode(settings);
        _markers.Clear();
        _stats = new CaptureStats();

        string jobTag = Guid.NewGuid().ToString("N")[..8];
        OpenAudio(settings, jobTag, profile?.MuteMedia == true, manualSelectedApps);

        var q = QualityPresets.TryGetValue(settings.Quality ?? "high", out var qp) ? qp : QualityPresets["high"];
        int fps = settings.Fps is 30 or 60 or 120 ? settings.Fps : 60;
        var enc = EncoderCatalog.Resolve(cfg.EncoderPreference, settings.VideoCodec);
        var video = BuildVideoInput(settings, enc, allowZeroCopy: fallbackLevel == 0, forceGdiFallback: fallbackLevel >= 2);

        // Small thread and queue limits keep ffmpeg from holding a pool of full-size frames per processor core
        var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-y", "-nostats", "-stats_period", "2", "-progress", "pipe:2",
            "-threads", "2", "-filter_threads", "1", "-filter_complex_threads", "1", "-thread_queue_size", "16" };
        args.AddRange(video.Args);
        foreach (var s in _audioSessions)
            args.AddRange(new[] { "-thread_queue_size", "64", "-probesize", "32", "-analyzeduration", "0", "-f", "s16le", "-ar", "48000", "-ch_layout", "stereo", "-i", s.PipePath });

        args.AddRange(new[] { "-map", "0:v:0" });
        for (int i = 0; i < _audioSessions.Count; i++) args.AddRange(new[] { "-map", $"{i + 1}:a:0" });
        if (video.Filter.Length > 0) args.AddRange(new[] { "-vf", video.Filter });

        args.AddRange(EncoderCatalog.CaptureArgs(enc, background: mode == "replay", enc.Codec == "h264" ? q.H264Kbps : q.ModernKbps, q.Cq, q.Crf, fps));
        AddAudioCodecArgs(args, settings);

        Directory.CreateDirectory(cfg.RecordingsDir);
        _sessionBufferDir = null;
        _directOutputPath = null;
        if (_effectiveRamBuffer)
        {
            args.AddRange(new[] { "-f", "matroska", "-cluster_time_limit", "2000", "-cluster_size_limit", "4194304", "pipe:1" });
        }
        else if (mode == "replay")
        {
            string baseBuf = !string.IsNullOrWhiteSpace(settings.DiskBufferDir) && Directory.Exists(settings.DiskBufferDir) ? settings.DiskBufferDir : AppPaths.BufferDir;
            _sessionBufferDir = Path.Combine(baseBuf, $"sess_{jobTag}");
            Directory.CreateDirectory(_sessionBufferDir);
            args.AddRange(new[] { "-f", "segment", "-segment_time", "2", "-reset_timestamps", "1", Path.Combine(_sessionBufferDir, "seg_%06d.mkv") });
        }
        else
        {
            string name = $"{ResolveSaveGameSlug(settings, "ClipForge")}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mkv";
            _directOutputPath = UniquePath(Path.Combine(cfg.RecordingsDir, name));
            // The library skips .part files, so an unfinished recording never shows up as a clip
            args.AddRange(new[] { "-f", "matroska", _directOutputPath + PartSuffix });
        }

        var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = _effectiveRamBuffer,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process proc;
        try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Nie udało się uruchomić FFmpeg"); }
        catch (Exception ex)
        {
            CleanupAudio();
            _lastError = ex.Message;
            Log.Error("nagrywanie", "Nie udało się uruchomić FFmpeg", ex);
            EmitState();
            throw;
        }
        Win32Helpers.AttachChildToKillOnExit(proc);

        if (proc.WaitForExit(750))
        {
            string err = LastMessages(proc.StandardError.ReadToEnd());
            proc.Dispose();
            CleanupAudio();
            RemoveSessionDir(_sessionBufferDir);
            _sessionBufferDir = null;
            if (_directOutputPath != null) TryDelete(_directOutputPath + PartSuffix);
            _directOutputPath = null;

            int next = video.ZeroCopy ? 1 : 2;
            if (fallbackLevel < 2 && next > fallbackLevel && (video.ZeroCopy || settings.CaptureMode is "monitor" or "window"))
            {
                Log.Warn("nagrywanie", $"Sposób „{video.Method}” z koderem {enc.Name} nie zadziałał, próbuję innego. {err}");
                return StartWithFallback(mode, _baseSettings, manualSelectedApps, next);
            }
            _lastError = err;
            Log.Error("nagrywanie", $"Nagrywanie nie wystartowało ({enc.Name}): {err}");
            EmitState();
            throw new InvalidOperationException("Nie udało się rozpocząć nagrywania: " + err);
        }

        _ffmpegProc = proc;
        _activeEncoder = enc;
        _captureMethod = video.Method;
        _mode = mode;
        _startedAt = DateTimeOffset.UtcNow;
        _lastAudioCheckAt = DateTimeOffset.UtcNow;
        Log.Info("nagrywanie", $"Start: {mode}, {enc.Name}, {video.Method}, {fps} kl./s, ścieżki: {string.Join(", ", _audioSessions.Where(s => s.IsAssigned).Select(s => s.TrackLabel))}");

        var stats = _stats;
        _ = Task.Run(() => WatchProcess(proc, stats));

        if (_effectiveRamBuffer)
        {
            var ring = new ReplayRing(Math.Max(settings.BufferSeconds + 8, 36));
            _ring = ring;
            _prunerCts = new CancellationTokenSource();
            var token = _prunerCts.Token;
            var stdout = proc.StandardOutput.BaseStream;
            _ = Task.Run(() =>
            {
                try { ring.ReadFrom(stdout, token); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* capture stopped */ }
                catch (Exception ex) { Log.Error("nagrywanie", "Bufor w pamięci przestał odbierać obraz", ex); }
            });
        }
        else if (_sessionBufferDir != null)
        {
            _prunerCts = new CancellationTokenSource();
            StartSegmentPruner(_sessionBufferDir, Math.Max(settings.BufferSeconds / 2 + 4, 18), _prunerCts.Token);
        }

        EmitState();
        return Status();
    }

    private void OpenAudio(RecorderConfig settings, string jobTag, bool muteMedia, List<AudioAppItem>? manualApps)
    {
        CleanupAudio();
        _activeAudioProcs.Clear();

        var apps = settings.AutoCaptureAllApps
            ? WasapiEngine.ListAudioApps(excludeSystemNoise: true).Where(a => !muteMedia || !IsMediaApp(a)).Take(MaxAppTracks).ToList()
            : manualApps?.Take(MaxAppTracks).ToList() ?? new List<AudioAppItem>();

        void Open(WasapiPipeSession sess, AudioAppItem? owner = null)
        {
            if (!sess.WaitPipeReady(2500))
            {
                Log.Warn("dźwięk", $"Nie udało się otworzyć ścieżki „{sess.TrackLabel}”");
                sess.Dispose();
                return;
            }
            _audioSessions.Add(sess);
            if (owner == null) return;
            _slotOwners[sess] = owner;
            _activeAudioProcs.Add(AudioKey(owner));
        }

        for (int i = 0; i < apps.Count; i++)
            Open(WasapiEngine.StartProcessLoopback(apps[i].pid, $"clipforge_{jobTag}_app_{i}", apps[i].name), apps[i]);

        // Reserve tracks for programs opened later, e.g. Discord started in the middle of a match
        bool spares = settings.AutoCaptureAllApps && settings.DynamicAudioRefresh && PerAppAudioSupported;
        if (spares)
        {
            for (int i = _audioSessions.Count; i < TotalAppSlots; i++)
                Open(WasapiEngine.StartSpare($"clipforge_{jobTag}_spare_{i}"));
        }

        if (settings.CaptureSystemAudio || (_audioSessions.Count == 0 && !muteMedia))
            Open(WasapiEngine.StartSystemLoopback($"clipforge_{jobTag}_sys", _audioSessions.Count == 0 ? "Dźwięk systemu" : "System (inne)"));

        if (settings.CaptureMic)
            Open(WasapiEngine.StartMicrophone(settings.MicDeviceId, $"clipforge_{jobTag}_mic", MicLabel));
    }

    private const string MicLabel = "Mikrofon";

    private void AddAudioCodecArgs(List<string> args, RecorderConfig settings)
    {
        if (_audioSessions.Count == 0) return;
        int mic = settings.MicLiveDenoise ? _audioSessions.FindIndex(a => a.TrackLabel == MicLabel) : -1;
        if (mic >= 0) args.AddRange(new[] { $"-filter:a:{mic}", "highpass=f=85,afftdn=nf=-25:tn=1" });

        if (string.Equals(settings.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase)) args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" });
        else args.AddRange(new[] { "-c:a", "libopus", "-b:a", "96k", "-vbr", "on" });

        for (int i = 0; i < _audioSessions.Count; i++)
            args.AddRange(new[] { $"-metadata:s:a:{i}", $"title={_audioSessions[i].TrackLabel}" });
    }

    /// <summary>Reads ffmpeg's messages and brings the capture back when it dies, e.g. after a resolution change.</summary>
    private async Task WatchProcess(Process proc, CaptureStats stats)
    {
        var tail = new Queue<string>();
        try
        {
            string? ln;
            while ((ln = proc.StandardError.ReadLine()) != null)
            {
                if (ln.Length == 0 || stats.TryParse(ln)) continue;
                tail.Enqueue(ln);
                if (tail.Count > 6) tail.Dequeue();
                Log.WarnThrottled("ffmpeg", ln);
            }
            proc.WaitForExit();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or IOException) { /* stopped by us */ }

        string prevMode;
        RecorderConfig settings;
        List<AudioAppItem>? apps;
        bool canRecover;
        lock (_lock)
        {
            if (_intentionalStop || _pausedByDrm || !ReferenceEquals(_ffmpegProc, proc)) return;
            prevMode = _mode;
            settings = _baseSettings;
            apps = _activeManualApps;
            _lastError = tail.Count > 0 ? string.Join(" | ", tail) : "Nagrywanie zakończyło się nieoczekiwanie";
            Log.Error("nagrywanie", "FFmpeg zakończył pracę sam: " + _lastError);

            string error = _lastError;
            StopInternal(clearDrmState: false);
            _lastError = error;
            _intentionalStop = false;

            var now = DateTimeOffset.UtcNow;
            while (_recoveryTimestamps.Count > 0 && (now - _recoveryTimestamps.Peek()).TotalSeconds > 60) _recoveryTimestamps.Dequeue();
            canRecover = _recoveryTimestamps.Count < 3;
            if (canRecover) { _recoveryTimestamps.Enqueue(now); _restarts++; }
        }

        if (canRecover)
        {
            await Task.Delay(1500); // let the resolution change or Alt+Tab settle
            lock (_lock)
            {
                if (_intentionalStop || _pausedByDrm || _mode != "idle") return;
                try { StartWithFallback(prevMode, settings, apps, 0); return; }
                catch (Exception ex) { Log.Error("nagrywanie", "Nie udało się wznowić nagrywania", ex); }
            }
        }
        Win32Helpers.PlayErrorAlertSound();
        EmitState();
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
        var tracks = SnapshotTracks();
        string? direct = _directOutputPath;
        string? sessDir = _sessionBufferDir;
        var start = _startedAt;
        var markers = _markers.Where(m => m >= start).Select(m => Math.Round((m - start).TotalSeconds, 2)).ToList();
        bool strip = _activeSettings.StripSilentTracks;
        bool wasRecording = _mode == "recording";

        var proc = _ffmpegProc;
        _ffmpegProc = null;
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.StandardInput.WriteLine("q");
                    proc.StandardInput.Flush();
                    if (!proc.WaitForExit(4000)) proc.Kill(true);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warn("nagrywanie", "FFmpeg nie zamknął się normalnie", ex);
                try { proc.Kill(true); } catch (Exception kex) when (kex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            proc.Dispose();
        }
        _prunerCts?.Cancel();
        _prunerCts = null;
        CleanupAudio();

        _mode = "idle";
        _activeAudioProcs.Clear();
        _directOutputPath = null;
        _sessionBufferDir = null;
        _ring?.Dispose();
        _ring = null;
        if (clearDrmState)
        {
            _pausedByDrm = false;
            _pauseReason = "";
            _resumeModeAfterDrm = null;
            _drmFirstSeenUtc = null;
        }
        RemoveSessionDir(sessDir);
        if (wasRecording && direct != null) QueueFinishRecording(direct, tracks, strip, markers);

        EmitState();
        return Status();
    }

    private void CleanupAudio()
    {
        // Closing several tracks one after another would add up their timeouts
        Parallel.ForEach(_audioSessions.ToArray(), s => s.Dispose());
        _audioSessions.Clear();
        _slotOwners.Clear();
    }

    private void EmitState() => _stateEvents.Writer.TryWrite(Status());

    private static string LastMessages(string stderr)
    {
        var probe = new CaptureStats();
        var lines = stderr.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !probe.TryParse(l)).TakeLast(4);
        return string.Join(" | ", lines);
    }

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
        // Give a just-finished recording a moment to be put in order; what is left is repaired at the next start
        Task[] left;
        lock (_finishTasks) left = _finishTasks.ToArray();
        Task.WaitAll(left, 15_000);
        _stateEvents.Writer.TryComplete();
    }
}
