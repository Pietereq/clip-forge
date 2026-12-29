using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace ClipForge.Core;

public sealed record TrimResult(string OutputPath, string Filename, long SizeBytes, double ElapsedSec, bool OriginalDeleted, List<KeepSegmentItem> Segments);
public sealed record MergeResult(string OutputPath, string Filename, long SizeBytes, double ElapsedSec);
public sealed record OptimizeResult(string OutputPath, long OldBytes, long NewBytes, string Encoder, bool Skipped, bool OriginalDeleted);

/// <summary>Whole-clip work: lossless trimming, merging and shrinking.</summary>
public static partial class CompressorEngine
{
    private static string Num(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>Cuts without re-encoding, so quality stays the same. Several kept fragments are joined in order.</summary>
    public static TrimResult LosslessTrim(string inputPath, double start, double end, bool deleteOriginal,
        List<KeepSegmentItem>? keepSegments = null, Action<double, string>? onProgress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var segments = NormalizeKeepSegments(keepSegments, start, end);
        string dir = Path.GetDirectoryName(inputPath) ?? AppPaths.RecordingsDir;
        string ext = Path.GetExtension(inputPath);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";
        string outPath = UniquePath(dir, $"{Sanitize(Path.GetFileNameWithoutExtension(inputPath))}_trim_{DateTime.Now:HHmmss}", ext);
        double total = segments.Sum(s => s.end - s.start);
        string[] fast = ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ? new[] { "-movflags", "+faststart" } : Array.Empty<string>();

        List<string> Cut(KeepSegmentItem seg, string target)
        {
            var a = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-ss", Num(Math.Max(seg.start, 0)), "-t", Num(Math.Max(seg.end - seg.start, 0.25)),
                "-i", inputPath, "-map", "0:v?", "-map", "0:a?", "-c", "copy", "-avoid_negative_ts", "make_zero" };
            a.AddRange(fast);
            a.Add(target);
            return a;
        }

        if (segments.Count == 1)
        {
            RunToFile(Cut(segments[0], outPath), total, outPath, onProgress, "Przycinanie bez utraty jakości", "Bezstratne przycinanie nie powiodło się", ct);
        }
        else
        {
            string tmpDir = Path.Combine(AppPaths.BufferDir, $"ll_{Guid.NewGuid().ToString("N")[..6]}");
            Directory.CreateDirectory(tmpDir);
            try
            {
                var parts = new List<string>();
                for (int i = 0; i < segments.Count; i++)
                {
                    string part = Path.Combine(tmpDir, $"part_{i:00}{ext}");
                    RunToFile(Cut(segments[i], part), segments[i].end - segments[i].start, part, null, "", "Błąd cięcia fragmentu", ct);
                    parts.Add(part);
                    onProgress?.Invoke((i + 1) * 80.0 / segments.Count, $"Wycinanie fragmentu {i + 1} z {segments.Count}");
                }
                string list = Path.Combine(tmpDir, "list.txt");
                File.WriteAllLines(list, parts.Select(s => $"file '{s.Replace("'", "'\\''")}'"));
                var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", list, "-map", "0", "-c", "copy" };
                args.AddRange(fast);
                args.Add(outPath);
                RunToFile(args, total, outPath, null, "", "Błąd bezstratnego sklejania fragmentów", ct);
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("eksport", "Nie udało się usunąć plików tymczasowych", ex); }
            }
        }

