using System.IO;
using System.Runtime.CompilerServices;
using ClipForge.Core;
using Xunit;

namespace ClipForge.Tests;

internal static class TestSetup
{
    public static readonly string Dir = Path.Combine(Path.GetTempPath(), "clipforge-tests", Guid.NewGuid().ToString("N")[..8]);

    /// <summary>Runs before anything touches AppPaths, so tests never see the data of an installed copy.</summary>
    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("CLIPFORGE_DATA_DIR", Path.Combine(Dir, "data"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } };
    }

    public static string NewDir()
    {
        string d = Path.Combine(Dir, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static string RepoRoot
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "web", "index.html")) | !Directory.Exists(Path.Combine(d!.FullName, "src"))) d = d.Parent;
            return d!.FullName;
        }
    }
}

/// <summary>A test that needs a real ffmpeg: in PATH or pointed to by CLIPFORGE_FFMPEG.</summary>
public sealed class FfmpegFactAttribute : FactAttribute
{
    private static readonly bool Present = Check();

    public FfmpegFactAttribute() { if (!Present) Skip = "ffmpeg not found"; }

    private static bool Check()
    {
        try { return FfmpegRunner.Run(new[] { "-version" }, TimeSpan.FromSeconds(10)).Ok; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
