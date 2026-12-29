using System.IO;

namespace ClipForge.Core;

/// <summary>Turning the buffer or a finished recording into a clip file.</summary>
public sealed partial class ClipRecorder
{
    private const string PartSuffix = ".part";
    private readonly List<Task> _finishTasks = new();
    private int _diskSaves;

    private sealed record TrackRef(int Index, string Label);

    /// <summary>Tracks that belong to a program. Unused reserve tracks are left out of the clip.</summary>
    private List<TrackRef> SnapshotTracks() => _audioSessions
        .Select((s, i) => (s, i)).Where(x => x.s.IsAssigned).Select(x => new TrackRef(x.i, x.s.TrackLabel)).ToList();

    public (string Path, string Filename) SaveReplayClip(int? customSeconds = null)
    {
        // Only the short snapshot happens under the lock; writing the file must not hold up the capture
        ReplayRing.Snapshot? snap = null;
        string? sessDir = null;
        string outPath;
        List<TrackRef> tracks;
        List<DateTimeOffset> markers;
        DateTimeOffset now, startedAt;
        int secs, trackCount;
        bool strip;

        lock (_lock)
        {
            if (_pausedByDrm) throw new InvalidOperationException("Nagrywanie jest teraz wstrzymane: " + _pauseReason);
            if (_mode != "replay") throw new InvalidOperationException("Bufor Replay nie jest włączony");
            secs = Math.Clamp(customSeconds ?? _activeSettings.BufferSeconds, 10, 7200);
            now = DateTimeOffset.UtcNow;
            startedAt = _startedAt;
            tracks = SnapshotTracks();
            trackCount = _audioSessions.Count;
            markers = _markers.ToList();
            strip = _activeSettings.StripSilentTracks;
            var cfg = ConfigStore.Load();
            Directory.CreateDirectory(cfg.RecordingsDir);
            outPath = UniquePath(Path.Combine(cfg.RecordingsDir, $"{ResolveSaveGameSlug(_activeSettings, "Screen")}_Replay_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mkv"));

            if (_ring != null)
            {
                snap = _ring.TakeLast(secs, now, startedAt)
                    ?? throw new InvalidOperationException("Bufor zbiera pierwsze sekundy nagrania — spróbuj za chwilę");
            }
            else
            {
                sessDir = _sessionBufferDir ?? throw new InvalidOperationException("Katalog bufora Replay nie istnieje");
                Interlocked.Increment(ref _diskSaves);
            }
            // Reserve the name, so a second hotkey pressed in the same second gets another one
            File.WriteAllBytes(outPath + PartSuffix, Array.Empty<byte>());
        }

        try
        {
            DateTimeOffset origin;
            if (snap != null)
            {
                origin = snap.Origin;
                string raw = Path.Combine(AppPaths.BufferDir, $"ram_{Guid.NewGuid().ToString("N")[..8]}.mkv");
                try
                {
                    Directory.CreateDirectory(AppPaths.BufferDir);
                    using (snap)
                    using (var fs = new FileStream(raw, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                        snap.WriteTo(fs);
                    Remux(new[] { "-i", raw }, outPath, KeepTracks(raw, tracks, trackCount, strip));
                }
                finally { TryDelete(raw); }
            }
            else origin = SaveFromSegments(sessDir!, secs, now, outPath, tracks, trackCount, strip);

            var rel = markers.Where(m => m >= origin && m <= now)
                .Select(m => Math.Round((m - origin).TotalSeconds, 2))
                .Where(s => s >= 0 && s <= secs + 4).ToList();
            lock (_lock) _lastSavedPath = outPath;
            EmitState();
            _onClipSaved(outPath, rel);
            Log.Info("nagrywanie", $"Zapisano klip {Path.GetFileName(outPath)}");
            return (outPath, Path.GetFileName(outPath));
        }
        catch (Exception ex)
        {
            TryDelete(outPath + PartSuffix);
            Log.Error("nagrywanie", "Nie udało się zapisać klipu", ex);
            throw;
        }
        finally
        {
            if (sessDir != null)
            {
                Interlocked.Decrement(ref _diskSaves);
                bool ended;
                lock (_lock) ended = _sessionBufferDir != sessDir;
                if (ended) RemoveSessionDir(sessDir);
            }
        }
    }

    private static DateTimeOffset SaveFromSegments(string dir, int secs, DateTimeOffset now, string outPath, List<TrackRef> tracks, int trackCount, bool strip)
    {
        var segs = Directory.GetFiles(dir, "seg_*.mkv").OrderBy(x => x).ToArray();
        if (segs.Length == 0) throw new InvalidOperationException("Bufor zbiera pierwsze sekundy nagrania — spróbuj za chwilę");

        string tag = Guid.NewGuid().ToString("N")[..6];
        string tail = Path.Combine(dir, $"tail_{tag}.mkv");
        string list = Path.Combine(dir, $"concat_{tag}.txt");
        try
        {
            var parts = segs[..^1].ToList();
            // The newest segment is still being written, so work on a copy of it
            using (var src = new FileStream(segs[^1], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (src.Length > 4096)
                {
                    using var dst = new FileStream(tail, FileMode.Create, FileAccess.Write);
                    src.CopyTo(dst);
                    parts.Add(tail);
                }
            }
            if (parts.Count == 0) throw new InvalidOperationException("Bufor zbiera pierwsze sekundy nagrania — spróbuj za chwilę");
            var chosen = parts.TakeLast(Math.Max(secs / 2 + 1, 2)).ToArray();
            File.WriteAllLines(list, chosen.Select(s => $"file '{s.Replace("'", "'\\''")}'"));
            var input = new[] { "-f", "concat", "-safe", "0", "-i", list };
            Remux(input, outPath, KeepTracks(list, tracks, trackCount, strip, isConcatList: true));
            return now.AddSeconds(-(chosen.Length * 2));
        }
        finally
        {
            TryDelete(list);
            TryDelete(tail);
        }
    }

    private static List<TrackRef> KeepTracks(string file, List<TrackRef> tracks, int trackCount, bool strip, bool isConcatList = false)
    {
        if (!strip || tracks.Count <= 1) return tracks;
        var loud = MediaEngine.DetectActiveAudioTrackIndices(file, trackCount, isConcatList, tracks.Select(t => t.Index).ToList());
        var kept = tracks.Where(t => loud.Contains(t.Index)).ToList();
        return kept.Count > 0 ? kept : tracks.Take(1).ToList();
    }

    /// <summary>Copies the chosen tracks into a tidy file. It gets its real name only when it is complete.</summary>
    private static void Remux(string[] input, string outPath, List<TrackRef> tracks)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-fflags", "+genpts", "-err_detect", "ignore_err" };
        args.AddRange(input);
        args.AddRange(new[] { "-map", "0:v:0" });
        foreach (var t in tracks) args.AddRange(new[] { "-map", $"0:a:{t.Index}?" });
        for (int k = 0; k < tracks.Count; k++) args.AddRange(new[] { $"-metadata:s:a:{k}", $"title={tracks[k].Label}" });
        string part = outPath + PartSuffix;
        args.AddRange(new[] { "-c", "copy", "-f", "matroska", part });

        var r = FfmpegRunner.Run(args, TimeSpan.FromMinutes(10));
        if (!r.Ok || !File.Exists(part) || new FileInfo(part).Length < 4096)
            throw new InvalidOperationException("Błąd zapisu klipu: " + (r.TimedOut ? "przekroczono czas" : r.StdErr.Trim()));
        File.Move(part, outPath, overwrite: true);
    }

    private void QueueFinishRecording(string outPath, List<TrackRef>? tracks, bool strip, List<double> markers)
    {
        var task = Task.Run(() =>
        {
            try { FinishRecording(outPath, tracks, strip, markers); }
            catch (Exception ex) { Log.Error("nagrywanie", $"Nie udało się dokończyć nagrania {Path.GetFileName(outPath)}", ex); }
        });
        lock (_finishTasks)
        {
            _finishTasks.RemoveAll(t => t.IsCompleted);
            _finishTasks.Add(task);
        }
    }

    private void FinishRecording(string outPath, List<TrackRef>? tracks, bool strip, List<double> markers)
    {
        string part = outPath + PartSuffix;
        if (!File.Exists(part)) return;
        if (new FileInfo(part).Length < 16384) { TryDelete(part); return; }

        bool tidied = false;
        if (tracks != null && tracks.Count > 0)
        {
            string tmp = outPath + ".tidy";
            try
            {
                int count = tracks.Max(t => t.Index) + 1;
                Remux(new[] { "-i", part }, tmp, KeepTracks(part, tracks, count, strip));
                File.Move(tmp, outPath, overwrite: true);
                TryDelete(part);
                tidied = true;
            }
            catch (Exception ex)
            {
                Log.Warn("nagrywanie", "Zostawiam nagranie bez porządkowania ścieżek", ex);
                TryDelete(tmp);
                TryDelete(tmp + PartSuffix);
            }
        }
        if (!tidied) File.Move(part, outPath, overwrite: true);
        lock (_lock) _lastSavedPath = outPath;
        EmitState();
        _onClipSaved(outPath, markers);
    }

    /// <summary>A crash or power cut leaves a .part file behind; Matroska stays readable, so it can be kept.</summary>
    private void RecoverUnfinishedRecordings()
    {
        try
        {
            string dir = ConfigStore.Load().RecordingsDir;
            if (!Directory.Exists(dir)) return;
            foreach (var part in Directory.GetFiles(dir, "*.mkv" + PartSuffix))
            {
                string outPath = part[..^PartSuffix.Length];
                if (new FileInfo(part).Length < 16384 || part.Contains(".tidy", StringComparison.Ordinal)) { TryDelete(part); continue; }
                Log.Info("nagrywanie", $"Odzyskuję przerwane nagranie {Path.GetFileName(outPath)}");
                QueueFinishRecording(UniqueForRecovery(part, outPath), null, false, new List<double>());
            }
        }
        catch (Exception ex) { Log.Error("nagrywanie", "Nie udało się sprawdzić przerwanych nagrań", ex); }
    }

    private static string UniqueForRecovery(string part, string outPath)
    {
        if (!File.Exists(outPath)) return outPath;
        string free = UniquePath(outPath);
        File.Move(part, free + PartSuffix);
        return free;
    }

    private void StartSegmentPruner(string dir, int maxSegs, CancellationToken token)
    {
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (Volatile.Read(ref _diskSaves) == 0)
                    {
                        var segs = Directory.GetFiles(dir, "seg_*.mkv").OrderBy(x => x).ToArray();
                        foreach (var old in segs.Take(Math.Max(0, segs.Length - maxSegs))) TryDelete(old);
                    }
                    await Task.Delay(2000, token);
                }
                catch (OperationCanceledException) { break; }
                catch (IOException ex) { Log.WarnThrottled("nagrywanie", "Nie udało się posprzątać bufora na dysku", ex); }
            }
        });
    }

    private void RemoveSessionDir(string? dir)
    {
        if (dir == null || !Directory.Exists(dir) || Volatile.Read(ref _diskSaves) > 0) return;
        try { Directory.Delete(dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("nagrywanie", "Bufor na dysku zostanie usunięty przy następnym starcie", ex); }
    }

    private static string UniquePath(string path)
    {
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        string candidate = path;
        for (int i = 2; File.Exists(candidate) || File.Exists(candidate + PartSuffix); i++) candidate = Path.Combine(dir, $"{stem}_{i}{ext}");
        return candidate;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.WarnThrottled("pliki", $"Nie udało się usunąć {Path.GetFileName(path)}", ex); }
    }

    private string ResolveSaveGameSlug(RecorderConfig settings, string fallback)
    {
        if (settings.AutoDetectGameName)
        {
            var game = GameDetector.Detect(Win32Helpers.GetForegroundAppInfo(), _catalog, ConfigStore.Load().KnownGames);
            if (game != null) return SafeSlug(game.Name);
            if (!string.IsNullOrWhiteSpace(_detectedGame)) return SafeSlug(_detectedGame);
        }
        if (settings.CaptureMode == "window" && !string.IsNullOrWhiteSpace(settings.WindowTitle)) return SafeSlug(settings.WindowTitle);
        return fallback;
    }
}
