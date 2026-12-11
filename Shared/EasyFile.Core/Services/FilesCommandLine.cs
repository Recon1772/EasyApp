using EasyFile.Core.IO;

namespace EasyFile.Services;

/// <summary>
/// EasyFile's command line: plain paths (as before), <c>open &lt;path&gt;…</c>, or one
/// <c>easyfile://open?path=C%3A%5CUsers</c> link. A link only opens a local drive path (C:\…): no network
/// shares, which Windows would contact (and send the user's sign-in to) just by opening them. Opening only shows
/// a folder, or selects a file in its folder; nothing is started or deleted.
/// </summary>
public static class FilesCommandLine
{
    public const string Scheme = "easyfile";

    /// <summary>Starts another window as its own process: no single-instance hand-over, tray, hotkeys or saved session.</summary>
    public const string NewWindowSwitch = "--new-window";

    /// <summary>The paths to open; <paramref name="problem"/> is set when a link was refused.</summary>
    public static List<string> Paths(IReadOnlyList<string> args, out string? problem)
    {
        problem = null;
        var rest = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (rest.Count > 0 && rest[0].Equals("open", StringComparison.OrdinalIgnoreCase)) rest.RemoveAt(0);
        if (rest.Count == 1 && rest[0].StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase))
        {
            string? path = ParseLink(rest[0], out problem);
            return path == null ? new() : new() { path };
        }
        return rest;
    }

    /// <summary>
    /// Locations EasyFile can't show and hands back to File Explorer: shell namespace items (Control Panel,
    /// "::{GUID}", unknown shell: folders), libraries and saved searches. This PC, Recycle Bin and Network stay here.
    /// Real folders never go back, so Explorer can't bounce them to EasyFile again.
    /// </summary>
    public static bool BelongsToExplorer(string arg)
    {
        string s = arg.Trim().Trim('"').Trim();
        if (s.Length == 0) return false;
        var parsed = PathParser.Parse(s);
        if (parsed.Kind is PathKind.ThisPC or PathKind.RecycleBin or PathKind.Network) return false;
        if (s.StartsWith("::", StringComparison.Ordinal) || s.Contains("::{", StringComparison.Ordinal)) return true;
        if (s.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !parsed.IsValid) return true;
        if (s.StartsWith("search-ms:", StringComparison.OrdinalIgnoreCase)) return true;
        return s.EndsWith(".library-ms", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".search-ms", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ParseLink(string link, out string? problem)
    {
        problem = "The link is not a easyfile://open?path=… link.";
        if (link.Length > 3000 || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("open", StringComparison.OrdinalIgnoreCase))
            return null;
        string? path = null;
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                try { path = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' ')); }
                catch { return null; }
            }
        }
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim().Replace('/', '\\');
        bool local = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'
                     && !path.Any(char.IsControl) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        if (!local)
        {
            problem = "Links can only open folders on this PC's drives (like C:\\Users), not network shares.";
            return null;
        }
        problem = null;
        return Path.GetFullPath(path);
    }
}
