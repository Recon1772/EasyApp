namespace EasyApp.Common;

/// <summary>
/// Tiny append-only text log. Each line: "yyyy-MM-dd HH:mm:ss.fff [LEVEL] message".
/// Rolling: once the file passes 1 MB it becomes "&lt;name&gt;.1.log" (older ones move up to .4); the oldest is dropped,
/// so a log never takes more than about 5 MB. Never throws.
/// </summary>
public sealed class FileLog
{
    public const long MaxBytes = 1_000_000;
    public const int KeptOldFiles = 4;

    private readonly object _gate = new();

    public FileLog(string path) => Path = path;

    public string Path { get; }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string context, Exception? ex = null) => Write("ERROR", Describe(context, ex));
    public void Fatal(string context, Exception? ex = null) => Write("FATAL", Describe(context, ex));

    private static string Describe(string context, Exception? ex) =>
        ex == null ? context : $"{context}: {ex.GetType().Name}: {ex.Message}{Inner(ex)}{Environment.NewLine}{ex.StackTrace}";

    // The inner exceptions' types and messages: often where the real cause is.
    private static string Inner(Exception ex)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = ex.InnerException; i != null; i = i.InnerException) sb.Append($" ---> {i.GetType().Name}: {i.Message}");
        return sb.ToString();
    }

    /// <summary>"&lt;folder&gt;\&lt;name&gt;.&lt;n&gt;&lt;ext&gt;": the n-th older file (1 = newest old one).</summary>
    public string OldPath(int n) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!,
            $"{System.IO.Path.GetFileNameWithoutExtension(Path)}.{n}{System.IO.Path.GetExtension(Path)}");

    private void Roll()
    {
        File.Delete(OldPath(KeptOldFiles));
        for (int n = KeptOldFiles - 1; n >= 1; n--)
            if (File.Exists(OldPath(n))) File.Move(OldPath(n), OldPath(n + 1));
        File.Move(Path, OldPath(1));
    }

    private void Write(string level, string message)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var fi = new FileInfo(Path);
                if (fi.Exists && fi.Length > MaxBytes) Roll();
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }

    /// <summary>The last <paramref name="count"/> WARN/ERROR/FATAL lines (first line of each entry), oldest first.</summary>
    public IReadOnlyList<string> RecentProblems(int count)
    {
        try
        {
            lock (_gate)
            {
                if (!File.Exists(Path)) return Array.Empty<string>();
                return File.ReadLines(Path)
                    .Where(l => l.Contains(" [WARN] ") || l.Contains(" [ERROR] ") || l.Contains(" [FATAL] "))
                    .TakeLast(count).ToList();
            }
        }
        catch (IOException) { return Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}

/// <summary>
/// Where every log lives: one folder, %LOCALAPPDATA%\EasyApp\logs (Data\Local\EasyApp\logs in portable mode),
/// one file per part (EasyStart.log, EasyFile.log, IconStudio.log) so separate processes never share a file.
/// </summary>
public static class AppLog
{
    public static string Folder => System.IO.Path.Combine(AppPaths.Local("EasyApp"), "logs");

    public static FileLog For(string name) => new(System.IO.Path.Combine(Folder, name + ".log"));
}
