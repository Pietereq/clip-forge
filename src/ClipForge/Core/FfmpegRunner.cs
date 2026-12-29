using System.Diagnostics;
using System.IO;
using System.Text;

namespace ClipForge.Core;

public sealed record FfmpegResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Ok => ExitCode == 0 && !TimedOut;
}

/// <summary>
/// Runs ffmpeg and always drains both output streams, so a chatty process cannot block on a full pipe.
/// Cancelling kills the process.
/// </summary>
public static class FfmpegRunner
{
    public static FfmpegResult Run(IEnumerable<string> args, TimeSpan? timeout = null, CancellationToken ct = default,
        Action<string>? onStdOutLine = null, MemoryStream? binaryOut = null)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Nie udało się uruchomić FFmpeg");
        Win32Helpers.AttachChildToKillOnExit(p);
        p.StandardInput.Close();

        // Own threads: a big library scan fills the thread pool, and pooled readers would start after ffmpeg has already finished
        StreamReader stdErr = p.StandardError, stdOut = p.StandardOutput;
        var err = Task.Factory.StartNew(() => ReadTail(stdErr), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var stdout = new StringBuilder();
        var outTask = Task.Factory.StartNew(() =>
        {
            if (binaryOut != null) { stdOut.BaseStream.CopyTo(binaryOut); return; }
            string? line;
            while ((line = stdOut.ReadLine()) != null)
            {
                if (onStdOutLine != null) onStdOutLine(line);
                else stdout.AppendLine(line);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        bool timedOut = false;
        using (ct.Register(() => Kill(p)))
        {
            if (timeout.HasValue)
            {
                if (!p.WaitForExit((int)timeout.Value.TotalMilliseconds)) { timedOut = true; Kill(p); }
            }
            p.WaitForExit();
        }
        Task.WaitAll(new[] { err, outTask }, 5000);
        ct.ThrowIfCancellationRequested();
        return new FfmpegResult(p.ExitCode, stdout.ToString(), err.IsCompletedSuccessfully ? err.Result : "", timedOut);
    }

    private static string ReadTail(StreamReader r)
    {
        const int max = 64 * 1024;
        var sb = new StringBuilder();
        var buf = new char[4096];
        int n;
        while ((n = r.Read(buf, 0, buf.Length)) > 0)
        {
            sb.Append(buf, 0, n);
            if (sb.Length > max * 2) sb.Remove(0, sb.Length - max);
        }
        return sb.ToString();
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* already gone */ }
    }
}
