using System.Runtime.InteropServices;

namespace EasyApp.Common;

/// <summary>
/// Text-only checks for paths that arrive in an imported settings file (both apps). A network path is never
/// touched: opening one makes Windows send the user's sign-in hash to that server.
/// </summary>
public static class ImportCheck
{
    /// <summary>True for \\server\share, //server/share, \\?\UNC\… and file://server/… Looks at the text only.</summary>
    public static bool IsNetworkPath(string? path)
    {
        string s = (path ?? "").Trim();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) || s.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.StartsWith(@"\\?\") || s.StartsWith(@"\\.\")) return false;
        if (s.StartsWith(@"\\") || s.StartsWith("//") || s.StartsWith(@"/\") || s.StartsWith(@"\/")) return true;
        return s.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.IsUnc;
    }

    /// <summary>
    /// A local file or folder that exists and isn't in Downloads or a temp folder, so an imported pin can't point at
    /// something a stranger got onto this PC. Never true for a network path (checked before the disk is touched).
    /// </summary>
    public static bool IsSafeLocalTarget(string? path)
    {
        string s = Environment.ExpandEnvironmentVariables((path ?? "").Trim());
        if (s.Length == 0 || IsNetworkPath(s) || s.StartsWith(@"\\") || !Path.IsPathFullyQualified(s)) return false;
        try
        {
            string full = Path.GetFullPath(s);
            if (RiskyFolders().Any(f => IsInside(full, f))) return false;
            return File.Exists(full) || Directory.Exists(full);
        }
        catch { return false; }
    }

    private static IEnumerable<string> RiskyFolders()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")) ?? Path.Combine(profile, "Downloads");
        yield return Path.Combine(profile, "Downloads");
        yield return Path.GetTempPath();
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
    }

    private static bool IsInside(string path, string folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    private static string? KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
            string s = Marshal.PtrToStringUni(p) ?? "";
            Marshal.FreeCoTaskMem(p);
            return s.Length > 0 ? s : null;
        }
        catch { return null; }
    }
}
