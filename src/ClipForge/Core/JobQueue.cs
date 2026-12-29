using System.Text.Json.Serialization;

namespace ClipForge.Core;

public sealed class Job
{
    public string id { get; } = Guid.NewGuid().ToString("N")[..10];
    public string kind { get; init; } = "";       // export | audio | optimize | trim | merge
    public string title { get; init; } = "";
    public string clip_id { get; init; } = "";
    public string state { get; internal set; } = "queued"; // queued | running | done | failed | cancelled
    public double percent { get; internal set; }
    public string stage { get; internal set; } = "";
    public string error { get; internal set; } = "";
    public object? result { get; internal set; }
    public double created_at { get; } = Now();
    public double finished_at { get; internal set; }

    [JsonIgnore] internal CancellationTokenSource Cts { get; } = new();
    [JsonIgnore] internal Func<Job, CancellationToken, object> Work { get; init; } = (_, _) => new object();
    [JsonIgnore] public bool IsFinished => state is "done" or "failed" or "cancelled";

    internal static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
}

/// <summary>Runs exports one after another, so two at once do not fight over the graphics card. Each can be cancelled.</summary>
public sealed class JobQueue : IDisposable
{
    private const int KeepFinished = 20;
    private readonly object _lock = new();
    private readonly List<Job> _jobs = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Action<Job> _onChanged;
    private readonly Action<Job> _onProgress;
    private readonly Task _worker;

    public JobQueue(Action<Job> onChanged, Action<Job> onProgress)
    {
        _onChanged = onChanged;
        _onProgress = onProgress;
        _worker = Task.Factory.StartNew(Loop, TaskCreationOptions.LongRunning);
    }

    public Job Enqueue(string kind, string title, string clipId, Func<Job, CancellationToken, object> work)
    {
        var job = new Job { kind = kind, title = title, clip_id = clipId, Work = work, stage = "Czeka w kolejce" };
        lock (_lock)
        {
            if (_stop.IsCancellationRequested) throw new InvalidOperationException("Aplikacja się zamyka");
            _jobs.Add(job);
            foreach (var old in _jobs.Where(j => j.IsFinished).SkipLast(KeepFinished).ToList()) _jobs.Remove(old);
        }
        Notify(_onChanged, job);
        _signal.Release();
        return job;
    }

    public void Report(Job job, double percent, string stage)
    {
        if (job.IsFinished) return;
        job.percent = Math.Round(Math.Clamp(percent, 0, 100), 1);
        job.stage = stage;
        Notify(_onProgress, job);
    }

    public bool Cancel(string id)
    {
        Job? job;
        bool wasQueued;
        lock (_lock)
        {
            job = _jobs.FirstOrDefault(j => j.id == id);
            if (job == null || job.IsFinished) return false;
            wasQueued = job.state == "queued";
            if (wasQueued) Finish(job, "cancelled", "Anulowano");
            else job.stage = "Przerywanie…";
        }
        job.Cts.Cancel();
        Notify(_onChanged, job);
        return true;
    }

    public void ClearFinished()
    {
        lock (_lock) _jobs.RemoveAll(j => j.IsFinished);
    }

    public List<Job> Snapshot() { lock (_lock) return _jobs.ToList(); }
    public bool HasActive { get { lock (_lock) return _jobs.Any(j => !j.IsFinished); } }

    private void Loop()
    {
        while (true)
        {
            try { _signal.Wait(_stop.Token); }
            catch (OperationCanceledException) { return; }

            Job? job;
            lock (_lock)
            {
                job = _jobs.FirstOrDefault(j => j.state == "queued");
                if (job == null) continue;
                job.state = "running";
                job.stage = "Przygotowanie";
            }
            Notify(_onChanged, job);

            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cts.Token, _stop.Token);
                object result = job.Work(job, linked.Token);
                lock (_lock)
                {
                    job.result = result;
                    job.percent = 100;
                    Finish(job, "done", "Gotowe");
                }
            }
            catch (OperationCanceledException)
            {
                lock (_lock) Finish(job, "cancelled", "Anulowano");
            }
            catch (Exception ex)
            {
                Log.Error("eksport", $"Zadanie „{job.title}” nie powiodło się", ex);
                lock (_lock)
                {
                    job.error = ex.Message;
                    Finish(job, "failed", "Błąd");
                }
            }
            Notify(_onChanged, job);
        }
    }

    private static void Finish(Job job, string state, string stage)
    {
        job.state = state;
        job.stage = stage;
        job.finished_at = Job.Now();
    }

    private static void Notify(Action<Job> handler, Job job)
    {
        try { handler(job); }
        catch (Exception ex) { Log.Warn("eksport", "Nie udało się zgłosić postępu", ex); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _worker.Wait(5000); }
        catch (AggregateException ex) { Log.Warn("eksport", "Kolejka zamknęła się z błędem", ex); }
    }
}
