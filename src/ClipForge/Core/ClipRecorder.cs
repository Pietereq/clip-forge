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

    private readonly object _lock = new();
    private readonly Action<string> _onClipSaved;
    private readonly Action<object> _onStateChanged;

    private string _mode = "idle"; // "idle" | "replay" | "recording"
    private DateTimeOffset _startedAt;
    private RecorderConfig _activeSettings = new();
    private List<string> _activeTracks = new();
    private string _lastError = "";
    private string? _lastSavedPath;

    private Process? _ffmpegProc;
    private readonly List<WasapiPipeSession> _audioSessions = new();
    private string? _directOutputPath;
    private string? _sessionBufferDir;
    private CancellationTokenSource? _prunerCts;

    public ClipRecorder(Action<string> onClipSaved, Action<object> onStateChanged)
    {
        _onClipSaved = onClipSaved;
        _onStateChanged = onStateChanged;
    }

    public object Status()
    {
        lock (_lock)
        {
            double elapsed = _mode != "idle" ? Math.Round((DateTimeOffset.UtcNow - _startedAt).TotalSeconds, 1) : 0;
            int buffered = 0;
            if (_mode == "replay" && _sessionBufferDir != null && Directory.Exists(_sessionBufferDir))
            {
                int count = Directory.GetFiles(_sessionBufferDir, "seg_*.mkv").Length;
                buffered = Math.Min(count * 2, _activeSettings.BufferSeconds);
            }
            return new
            {
                mode = _mode,
                elapsed_sec = elapsed,
                buffered_sec = buffered,
                tracks = _activeTracks.ToList(),
                settings = _activeSettings,
                last_error = _lastError,
                last_saved_path = _lastSavedPath,
                wasapi_ready = true
            };
        }
    }

    public bool IsReplayActive { get { lock (_lock) return _mode == "replay"; } }

    public object Start(string mode, RecorderConfig settings, List<AudioAppItem>? manualSelectedApps = null)
    {
        lock (_lock)
        {
            if (_mode != "idle") Stop();

            _lastError = "";
            _activeSettings = settings;
            _activeTracks = new List<string>();
            _audioSessions.Clear();

            string jobTag = Guid.NewGuid().ToString("N")[..8];
            var audioInputs = new List<(string PipePath, string Label)>();

            // 1. AUTO-CAPTURE ALL ACTIVE AUDIO APPS (Default!) or Manual Selected Apps
            var targetApps = new List<AudioAppItem>();
            if (settings.AutoCaptureAllApps)
            {
                // Automatically capture every active/present non-system app (Game, Discord, Spotify, Browser...)
                targetApps = WasapiEngine.ListAudioApps(excludeSystemNoise: true).Take(6).ToList();
            }
            else if (manualSelectedApps != null && manualSelectedApps.Count > 0)
            {
                targetApps = manualSelectedApps.Take(6).ToList();
            }

            for (int i = 0; i < targetApps.Count; i++)
            {
                var app = targetApps[i];
                string pipeName = $"clipforge_{jobTag}_app_{i}";
                var sess = WasapiEngine.StartProcessLoopback(app.pid, pipeName, app.name);
                if (sess.WaitPipeReady(2500))
                {
                    _audioSessions.Add(sess);
                    audioInputs.Add((sess.PipePath, app.name));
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
            int fps = settings.Fps is 30 or 60 ? settings.Fps : 60;
            bool useNvenc = cfg.PreferNvenc && MediaEngine.IsNvencAvailable();

            var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-y", "-thread_queue_size", "512" };
            args.AddRange(vidArgs);

            foreach (var (pipePath, _) in audioInputs)
            {
                args.AddRange(new[] { "-thread_queue_size", "1024", "-f", "s16le", "-ar", "48000", "-ac", "2", "-i", pipePath });
            }

            args.AddRange(new[] { "-map", "0:v:0" });
            for (int i = 0; i < audioInputs.Count; i++)
                args.AddRange(new[] { "-map", $"{i + 1}:a:0" });

            if (!string.IsNullOrEmpty(vf)) args.AddRange(new[] { "-vf", vf });

            if (useNvenc)
            {
                args.AddRange(new[]
                {
                    "-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr",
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

            if (mode == "replay")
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
                string slug = SafeSlug(string.IsNullOrWhiteSpace(settings.WindowTitle) ? "ClipForge" : settings.WindowTitle);
                string outPath = Path.Combine(cfg.RecordingsDir, $"{slug}_{ts}.mkv");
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
                RedirectStandardOutput = false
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

            Task.Run(() =>
            {
                try { while (proc.StandardError.ReadLine() != null) { } } catch { }
            });

            if (mode == "replay" && _sessionBufferDir != null)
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

    public (string Path, string Filename) SaveReplayClip(int? customSeconds = null)
    {
        lock (_lock)
        {
            if (_mode != "replay" || _sessionBufferDir == null)
                throw new InvalidOperationException("Bufor Replay nie jest włączony");

            var segs = Directory.GetFiles(_sessionBufferDir, "seg_*.mkv").OrderBy(x => x).ToArray();
            var completed = segs.Length > 1 ? segs[..^1] : segs;
            if (completed.Length == 0)
                throw new InvalidOperationException("Bufor zbiera pierwsze sekundy nagrania — spróbuj za chwilę");

            int secs = Math.Clamp(customSeconds ?? _activeSettings.BufferSeconds, 10, 1800);
            int needed = Math.Max(secs / 2, 2);
            var chosen = completed.TakeLast(needed).ToArray();

            var cfg = ConfigStore.Load();
            Directory.CreateDirectory(cfg.RecordingsDir);
            string ts = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string slug = SafeSlug(string.IsNullOrWhiteSpace(_activeSettings.WindowTitle) ? "Replay" : _activeSettings.WindowTitle);
            string outPath = Path.Combine(cfg.RecordingsDir, $"{slug}_Replay_{ts}.mkv");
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
                foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", listFile, "-map", "0", "-c", "copy", outPath })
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
            }

            _lastSavedPath = outPath;
            EmitState();
            Task.Run(() => _onClipSaved(outPath));
            return (outPath, Path.GetFileName(outPath));
        }
    }

    public object Stop()
    {
        lock (_lock)
        {
            string prevMode = _mode;
            string? savedDirect = _directOutputPath;
            string? sessDir = _sessionBufferDir;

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
            _directOutputPath = null;
            _sessionBufferDir = null;

            if (sessDir != null && Directory.Exists(sessDir))
            {
                try { Directory.Delete(sessDir, true); } catch { }
            }

            if (prevMode == "recording" && savedDirect != null && File.Exists(savedDirect) && new FileInfo(savedDirect).Length > 16384)
            {
                _lastSavedPath = savedDirect;
                Task.Run(() => _onClipSaved(savedDirect));
            }

            EmitState();
            return Status();
        }
    }

    private (List<string> Args, string Vf) BuildVideoInput(RecorderConfig s)
    {
        int fps = s.Fps is 30 or 60 ? s.Fps : 60;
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

        var ddaArgs = new List<string>
        {
            "-filter_complex_threads", "2",
            "-f", "lavfi",
            "-i", $"ddagrab=output_idx={idx}:framerate={fps}:draw_mouse=1"
        };
        var ddaVf = new List<string> { "hwdownload,format=bgra" };
        if (targetH.HasValue && mon.Height > targetH.Value)
            ddaVf.Add($"scale=-2:{targetH.Value}:flags=fast_bilinear");
        ddaVf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p");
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

    public void Dispose() => Stop();
}
