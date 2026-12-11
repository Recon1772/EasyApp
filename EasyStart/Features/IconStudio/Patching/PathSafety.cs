using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// Checks for the elevated helper (POLISH_Security #3): backups.json and the data folder are user-writable,
/// so another program running as the user could point an admin write or delete somewhere else.
/// </summary>
public static class PathSafety
{
    /// <summary>Link checks run in the elevated helper; a normal process could do the same changes itself anyway.</summary>
    public static bool Strict { get; set; } = Environment.IsPrivilegedProcess;

    /// <summary>
    /// True if the path or any existing parent folder is a symbolic link or junction. Uses LinkTarget, so
    /// OneDrive's cloud placeholders (also reparse points) do not count.
    /// </summary>
    public static bool GoesThroughLink(string path)
    {
        string full = Path.GetFullPath(path);
        FileSystemInfo? item = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        while (item != null)
        {
            if (item.Exists && item.LinkTarget != null) return true;
            item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent;
        }
        return false;
    }

    /// <summary>The folder (with its parents) or anything directly inside it is a link.</summary>
    public static bool FolderHasLink(string dir)
    {
        if (GoesThroughLink(dir)) return true;
        if (!Directory.Exists(dir)) return false;
        return new DirectoryInfo(dir).EnumerateFileSystemInfos().Any(i => i.LinkTarget != null);
    }

    /// <summary>
    /// The data folder the helper may use: this account's, or another account's on this PC
    /// (an administrator who approves the prompt with their own account has a different profile).
    /// </summary>
    public static bool IsIconStudioDataDir(string dir)
    {
        string full = Path.GetFullPath(dir).TrimEnd('\\');
        if (string.Equals(full, BackupStore.DefaultDataDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
        string? usersRoot = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (usersRoot == null) return false;
        string prefix = usersRoot.TrimEnd('\\') + "\\";
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        string rest = full[prefix.Length..];
        int slash = rest.IndexOf('\\');
        return slash > 0 && string.Equals(rest[slash..], @"\AppData\Local\EasyStart\IconStudio", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex ResultName = new(@"^EasyStart-IconStudio-[0-9a-f]{32}\.txt$", RegexOptions.CultureInvariant);

    /// <summary>The result file the normal process asked for: our own name pattern, in a real folder.</summary>
    public static bool IsResultPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return false;
        string? dir = Path.GetDirectoryName(path);
        return ResultName.IsMatch(Path.GetFileName(path)) && dir != null && Directory.Exists(dir) && !GoesThroughLink(dir);
    }

    /// <summary>desktop.ini bytes from a backup: only text made of [sections], key=value lines and comments.</summary>
    public static bool LooksLikeIni(byte[] bytes)
    {
        string text;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        else text = Encoding.Latin1.GetString(bytes);
        if (text.Contains('\0')) return false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']') continue;
            if (line.IndexOf('=') > 0) continue;
            return false;
        }
        return true;
    }

    /// <summary>A shortcut copy Icon Studio made: a .lnk inside a Start menu Programs folder.</summary>
    public static bool IsStartMenuShortcut(string path)
        => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
           Path.GetFullPath(path).Contains(@"\Microsoft\Windows\Start Menu\Programs\", StringComparison.OrdinalIgnoreCase);
}
