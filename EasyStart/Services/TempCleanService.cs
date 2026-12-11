namespace EasyStart.Services;

/// <summary>
/// Deletes the *contents* of %TEMP% only. Safety rules:
///  - the folder must be the user's %TEMP% and pass sanity checks (never a drive root,
///    the Windows folder or the profile root);
///  - junctions/symlinks are never followed (a link inside Temp could point anywhere);
///  - locked or protected files are skipped, never forced;
///  - the Temp folder itself is kept.
/// </summary>
public static class TempCleanService
{
    public sealed record Result(long Bytes, int Files, int Skipped);

    public static string? TempDir()
    {
        string? t = Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath();
        if (string.IsNullOrWhiteSpace(t)) return null;
        t = Path.GetFullPath(t).TrimEnd('\\');
        string root = Path.GetPathRoot(t)?.TrimEnd('\\') ?? "";
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (t.Length < 6 || t.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            t.Equals(windows, StringComparison.OrdinalIgnoreCase) || t.Equals(profile, StringComparison.OrdinalIgnoreCase) ||
            !t.Contains("Temp", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(t))
        {
            Log.Warn($"Refusing to treat '{t}' as the temp folder");
            return null;
        }
        return t;
    }

    private static EnumerationOptions Options => new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // do not follow links; hidden files are included
        ReturnSpecialDirectories = false,
    };

    public static Result Measure(string dir)
    {
        long bytes = 0; int files = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Options))
            {
                try { bytes += f.Length; files++; } catch { }
            }
        }
        catch (Exception ex) { Log.Warn($"Measuring temp failed: {ex.Message}"); }
        return new Result(bytes, files, 0);
    }

    public static Result Clean(string dir)
    {
        long freed = 0; int deleted = 0, skipped = 0;
        var di = new DirectoryInfo(dir);
        foreach (var f in di.EnumerateFiles("*", Options).ToList())
        {
            try
            {
                long len = f.Length;
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                freed += len; deleted++;
            }
            catch { skipped++; } // in use or protected: leave it alone
        }

        // Remove now-empty folders, deepest first. Directory.Delete(non-recursive) fails on non-empty ones.
        foreach (var d in di.EnumerateDirectories("*", Options).OrderByDescending(x => x.FullName.Length).ToList())
        {
            try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(false); } catch { }
        }

        Log.Info($"Temp cleanup: freed {freed} bytes, {deleted} files deleted, {skipped} skipped");
        return new Result(freed, deleted, skipped);
    }

    public static string Format(long bytes)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}";
    }
}
