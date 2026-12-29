using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: exporting, trimming and merging. Everything slow goes to the job queue and answers at once with a job id.</summary>
public sealed partial class AppBridge
{
    private Task<bool> ExportRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method != "POST") return Task.FromResult(false);
        switch (path)
        {
            case "/api/plan": Plan(req, res); break;
            case "/api/compress": QueueExport(req, res); break;
            case "/api/clips/export-audio": QueueAudio(req, res); break;
            case "/api/clips/optimize": QueueOptimize(req, res); break;
            case "/api/clips/lossless-trim": QueueTrim(req, res); break;
            case "/api/clips/merge": QueueMerge(req, res); break;
            default: return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    private void Queued(BridgeResponse res, string kind, string title, string clipId, Func<Job, CancellationToken, object> work)
    {
        var job = Jobs.Enqueue(kind, title, clipId, work);
        res.Json(new { ok = true, job_id = job.id });
    }

    private Action<double, string> ProgressOf(Job job) => (pct, stage) => Jobs.Report(job, pct, stage);

    private void Plan(BridgeRequest req, BridgeResponse res)
    {
        using var doc = req.ReadJson();
        var r = doc.RootElement;
        var clip = Scanner.GetClip(Text(r, "clip_id", ""));
        if (clip == null) { res.NotFound(); return; }
        double dur = r.GetProperty("end").GetDouble() - r.GetProperty("start").GetDouble();
        var segs = ReadList<KeepSegmentItem>(r, "keep_segments");
        if (segs is { Count: > 0 }) dur = segs.Sum(x => Math.Max(0.2, x.end - x.start));
        res.Json(CompressorEngine.ComputePlan(dur, clip.width, clip.height, clip.fps, clip.has_audio, Number(r, "target_mb", 10),
            Text(r, "output_format", "mp4"), Text(r, "aspect_ratio", "original"), Flag(r, "mute_audio", false),
            OptionalInt(r, "max_height"), OptionalInt(r, "max_fps"), ConfigStore.Load().EncoderPreference, Text(r, "video_codec", "h264"), Number(r, "speed", 1)));
    }

    private static (double Start, double End) ReadRange(JsonElement r, ClipInfo clip)
    {
        double start = Math.Max(0, r.GetProperty("start").GetDouble());
        double end = r.GetProperty("end").GetDouble();
        return (start, clip.duration > 0 ? Math.Min(clip.duration, end) : end);
    }

    private void QueueExport(BridgeRequest req, BridgeResponse res)
    {
        using var doc = req.ReadJson();
        var r = doc.RootElement;
        var clip = Scanner.GetClip(Text(r, "clip_id", ""));
        if (clip == null) { res.NotFound(); return; }

        var cfg = ConfigStore.Load();
        var (start, end) = ReadRange(r, clip);
        double targetMb = Number(r, "target_mb", 10), cropX = Number(r, "crop_x", 0.5), speed = Number(r, "speed", 1), fade = Number(r, "audio_fade_sec", 0);
        string fmt = Text(r, "output_format", "mp4"), aspect = Text(r, "aspect_ratio", "original"), codec = Text(r, "video_codec", "h264");
        bool mute = Flag(r, "mute_audio", false), copy = Flag(r, "copy_to_clipboard", true), separate = Flag(r, "keep_separate_tracks", false);
        int? maxH = OptionalInt(r, "max_height"), maxFps = OptionalInt(r, "max_fps");
        var mix = ReadList<TrackMixItem>(r, "track_mix") ?? new();
        var muted = ReadList<MuteSegmentItem>(r, "mute_segments") ?? new();
        var keep = ReadList<KeepSegmentItem>(r, "keep_segments");
        var blur = ReadList<BlurRegionItem>(r, "blur_regions");
        var text = r.TryGetProperty("text_overlay", out var to) && to.ValueKind == JsonValueKind.Object
            ? JsonSerializer.Deserialize<TextOverlayItem>(to.GetRawText(), _json) : null;

        Queued(res, "export", clip.title, clip.id, (job, ct) =>
        {
            var result = CompressorEngine.Compress(
                clip.path, cfg.ExportDir, clip.game_name, start, end,
                clip.width, clip.height, clip.fps, clip.has_audio, clip.audio_tracks.Count,
                targetMb, fmt, aspect, cropX, mute, mix, muted, maxH, maxFps, cfg.EncoderPreference, ProgressOf(job),
                videoCodec: codec, speed: speed, audioFadeSec: fade, keepSeparateTracks: separate, keepSegments: keep,
                blurRegions: blur, textOverlay: text, ct: ct);

            bool copied = copy && Win32Helpers.CopyFileToClipboard(result.output_path);
            var entry = new ExportHistoryEntry
            {
                id = job.id,
                clip_id = clip.id,
                game_name = clip.game_name,
                source_title = clip.title,
                output_path = result.output_path,
                filename = result.filename,
                size_bytes = result.size_bytes,
                size_mb = result.size_mb,
                target_mb = targetMb,
                format = result.plan.output_format,
                duration = result.plan.duration,
                elapsed_sec = result.elapsed_sec,
                encoder = result.plan.encoder,
                resolution = $"{result.plan.out_width}×{result.plan.out_height}@{result.plan.out_fps}",
                video_kbps = result.plan.video_kbps,
                copied = copied,
                created_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0
            };
            var history = Db.AddExport(entry);
            return new { ok = true, copied_to_clipboard = copied, export = entry, result, history };
        });
    }

    private void QueueAudio(BridgeRequest req, BridgeResponse res)
    {
        using var doc = req.ReadJson();
        var r = doc.RootElement;
        var clip = Scanner.GetClip(Text(r, "clip_id", ""));
        if (clip == null) { res.NotFound(); return; }

        string exportDir = ConfigStore.Load().ExportDir;
        var (start, end) = ReadRange(r, clip);
        string fmt = Text(r, "format", "mp3");
        bool soundboard = Flag(r, "soundboard_preset", true), copy = Flag(r, "copy_to_clipboard", true);
        double speed = Number(r, "speed", 1), fade = Number(r, "audio_fade_sec", 0);
        var mix = ReadList<TrackMixItem>(r, "track_mix") ?? new();
        var muted = ReadList<MuteSegmentItem>(r, "mute_segments") ?? new();

        Queued(res, "audio", clip.title, clip.id, (job, ct) =>
        {
            var (outPath, fileName, size, dur, elapsed) = CompressorEngine.ExportAudioSoundboard(
                clip.path, exportDir, clip.game_name, start, end, clip.audio_tracks.Count, mix, muted, fmt, soundboard, speed, fade, ProgressOf(job), ct);
            return new
            {
                ok = true,
                output_path = outPath,
                filename = fileName,
                size_bytes = size,
                size_kb = Math.Round(size / 1024.0, 1),
                duration = dur,
                elapsed_sec = elapsed,
                soundboard_preset = soundboard,
                copied_to_clipboard = copy && Win32Helpers.CopyFileToClipboard(outPath)
            };
        });
    }

    private void QueueOptimize(BridgeRequest req, BridgeResponse res)
    {
        using var doc = req.ReadJson();
        bool deleteOriginal = Flag(doc.RootElement, "delete_original", true);
        var clips = ReadIds(doc.RootElement).Select(Scanner.GetClip).Where(c => c != null && File.Exists(c.path)).Cast<ClipInfo>().ToList();
        if (clips.Count == 0) { res.Fail(404, "Klip nie istnieje"); return; }
        var cfg = ConfigStore.Load();

        Queued(res, "optimize", clips.Count == 1 ? clips[0].title : $"Klipy: {clips.Count}", clips.Count == 1 ? clips[0].id : "", (job, ct) =>
        {
            long before = 0, after = 0;
            int optimized = 0, skipped = 0;
            string encoder = "";
            var errors = new List<string>();
            try
            {
                for (int i = 0; i < clips.Count; i++)
                {
                    var c = clips[i];
                    int n = i;
                    try
                    {
                        var o = CompressorEngine.OptimizeClip(c.path, cfg.EncoderPreference, deleteOriginal, cfg.Recorder.StripSilentTracks,
                            (pct, stage) => Jobs.Report(job, (n * 100 + pct) / clips.Count, clips.Count > 1 ? $"{n + 1}/{clips.Count} · {stage}" : stage), ct);
                        before += o.OldBytes;
                        after += o.NewBytes;
                        encoder = o.Encoder;
                        if (o.Skipped) { skipped++; continue; }
                        optimized++;
                        KeepMeta(c, o.OutputPath);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && clips.Count > 1)
                    {
                        // One broken file must not stop the rest
                        Log.Error("eksport", $"Nie udało się zmniejszyć {Path.GetFileName(c.path)}", ex);
                        errors.Add($"{c.title}: {ex.Message}");
                    }
                }
            }
            finally
            {
                if (optimized > 0) RefreshLibrary();
            }
            if (optimized + skipped == 0) throw new InvalidOperationException(errors.FirstOrDefault() ?? "Nie udało się zmniejszyć klipów");
            return new { ok = true, optimized, skipped, failed = errors.Count, errors, encoder, old_mb = Mb(before), new_mb = Mb(after), saved_mb = Mb(Math.Max(0, before - after)) };
        });
    }

    private void QueueTrim(BridgeRequest req, BridgeResponse res)
    {
        using var doc = req.ReadJson();
        var r = doc.RootElement;
        var clip = Scanner.GetClip(Text(r, "clip_id", ""));
        if (clip == null) { res.NotFound(); return; }
        var (start, end) = ReadRange(r, clip);
        bool deleteOriginal = Flag(r, "delete_original", false);
        var keep = ReadList<KeepSegmentItem>(r, "keep_segments");

        Queued(res, "trim", clip.title, clip.id, (job, ct) =>
        {
            var t = CompressorEngine.LosslessTrim(clip.path, start, end, deleteOriginal, keep, ProgressOf(job), ct);
            KeepMeta(clip, t.OutputPath, t.Segments);
            RefreshLibrary();
            return new { ok = true, output_path = t.OutputPath, filename = t.Filename, size_mb = Mb(t.SizeBytes), elapsed_sec = t.ElapsedSec, deleted_original = t.OriginalDeleted };
        });
    }

    private void QueueMerge(BridgeRequest req, BridgeResponse res)
    {
        using var doc = req.ReadJson();
        var clips = ReadIds(doc.RootElement).Select(Scanner.GetClip).Where(c => c != null && File.Exists(c.path)).Cast<ClipInfo>().ToList();
        if (clips.Count < 2) { res.Fail(400, "Wybierz co najmniej 2 klipy do sklejenia"); return; }
        var cfg = ConfigStore.Load();

        Queued(res, "merge", $"Klipy: {clips.Count}", "", (job, ct) =>
        {
            var m = CompressorEngine.MergeClips(clips.Select(c => c.path).ToList(), cfg.RecordingsDir, cfg.EncoderPreference, ProgressOf(job), ct);
            Scanner.SkipNotificationFor(m.OutputPath);
            RefreshLibrary();
            return new { ok = true, output_path = m.OutputPath, filename = m.Filename, size_mb = Mb(m.SizeBytes), elapsed_sec = m.ElapsedSec };
        });
    }

    /// <summary>The new file inherits what the user wrote about the old one.</summary>
    private void KeepMeta(ClipInfo from, string newPath, List<KeepSegmentItem>? segments = null)
    {
        Scanner.SkipNotificationFor(newPath);
        Db.CopyClipMeta(from.id, MediaEngine.ClipIdForPath(newPath), segments);
    }

    private void RefreshLibrary()
    {
        Scanner.Scan();
        NotifyLibrary();
    }
}
