using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class ClipRecorder : IDisposable
{
    public static readonly Dictionary<string, (string Label, int BitrateKbps, int Cq, int Crf)> QualityPresets = new()
    {
        ["low"] = ("Niskie", 4000, 31, 29),
        ["medium"] = ("Średnie", 8000, 26, 25),
        ["high"] = ("Wysokie", 15000, 22, 21),
        ["very_high"] = ("Bardzo wysokie", 24000, 18, 18),
        ["ultra"] = ("Ultra", 40000, 14, 15),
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
    private const long MaxRamBufferBytes = 1_500_000_000L; // 1.5 GB safety ceiling

    private readonly object _lock = new();
    private readonly object _ramLock = new();
    private readonly GameCatalog _catalog;
    private readonly Action<string, List<double>> _onClipSaved;
    private readonly Action<object> _onStateChanged;

    private string _mode = "idle"; // "idle" | "replay" | "recording"
    private DateTimeOffset _startedAt;
    private RecorderConfig _activeSettings = new();
    private List<AudioAppItem>? _activeManualApps;
    private List<string> _activeTracks = new();
    private HashSet<string> _activeAudioProcs = new(StringComparer.OrdinalIgnoreCase);
    private string _lastError = "";
    private string? _lastSavedPath;
    private string _detectedGame = "";
    private bool _pausedByDrm;
    private string _pauseReason = "";
    private string? _resumeModeAfterDrm;
    private bool _startedByAutoGame;
    private DateTimeOffset _lastGameSeenAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAudioCheckAt = DateTimeOffset.MinValue;
    private bool _intentionalStop;

    private Process? _ffmpegProc;
    private readonly List<WasapiPipeSession> _audioSessions = new();
    private string? _directOutputPath;
    private string? _sessionBufferDir;
    private CancellationTokenSource? _prunerCts;
    private CancellationTokenSource? _supervisorCts;

    // In-memory Matroska Cluster Ring Buffer (0 SSD writes!)
    private byte[]? _mkvHeader;
    private readonly List<(DateTimeOffset Ts, byte[] Data)> _ramClusters = new();
    private MemoryStream _currentCluster = new();
    private long _ramTotalBytes;

    // Live session markers (wall-clock UTC timestamps)
    private readonly List<DateTimeOffset> _markers = new();

    public ClipRecorder(GameCatalog catalog, Action<string, List<double>> onClipSaved, Action<object> onStateChanged)
    {
        _catalog = catalog;
        _onClipSaved = onClipSaved;
        _onStateChanged = onStateChanged;
        StartSupervisor();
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
                if (_activeSettings.RamBuffer)
                {
                    lock (_ramLock)
                    {
                        ramMb = Math.Round((_ramTotalBytes + _currentCluster.Length) / (1024.0 * 1024.0), 1);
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
                ram_buffer = _activeSettings.RamBuffer,
                ram_mb = ramMb,
                tracks = _activeTracks.ToList(),
                settings = _activeSettings,
                last_error = _lastError,
                last_saved_path = _lastSavedPath,
                detected_game = _detectedGame,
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

        // 1. Detect active game name
        string? game = Win32Helpers.DetectActiveGameName(fg, _catalog, out bool isGame);
        if (isGame && !string.IsNullOrWhiteSpace(game))
        {
            _lastGameSeenAt = DateTimeOffset.UtcNow;
            if (!string.Equals(_detectedGame, game, StringComparison.OrdinalIgnoreCase))
            {
                _detectedGame = game;
                if (_mode != "idle") EmitState();
            }
        }

        // 2. DRM / Netflix / Privacy Auto-Pause (user-toggleable in Settings!)
        if (recCfg.PauseOnDrmPrivacy)
        {
            bool isDrm = Win32Helpers.IsDrmOrPrivateWindow(fg, out string reason);
            if (isDrm)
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
            else if (_pausedByDrm)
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
        else if (_pausedByDrm)
        {
            // User turned OFF privacy pause while paused -> resume immediately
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

        // 4. Dynamic Audio App Refresh (catches newly launched game / Discord while Replay is already running!)
        if (_mode == "replay" && !_pausedByDrm && recCfg.AutoCaptureAllApps && recCfg.DynamicAudioRefresh)
        {
            if ((DateTimeOffset.UtcNow - _lastAudioCheckAt).TotalSeconds >= 5 &&
                (DateTimeOffset.UtcNow - _startedAt).TotalSeconds >= 6)
            {
                _lastAudioCheckAt = DateTimeOffset.UtcNow;
                var currentApps = WasapiEngine.ListAudioApps(excludeSystemNoise: true).Take(6).ToList();
                bool hasNewApp = false;
                lock (_lock)
                {
                    foreach (var a in currentApps)
                    {
                        string key = $"{a.process}:{a.pid}";
                        if (!_activeAudioProcs.Contains(key) && _activeAudioProcs.Count < 6)
                        {
                            hasNewApp = true;
                            break;
                        }
                    }
                }
                if (hasNewApp)
                {
                    // Refresh capture cleanly to add the new app's isolated audio track
                    try { Start("replay", _activeSettings, _activeManualApps, preserveRamBuffer: false); } catch { }
                }
            }
        }
    }

    public object Start(string mode, RecorderConfig settings, List<AudioAppItem>? manualSelectedApps = null, bool preserveRamBuffer = false)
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
            _activeTracks = new List<string>();
            _activeAudioProcs.Clear();
            _audioSessions.Clear();
            _markers.Clear();

            if (!preserveRamBuffer)
            {
                lock (_ramLock)
                {
                    _mkvHeader = null;
                    _ramClusters.Clear();
                    _currentCluster.Dispose();
                    _currentCluster = new MemoryStream();
                    _ramTotalBytes = 0;
                }
            }

            string jobTag = Guid.NewGuid().ToString("N")[..8];
            var audioInputs = new List<(string PipePath, string Label)>();

            // 1. AUTO-CAPTURE ALL ACTIVE AUDIO APPS or Manual Selected Apps
            var targetApps = new List<AudioAppItem>();
            if (settings.AutoCaptureAllApps)
                targetApps = WasapiEngine.ListAudioApps(excludeSystemNoise: true).Take(6).ToList();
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
            var (vidArgs, vf) = BuildVideoInput(settings);
            var q = QualityPresets.TryGetValue(settings.Quality, out var qp) ? qp : QualityPresets["very_high"];
            int fps = settings.Fps is 30 or 60 or 120 ? settings.Fps : 60;
            bool useNvenc = cfg.PreferNvenc && MediaEngine.IsNvencAvailable();
            string vCodec = (settings.VideoCodec ?? "h264").ToLowerInvariant();

            var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-y", "-thread_queue_size", "512" };
            args.AddRange(vidArgs);

            foreach (var (pipePath, _) in audioInputs)
                args.AddRange(new[] { "-thread_queue_size", "1024", "-f", "s16le", "-ar", "48000", "-ac", "2", "-i", pipePath });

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
                    _ => "h264_nvenc"
                };
                args.AddRange(new[]
                {
                    "-c:v", nvEnc, "-preset", "p4", "-rc", "vbr",
                    "-cq", q.Cq.ToString(),
                    "-b:v", $"{q.BitrateKbps}k",
                    "-maxrate", $"{(int)(q.BitrateKbps * 1.35)}k",
                    "-bufsize", $"{q.BitrateKbps * 2}k",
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
                args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
                for (int i = 0; i < audioInputs.Count; i++)
                    args.AddRange(new[] { $"-metadata:s:a:{i}", $"title={audioInputs[i].Label}" });
            }

            Directory.CreateDirectory(cfg.RecordingsDir);
            bool useRamPipe = mode == "replay" && settings.RamBuffer;

            if (useRamPipe)
            {
                _sessionBufferDir = null;
                _directOutputPath = null;
                args.AddRange(new[] { "-f", "matroska", "-cluster_time_limit", "2000", "-cluster_size_limit", "4194304", "pipe:1" });
            }
            else if (mode == "replay")
            {
                string sessDir = Path.Combine(AppPaths.BufferDir, $"sess_{jobTag}");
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
            Thread.Sleep(650);
            if (proc.HasExited)
            {
                string err = proc.StandardError.ReadToEnd();
                CleanupAudio();
                _lastError = err.Trim();
                _mode = "idle";
                EmitState();
                throw new InvalidOperationException("Nie udało się rozpocząć nagrywania: " + _lastError);
            }

            _ffmpegProc = proc;
            _mode = mode;
            _startedAt = DateTimeOffset.UtcNow;
            _lastAudioCheckAt = DateTimeOffset.UtcNow;

            // Monitor stderr & unexpected exit alert
            Task.Run(() =>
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
                    lock (_lock)
                    {
                        _lastError = string.IsNullOrWhiteSpace(lastLine) ? "Nagrywanie zakończyło się nieoczekiwanie" : lastLine;
                        _mode = "idle";
                        CleanupAudio();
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

    private void ReadRamMatroskaLoop(Stream stdout, int keepSeconds, CancellationToken token)
    {
        byte[] buf = new byte[65536];
        var pending = new List<byte>(131072);
        bool headerFound = false;

        try
        {
            while (!token.IsCancellationRequested)
            {
                int n = stdout.Read(buf, 0, buf.Length);
                if (n <= 0) break;

                for (int i = 0; i < n; i++) pending.Add(buf[i]);

                while (true)
                {
                    int searchFrom = headerFound ? 4 : 0;
                    int idx = FindPattern(pending, ClusterId, searchFrom);
                    if (idx < 0) break;

                    if (!headerFound)
                    {
                        byte[] hdr = pending.GetRange(0, idx).ToArray();
                        lock (_ramLock) { _mkvHeader = hdr; }
                        pending.RemoveRange(0, idx);
                        headerFound = true;
                    }
                    else
                    {
                        byte[] cluster = pending.GetRange(0, idx).ToArray();
                        pending.RemoveRange(0, idx);
                        var now = DateTimeOffset.UtcNow;
                        lock (_ramLock)
                        {
                            _ramClusters.Add((now, cluster));
                            _ramTotalBytes += cluster.Length;
                            var cutoff = now.AddSeconds(-keepSeconds);
                            while (_ramClusters.Count > 2 && (_ramClusters[0].Ts < cutoff || _ramTotalBytes > MaxRamBufferBytes))
                            {
                                _ramTotalBytes -= _ramClusters[0].Data.Length;
                                _ramClusters.RemoveAt(0);
                            }
                        }
                    }
                }

                // Keep live tail bytes updated so SaveReplayClip NEVER loses the last 0-2 seconds!
                if (headerFound && pending.Count > 0)
                {
                    lock (_ramLock)
                    {
                        _currentCluster.SetLength(0);
                        var arr = pending.ToArray();
                        _currentCluster.Write(arr, 0, arr.Length);
                    }
                }
            }
        }
        catch { }
    }

    private static int FindPattern(List<byte> data, byte[] pattern, int startIndex)
    {
        int limit = data.Count - pattern.Length;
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

            int secs = Math.Clamp(customSeconds ?? _activeSettings.BufferSeconds, 10, 1800);
            var cfg = ConfigStore.Load();
            Directory.CreateDirectory(cfg.RecordingsDir);
            string ts = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string slug = ResolveSaveGameSlug(_activeSettings, "Replay");
            string outPath = Path.Combine(cfg.RecordingsDir, $"{slug}_Replay_{ts}.mkv");
            var now = DateTimeOffset.UtcNow;
            DateTimeOffset clipOrigin;

            if (_activeSettings.RamBuffer)
            {
                byte[]? header;
                List<byte[]> chunks;
                byte[] tail;
                lock (_ramLock)
                {
                    header = _mkvHeader;
                    var from = now.AddSeconds(-(secs + 1.5));
                    var matching = _ramClusters.Where(c => c.Ts >= from).ToList();
                    if (matching.Count == 0 && _ramClusters.Count > 0)
                        matching = _ramClusters.TakeLast(1).ToList();
                    clipOrigin = matching.Count > 0 ? matching[0].Ts : _startedAt;
                    chunks = matching.Select(c => c.Data).ToList();
                    tail = _currentCluster.ToArray();
                }

                if (header == null || (chunks.Count == 0 && tail.Length == 0))
                    throw new InvalidOperationException("Bufor RAM zbiera pierwsze sekundy nagrania — spróbuj za chwilę");

                string rawTemp = Path.Combine(AppPaths.BufferDir, $"ram_{Guid.NewGuid().ToString("N")[..8]}.mkv");
                Directory.CreateDirectory(AppPaths.BufferDir);
                try
                {
                    using (var fs = new FileStream(rawTemp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(header, 0, header.Length);
                        foreach (var c in chunks) fs.Write(c, 0, c.Length);
                        if (tail.Length > 16) fs.Write(tail, 0, tail.Length);
                    }

                    // Fast stream-copy remux so timestamps & duration metadata are 100% clean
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

                // Include completed segments + safe snapshot copy of the currently writing segment (never lose last 0-2s!)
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

            // Compute relative marker timestamps inside this saved clip
            var relMarkers = _markers
                .Where(m => m >= clipOrigin && m <= now)
                .Select(m => Math.Round((m - clipOrigin).TotalSeconds, 2))
                .Where(sec => sec >= 0 && sec <= secs + 4)
                .ToList();

            _lastSavedPath = outPath;
            EmitState();
            Task.Run(() => _onClipSaved(outPath, relMarkers));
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
        }

        lock (_ramLock)
        {
            _mkvHeader = null;
            _ramClusters.Clear();
            _currentCluster.SetLength(0);
            _ramTotalBytes = 0;
        }

        if (sessDir != null && Directory.Exists(sessDir))
        {
            try { Directory.Delete(sessDir, true); } catch { }
        }

        if (prevMode == "recording" && savedDirect != null && File.Exists(savedDirect) && new FileInfo(savedDirect).Length > 16384)
        {
            _lastSavedPath = savedDirect;
            Task.Run(() => _onClipSaved(savedDirect, directMarkers));
        }

        EmitState();
        return Status();
    }

    private (List<string> Args, string Vf) BuildVideoInput(RecorderConfig s)
    {
        int fps = s.Fps is 30 or 60 or 120 ? s.Fps : 60;
        int? targetH = ResolutionHeights.TryGetValue(s.Resolution, out var rh) ? rh : 1080;

        if (s.CaptureMode == "window" && !string.IsNullOrWhiteSpace(s.WindowTitle))
        {
            var args = new List<string> { "-f", "gdigrab", "-framerate", fps.ToString(), "-draw_mouse", "1", "-i", $"title={s.WindowTitle}" };
            var vfs = new List<string>();
            if (targetH.HasValue) vfs.Add($"scale=-2:'min(ih,{targetH.Value})':flags=fast_bilinear");
            vfs.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p");
            return (args, string.Join(",", vfs));
        }

        if (s.CaptureMode == "all_screens")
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
            hdrVf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p");
            return (hdrArgs, string.Join(",", hdrVf));
        }

        var ddaArgs = new List<string>
        {
            "-filter_complex_threads", "2",
            "-f", "lavfi",
            "-i", $"ddagrab=output_idx={idx}:framerate={fps}:draw_mouse=1:allow_fallback=1"
        };
        var ddaVf = new List<string>();
        // GPU D3D11 scaling before download reduces PCIe bandwidth dramatically on 1440p/4K monitors!
        if (targetH.HasValue && mon.Height > targetH.Value)
        {
            int scaledW = (int)Math.Round(mon.Width * (targetH.Value / (double)mon.Height));
            scaledW = Math.Max(2, scaledW - (scaledW % 2));
            ddaVf.Add($"scale_d3d11=width={scaledW}:height={targetH.Value}");
        }
        ddaVf.Add("hwdownload,format=bgra,scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p");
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
