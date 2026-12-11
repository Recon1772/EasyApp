using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyFile.Core.IO;

public enum FileCategory { Folder, Image, Video, Audio, Document, Code, Archive, Executable, Other, Drive }

public static class FileTypes
{
    private static readonly Dictionary<string, FileCategory> Map = new(StringComparer.OrdinalIgnoreCase);

    static FileTypes()
    {
        void Add(FileCategory c, string exts) { foreach (var e in exts.Split(' ')) Map["." + e] = c; }
        Add(FileCategory.Image, "jpg jpeg png gif bmp webp tif tiff ico svg heic heif avif raw cr2 nef arw dng psd jfif");
        Add(FileCategory.Video, "mp4 mkv avi mov wmv webm m4v flv mpg mpeg 3gp ts m2ts");
        Add(FileCategory.Audio, "mp3 wav flac aac ogg m4a wma opus aiff mid midi");
        Add(FileCategory.Document, "pdf doc docx xls xlsx ppt pptx odt ods odp rtf txt md markdown csv epub log tex");
        Add(FileCategory.Code, "cs csproj sln py js mjs cjs ts tsx jsx html htm css scss less json xml xaml yaml yml ps1 psm1 psd1 bat cmd ini cfg conf toml sql c h cpp hpp cc java kt go rs rb php sh lua swift vb fs r dart vue svelte gradle props targets editorconfig gitignore");
        Add(FileCategory.Archive, "zip 7z rar tar gz tgz bz2 tbz2 xz txz zst cab iso jar apk");
        Add(FileCategory.Executable, "exe msi msix appx com scr dll sys cpl");
    }

    public static FileCategory Classify(string nameOrPath, bool isDirectory)
    {
        if (isDirectory) return FileCategory.Folder;
        string ext = Path.GetExtension(nameOrPath);
        return Map.TryGetValue(ext, out var c) ? c : FileCategory.Other;
    }

    /// <summary>
    /// Extensions whose default "open" action runs code. Opening one always asks first and
    /// shows the full path; nothing in this list is ever launched automatically.
    /// </summary>
    private static readonly HashSet<string> RunsCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msi", ".msp", ".msix", ".appx", ".appxbundle", ".scr", ".pif", ".cpl", ".hta", ".reg", ".jar",
        ".py", ".pyw", ".application", ".gadget", ".msc", ".lnk", ".url", ".appref-ms", ".sh", ".inf",
        ".chm", ".iso", ".img", ".vhd", ".vhdx", ".docm", ".xlsm", ".pptm", ".xll", ".wsc", ".sct",
        ".search-ms", ".library-ms", ".settingcontent-ms", ".diagcab",
    };

    public static bool IsExecutableOrScript(string path) => RunsCode.Contains(Path.GetExtension(path));

    private static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".ini", ".cfg", ".conf", ".toml", ".json", ".xml", ".xaml", ".yaml", ".yml",
        ".cs", ".csproj", ".sln", ".props", ".targets", ".py", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".html", ".htm", ".css", ".scss", ".less",
        ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sql", ".c", ".h", ".cpp", ".hpp", ".cc", ".java", ".kt", ".go", ".rs", ".rb", ".php",
        ".sh", ".lua", ".swift", ".vb", ".fs", ".r", ".dart", ".vue", ".svelte", ".gradle", ".editorconfig", ".gitignore", ".gitattributes",
        ".env", ".reg", ".inf", ".srt", ".vtt", ".tex", ".svg", ".manifest", ".config", ".nfo", ".diff", ".patch",
    };

    public static bool IsKnownText(string path) =>
        TextExt.Contains(Path.GetExtension(path)) || Path.GetFileName(path).ToLowerInvariant() is "readme" or "license" or "makefile" or "dockerfile";

    public static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".ico" or ".jfif" or ".heic" or ".avif";
    public static bool IsMedia(string path) => Classify(path, false) is FileCategory.Audio or FileCategory.Video;
}

/// <summary>Wildcard patterns such as "*.jpg;*.png" or "report-??.docx".</summary>
public static class Wildcard
{
    public static Regex ToRegex(string patterns, bool matchCase = false)
    {
        var parts = patterns.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) parts = new[] { "*" };
        var sb = new StringBuilder("^(?:");
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) sb.Append('|');
            string p = parts[i];
            // A bare word with no wildcard means "contains", which is what people expect from a filter box.
            if (p.IndexOfAny(new[] { '*', '?' }) < 0) p = "*" + p + "*";
            foreach (char ch in p)
                sb.Append(ch switch { '*' => ".*", '?' => ".", _ => Regex.Escape(ch.ToString()) });
        }
        sb.Append(")$");
        return new Regex(sb.ToString(), (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant);
    }

    public static bool IsMatch(string name, string patterns, bool matchCase = false) => ToRegex(patterns, matchCase).IsMatch(name);
}

/// <summary>Explorer-style "natural" ordering (file2 before file10).</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null) return -1;
        if (y == null) return 1;
        return StrCmpLogicalW(x, y);
    }
}

public static class Format
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string Size(long bytes)
    {
        if (bytes < 0) return "";
        if (bytes < 1024) return $"{bytes} B";
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        return v >= 100 ? $"{v:0} {Units[u]}" : v >= 10 ? $"{v:0.#} {Units[u]}" : $"{v:0.##} {Units[u]}";
    }

    public static string Speed(double bytesPerSecond) => bytesPerSecond <= 0 ? "" : Size((long)bytesPerSecond) + "/s";

    public static string Duration(TimeSpan t)
    {
        if (t.TotalSeconds < 1) return "<1s";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds:00}s";
        return $"{t.Seconds}s";
    }

    public static string Date(DateTime t) => t == DateTime.MinValue ? "" : t.ToString("yyyy-MM-dd HH:mm");
}
