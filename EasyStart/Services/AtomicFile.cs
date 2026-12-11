using System.Text;

namespace EasyStart.Services;

/// <summary>
/// Saves a whole text file so a crash or power loss mid-save never leaves it empty or cut short: the text goes to
/// "&lt;file&gt;.tmp" (flushed to disk), which then replaces the file in one step. The old file stays until then.
/// </summary>
public static class AtomicFile
{
    /// <param name="backupPath">Where the previous version is kept (one copy, replaced on every save); null keeps none.</param>
    public static void WriteAllText(string path, string text, string? backupPath = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = new UTF8Encoding(false).GetBytes(text); // same encoding as File.WriteAllText
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Replace(tmp, path, backupPath, ignoreMetadataErrors: true);
        else File.Move(tmp, path);
    }
}
