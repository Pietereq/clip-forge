using System.IO;
using System.Text;

namespace ClipForge.Core;

/// <summary>Writes a whole file or nothing: a crash in the middle leaves the previous version untouched.</summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string text, bool keepBackup = false)
    {
        string full = Path.GetFullPath(path);
        string tmp = $"{full}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(Encoding.UTF8.GetBytes(text));
                fs.Flush(flushToDisk: true);
            }
            if (keepBackup && File.Exists(full)) File.Replace(tmp, full, full + ".bak", ignoreMetadataErrors: true);
            else File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
