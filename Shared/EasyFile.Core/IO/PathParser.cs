using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace EasyFile.Core.IO;

public enum PathKind { FileSystem, ThisPC, RecycleBin, Network, Invalid }

public sealed record ParsedPath(PathKind Kind, string Path, string? Error = null)
{
    public bool IsValid => Kind != PathKind.Invalid;
}

/// <summary>
/// Turns whatever someone types into the path bar into a real location:
/// %ENV% variables, shell:folders, ~, file:/// URLs, forward slashes, relative paths and "..".
/// </summary>
public static class PathParser
{
    public const string ThisPC = "shell:MyComputerFolder";
    public const string RecycleBin = "shell:RecycleBinFolder";
    public const string Network = "shell:NetworkPlacesFolder";

    private static readonly Dictionary<string, Func<string?>> Shell = new(StringComparer.OrdinalIgnoreCase)
    {
        ["desktop"] = () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        ["downloads"] = () => KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")),
        ["personal"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        ["documents"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        ["my pictures"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        ["pictures"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        ["my music"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        ["music"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        ["my video"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        ["videos"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        ["appdata"] = () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        ["local appdata"] = () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ["localappdata"] = () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ["profile"] = () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ["userprofile"] = () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ["programfiles"] = () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ["programfilesx86"] = () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ["windows"] = () => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        ["system"] = () => Environment.SystemDirectory,
        ["startup"] = () => Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        ["common startup"] = () => Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        ["start menu"] = () => Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        ["programs"] = () => Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        ["sendto"] = () => Environment.GetFolderPath(Environment.SpecialFolder.SendTo),
        ["recent"] = () => Environment.GetFolderPath(Environment.SpecialFolder.Recent),
        ["templates"] = () => Environment.GetFolderPath(Environment.SpecialFolder.Templates),
        ["fonts"] = () => Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
        ["public"] = () => Environment.GetEnvironmentVariable("PUBLIC"),
        ["temp"] = () => System.IO.Path.GetTempPath(),
        ["onedrive"] = () => Environment.GetEnvironmentVariable("OneDrive"),
    };

    public static IEnumerable<string> ShellNames => Shell.Keys;

    public static ParsedPath Parse(string? input, string? currentDirectory = null)
    {
        string s = (input ?? "").Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') s = s[1..^1].Trim();
        if (s.Length == 0) return new ParsedPath(PathKind.Invalid, "", "Type a path.");

        if (s.Equals(ThisPC, StringComparison.OrdinalIgnoreCase) || s.Equals("This PC", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", StringComparison.OrdinalIgnoreCase))
            return new ParsedPath(PathKind.ThisPC, ThisPC);
        if (s.Equals(RecycleBin, StringComparison.OrdinalIgnoreCase) || s.Equals("Recycle Bin", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("shell:::{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase))
            return new ParsedPath(PathKind.RecycleBin, RecycleBin);
        if (s.Equals(Network, StringComparison.OrdinalIgnoreCase) || s.Equals("Network", StringComparison.OrdinalIgnoreCase))
            return new ParsedPath(PathKind.Network, Network);

        // file:///C:/x%20y -> C:\x y
        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.IsFile)
            s = uri.LocalPath;

        // %ENV% variables. Unknown variables are left as-is and reported.
        if (s.Contains('%'))
        {
            s = Environment.ExpandEnvironmentVariables(s);
            var unknown = Regex.Match(s, "%([^%\\\\/]+)%");
            if (unknown.Success) return new ParsedPath(PathKind.Invalid, s, $"Unknown environment variable %{unknown.Groups[1].Value}%.");
        }

        if (s.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = s[6..];
            int sep = rest.IndexOfAny(new[] { '\\', '/' });
            string name = sep >= 0 ? rest[..sep] : rest;
            string tail = sep >= 0 ? rest[(sep + 1)..] : "";
            if (!Shell.TryGetValue(name, out var resolver) || resolver() is not { Length: > 0 } baseDir)
                return new ParsedPath(PathKind.Invalid, s, $"Unknown shell folder \"shell:{name}\".");
            s = tail.Length > 0 ? System.IO.Path.Combine(baseDir, tail) : baseDir;
        }

        if (s == "~" || s.StartsWith("~/") || s.StartsWith("~\\"))
            s = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), s.Length > 2 ? s[2..] : "");

        // Unix-ish paths from Git Bash / WSL: /c/Users -> C:\Users, /mnt/c/x -> C:\x
        var unix = Regex.Match(s, @"^/(?:mnt/)?([a-zA-Z])(?:/(.*))?$");
        if (unix.Success) s = unix.Groups[1].Value.ToUpperInvariant() + ":\\" + unix.Groups[2].Value;

        s = s.Replace('/', '\\');

        // "C:" alone means the root, not "current directory on C:".
        if (s.Length == 2 && s[1] == ':' && char.IsLetter(s[0])) s += "\\";

        try
        {
            if (!System.IO.Path.IsPathRooted(s) || (s.StartsWith('\\') && !s.StartsWith(@"\\")))
            {
                if (string.IsNullOrEmpty(currentDirectory) || !System.IO.Path.IsPathRooted(currentDirectory))
                    return new ParsedPath(PathKind.Invalid, s, "That is a relative path and there is no current folder.");
                s = s.StartsWith('\\') ? System.IO.Path.GetPathRoot(currentDirectory) + s.TrimStart('\\') : System.IO.Path.Combine(currentDirectory, s);
            }
            if (s.IndexOfAny(InvalidPathChars) >= 0) return new ParsedPath(PathKind.Invalid, s, "The path contains characters Windows does not allow.");
            s = Normalize(System.IO.Path.GetFullPath(s));
            return new ParsedPath(PathKind.FileSystem, s);
        }
        catch (Exception ex)
        {
            return new ParsedPath(PathKind.Invalid, s, ex.Message);
        }
    }

    private static readonly char[] InvalidPathChars = { '<', '>', '|', '"', '*', '?', '\0' };

    /// <summary>Removes a trailing separator except on roots, and the \\?\ prefix.</summary>
    public static string Normalize(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\")) path = path[4..];
        if (path.Length > 3 && (path.EndsWith('\\') || path.EndsWith('/')))
        {
            string root = System.IO.Path.GetPathRoot(path) ?? "";
            if (!path.Equals(root, StringComparison.OrdinalIgnoreCase)) path = path.TrimEnd('\\', '/');
        }
        if (path.Length == 2 && path[1] == ':') path += "\\";
        if (path.Length >= 2 && path[1] == ':') path = char.ToUpperInvariant(path[0]) + path[1..];
        return path;
    }

    /// <summary>Breadcrumb segments: (label, full path) from the root down.</summary>
    public static IReadOnlyList<(string Name, string Path)> Segments(string path)
    {
        var list = new List<(string, string)>();
        if (string.IsNullOrEmpty(path)) return list;
        if (path.Equals(ThisPC, StringComparison.OrdinalIgnoreCase)) { list.Add(("This PC", ThisPC)); return list; }
        if (path.Equals(RecycleBin, StringComparison.OrdinalIgnoreCase)) { list.Add(("Recycle Bin", RecycleBin)); return list; }
        if (path.Equals(Network, StringComparison.OrdinalIgnoreCase)) { list.Add(("Network", Network)); return list; }

        path = Normalize(path);
        string root = System.IO.Path.GetPathRoot(path) ?? "";
        if (root.Length == 0) { list.Add((path, path)); return list; }
        string rootLabel = root.StartsWith(@"\\") ? root.TrimEnd('\\') : root.TrimEnd('\\');
        list.Add((rootLabel, root.StartsWith(@"\\") ? root.TrimEnd('\\') : root));
        string current = root.StartsWith(@"\\") ? root.TrimEnd('\\') : root;
        foreach (var part in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.EndsWith('\\') ? current + part : current + "\\" + part;
            list.Add((part, current));
        }
        return list;
    }

    /// <summary>C:\Users\me -> /c/Users/me (Git Bash / MSYS style).</summary>
    public static string ToUnixPath(string path)
    {
        path = Normalize(path);
        if (path.Length >= 2 && path[1] == ':')
            return ("/" + char.ToLowerInvariant(path[0]) + path[2..].Replace('\\', '/')).TrimEnd('/');
        return path.Replace('\\', '/');
    }

    /// <summary>C:\Users\me -> /mnt/c/Users/me (WSL style).</summary>
    public static string ToWslPath(string path)
    {
        path = Normalize(path);
        if (path.Length >= 2 && path[1] == ':')
            return ("/mnt/" + char.ToLowerInvariant(path[0]) + path[2..].Replace('\\', '/')).TrimEnd('/');
        return path.Replace('\\', '/');
    }

    public static bool IsSameOrInside(string parent, string child)
    {
        parent = Normalize(parent).TrimEnd('\\') + "\\";
        child = Normalize(child).TrimEnd('\\') + "\\";
        return child.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    public static bool PathEquals(string a, string b) =>
        string.Equals(Normalize(a).TrimEnd('\\'), Normalize(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>"report.txt" -> "report (2).txt" until the name is free.</summary>
    public static string MakeUnique(string directory, string name, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        string candidate = System.IO.Path.Combine(directory, name);
        if (!exists(candidate)) return candidate;
        bool isDir = Directory.Exists(candidate);
        string stem = isDir ? name : System.IO.Path.GetFileNameWithoutExtension(name);
        string ext = isDir ? "" : System.IO.Path.GetExtension(name);
        var m = Regex.Match(stem, @"^(.*) \((\d+)\)$");
        int n = 2;
        if (m.Success) { stem = m.Groups[1].Value; n = int.Parse(m.Groups[2].Value) + 1; }
        for (; n < 100000; n++)
        {
            candidate = System.IO.Path.Combine(directory, $"{stem} ({n}){ext}");
            if (!exists(candidate)) return candidate;
        }
        return System.IO.Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){ext}");
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static bool IsValidFileName(string? name, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(name)) { error = "The name cannot be empty."; return false; }
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) { error = "A name cannot contain \\ / : * ? \" < > |"; return false; }
        if (name.EndsWith('.') || name.EndsWith(' ')) { error = "A name cannot end with a dot or a space."; return false; }
        string stem = name.Split('.')[0];
        if (Reserved.Contains(stem)) { error = $"\"{stem}\" is a reserved name in Windows."; return false; }
        if (name.Length > 255) { error = "The name is longer than 255 characters."; return false; }
        return true;
    }

    /// <summary>Adds the \\?\ prefix so Win32 APIs accept paths over 260 characters.</summary>
    public static string ToLongPath(string path)
    {
        if (path.StartsWith(@"\\?\")) return path;
        if (path.StartsWith(@"\\")) return @"\\?\UNC\" + path[2..];
        return @"\\?\" + path;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string? KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) == 0)
            {
                string s = Marshal.PtrToStringUni(p) ?? "";
                Marshal.FreeCoTaskMem(p);
                return s;
            }
        }
        catch { }
        return null;
    }

    public static string Downloads => KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B"))
        ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
}