        bool deleted = deleteOriginal && Win32Helpers.MoveToRecycleBin(inputPath);
        return new TrimResult(Path.GetFullPath(outPath), Path.GetFileName(outPath), new FileInfo(outPath).Length, Math.Round(sw.Elapsed.TotalSeconds, 2), deleted, segments);
    }

    /// <summary>Joins clips into one 1080p60 film. Every audio track of each clip is mixed in; clips without sound get silence.</summary>
    public static MergeResult MergeClips(List<string> inputPaths, string outputDir, string encoderPreference,
        Action<double, string>? onProgress = null, CancellationToken ct = default)
    {
        if (inputPaths.Count < 2) throw new ArgumentException("Wybierz co najmniej 2 klipy do sklejenia");
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outputDir);
        string outPath = UniquePath(outputDir, $"Kompilacja_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}", ".mp4");
        var metas = inputPaths.Select(p => MediaEngine.ProbeVideo(p, saveImmediately: false)
            ?? throw new InvalidOperationException($"Nie można odczytać {Path.GetFileName(p)}")).ToList();

        List<string> Build(EncoderChoice enc)
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
            foreach (var p in inputPaths) args.AddRange(new[] { "-i", p });
            args.AddRange(new[] { "-filter_complex", BuildMergeFilter(metas), "-map", "[vout]", "-map", "[aout]" });
            args.AddRange(EncoderCatalog.QualityArgs(enc, 20));
            args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", outPath });
            return args;
        }

        double total = metas.Sum(m => m.duration);
        var encoder = EncoderCatalog.Resolve(encoderPreference, "h264");
        string stage = $"Sklejanie {inputPaths.Count} klipów";
        try { RunToFile(Build(encoder), total, outPath, onProgress, stage, "Błąd sklejania kompilacji", ct); }
        catch (InvalidOperationException ex) when (encoder.IsHardware)
        {
            Log.Warn("eksport", "Sklejanie na karcie graficznej nie wyszło, próbuję procesorem", ex);
            RunToFile(Build(new EncoderChoice("libx264", "cpu", "h264")), total, outPath, onProgress, stage + " (procesor)", "Błąd sklejania kompilacji", ct);
        }
        return new MergeResult(Path.GetFullPath(outPath), Path.GetFileName(outPath), new FileInfo(outPath).Length, Math.Round(sw.Elapsed.TotalSeconds, 2));
    }

    internal static string BuildMergeFilter(List<VideoMeta> clips)
    {
        const string norm = "aresample=48000:async=1,aformat=sample_fmts=fltp:channel_layouts=stereo";
        var fc = new List<string>();
        var ins = new System.Text.StringBuilder();
        for (int i = 0; i < clips.Count; i++)
        {
            string dur = Num(Math.Max(clips[i].duration, 0.1));
            int tracks = clips[i].audio_tracks.Count;
            fc.Add($"[{i}:v:0]scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,fps=60,setsar=1,format=yuv420p[v{i}]");
            if (tracks == 0) fc.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={dur},{norm}[a{i}]");
            else if (tracks == 1) fc.Add($"[{i}:a:0]{norm},apad=whole_dur={dur}[a{i}]");
            else
            {
                string all = string.Concat(Enumerable.Range(0, tracks).Select(t => $"[{i}:a:{t}]"));
                fc.Add($"{all}amix=inputs={tracks}:duration=longest:dropout_transition=0:normalize=0,alimiter=limit=0.95,{norm},apad=whole_dur={dur}[a{i}]");
            }
            ins.Append($"[v{i}][a{i}]");
        }
        fc.Add($"{ins}concat=n={clips.Count}:v=1:a=1[vout][aout]");
        return string.Join(";", fc);
    }

    /// <summary>Re-encodes a heavy clip into a smaller one and keeps every audible track with its name.</summary>
    public static OptimizeResult OptimizeClip(string inputPath, string encoderPreference, bool deleteOriginal, bool stripSilentTracks,
        Action<double, string>? onProgress = null, CancellationToken ct = default)
    {
        if (!File.Exists(inputPath)) throw new FileNotFoundException("Plik klipu nie istnieje", inputPath);
        long oldBytes = new FileInfo(inputPath).Length;
        var meta = MediaEngine.ProbeVideo(inputPath, saveImmediately: false) ?? throw new InvalidOperationException("Nie można odczytać klipu");
        int trackCount = meta.audio_tracks.Count;
        var tracks = stripSilentTracks ? MediaEngine.DetectActiveAudioTrackIndices(inputPath, trackCount) : Enumerable.Range(0, trackCount).ToList();

        string dir = Path.GetDirectoryName(inputPath) ?? AppPaths.RecordingsDir;
        string stem = Sanitize(Path.GetFileNameWithoutExtension(inputPath));
        string outPath = UniquePath(dir, stem.EndsWith("_opt", StringComparison.OrdinalIgnoreCase) ? stem : stem + "_opt", ".mkv");
        string part = outPath + ".part"; // the library ignores it until it is complete
        int cap = Math.Clamp((int)((meta.bitrate_kbps > 0 ? meta.bitrate_kbps : 12000) * 0.65), 2200, 8500);

        List<string> Build(EncoderChoice enc)
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", inputPath, "-map", "0:v:0" };
            foreach (int idx in tracks) args.AddRange(new[] { "-map", $"0:a:{idx}" });
            args.AddRange(EncoderCatalog.QualityArgs(enc, 26, cap));
            if (tracks.Count > 0) args.AddRange(new[] { "-c:a", "libopus", "-b:a", "96k", "-vbr", "on" });
            for (int k = 0; k < tracks.Count; k++)
                args.AddRange(new[] { $"-metadata:s:a:{k}", $"title={meta.audio_tracks.FirstOrDefault(t => t.index == tracks[k])?.title ?? $"Ścieżka {k + 1}"}" });
            args.AddRange(new[] { "-f", "matroska", part });
            return args;
        }

        var encoder = EncoderCatalog.Resolve(encoderPreference, "auto");
        try { RunToFile(Build(encoder), meta.duration, part, onProgress, $"Zmniejszanie: {encoder.Label}", "Błąd zmniejszania klipu", ct); }
        catch (InvalidOperationException ex) when (encoder.IsHardware)
        {
            Log.Warn("eksport", "Zmniejszanie na karcie graficznej nie wyszło, próbuję procesorem", ex);
            encoder = new EncoderChoice("libx264", "cpu", "h264");
            RunToFile(Build(encoder), meta.duration, part, onProgress, "Zmniejszanie procesorem", "Błąd zmniejszania klipu", ct);
        }

        long newBytes = new FileInfo(part).Length;
        double newDur = MediaEngine.ProbeVideo(part, saveImmediately: false)?.duration ?? 0;
        if (meta.duration > 1 && Math.Abs(newDur - meta.duration) > Math.Max(1.5, meta.duration * 0.03))
        {
            DeletePartial(part);
            throw new InvalidOperationException($"Zmniejszony klip ma inną długość ({newDur:0.0} s zamiast {meta.duration:0.0} s), więc zostawiam oryginał");
        }
        if (newBytes >= (long)(oldBytes * 0.92))
        {
            DeletePartial(part);
            return new OptimizeResult(inputPath, oldBytes, oldBytes, encoder.Label, true, false);
        }
        File.Move(part, outPath);
        // Keep the original date, otherwise an old clip would jump to the top of the library
        File.SetLastWriteTimeUtc(outPath, File.GetLastWriteTimeUtc(inputPath));
        bool deleted = deleteOriginal && Win32Helpers.MoveToRecycleBin(inputPath);
        return new OptimizeResult(Path.GetFullPath(outPath), oldBytes, newBytes, encoder.Label, false, deleted);
    }
}
