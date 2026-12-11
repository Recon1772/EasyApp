using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace EasyFile.Core.IO;

/// <summary>A file type Windows lists under New (HKCR\.ext[\ProgId]\ShellNew).</summary>
public sealed record ShellNewType(string Extension, string Name, ShellNewKind Kind, string? Template = null, byte[]? Data = null);

public enum ShellNewKind { Empty, Data, Template }

/// <summary>
/// Explorer things EasyFile reads (never writes): the New file types, libraries and the folders pinned to
/// Quick Access. All slow reads run off the UI thread.
/// </summary>
public static class ShellPlaces
{
    // ---- New file types --------------------------------------------------------------------------------------------

    private static volatile IReadOnlyList<ShellNewType>? _newTypes;

    /// <summary>The New types once loaded (empty until <see cref="LoadNewTypesInBackground"/> has finished).</summary>
    public static IReadOnlyList<ShellNewType> NewTypes => _newTypes ?? Array.Empty<ShellNewType>();

    public static void LoadNewTypesInBackground()
    {
        if (_newTypes != null) return;
        Task.Run(() =>
        {
            try { _newTypes = ReadNewTypes(Registry.ClassesRoot); }
            catch (Exception ex) { CoreLog.Error("Reading the New file types", ex); _newTypes = Array.Empty<ShellNewType>(); }
        });
    }

    // Shortcuts and libraries need Explorer's own wizards; a bare file of these types would be broken.
    private static readonly HashSet<string> SkippedNewTypes = new(StringComparer.OrdinalIgnoreCase) { ".lnk", ".url", ".library-ms" };

    /// <summary>
    /// Every extension with a ShellNew key that EasyFile can create itself: NullFile, Data or FileName (a template).
    /// "Command" entries (they run a program, e.g. New shortcut) and folder-like types are left out.
    /// </summary>
    internal static List<ShellNewType> ReadNewTypes(RegistryKey classes)
    {
        var list = new List<ShellNewType>();
        foreach (var ext in classes.GetSubKeyNames())
        {
            if (ext.Length < 2 || ext[0] != '.' || SkippedNewTypes.Contains(ext)) continue;
            try
            {
                using var key = classes.OpenSubKey(ext);
                if (key == null) continue;
                string? progId = key.GetValue(null) as string;
                using var sn = (string.IsNullOrEmpty(progId) ? null : key.OpenSubKey(progId + @"\ShellNew")) ?? key.OpenSubKey("ShellNew");
                if (sn == null) continue;
                var names = sn.GetValueNames();
                bool Has(string n) => names.Contains(n, StringComparer.OrdinalIgnoreCase);
                if (Has("Command") || Has("Directory")) continue;
                string name = FriendlyName(ext, progId, classes);
                if (Has("NullFile")) list.Add(new ShellNewType(ext, name, ShellNewKind.Empty));
                else if (Has("Data"))
                {
                    var data = sn.GetValue("Data") switch { byte[] b => b, string s => Encoding.Default.GetBytes(s), _ => null };
                    if (data != null) list.Add(new ShellNewType(ext, name, ShellNewKind.Data, Data: data));
                }
                else if (Has("FileName") && sn.GetValue("FileName") is string file && FindTemplate(file) is { } template)
                    list.Add(new ShellNewType(ext, name, ShellNewKind.Template, template));
            }
            catch { /* one broken key never hides the rest */ }
        }
        return list.GroupBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.First())
                   .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Creates the file (never overwrites).</summary>
    public static void Create(ShellNewType t, string path)
    {
        switch (t.Kind)
        {
            case ShellNewKind.Template: File.Copy(t.Template!, path, overwrite: false); break;
            default:
                using (var fs = new FileStream(path, FileMode.CreateNew))
                    if (t.Data is { Length: > 0 } d) fs.Write(d);
                break;
        }
    }

    /// <summary>The suggested file name ("New Microsoft Word Document.docx"), without characters Windows forbids.</summary>
    public static string SuggestedName(ShellNewType t)
    {
        var bad = Path.GetInvalidFileNameChars();
        string name = new(("New " + t.Name).Select(c => bad.Contains(c) ? ' ' : c).ToArray());
        return name.Trim() + t.Extension;
    }

    private static string? FindTemplate(string file)
    {
        file = Environment.ExpandEnvironmentVariables(file);
        if (Path.IsPathRooted(file)) return File.Exists(file) ? file : null;
        foreach (var dir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Templates),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew"),
                 })
        {
            string p = Path.Combine(dir, file);
            if (dir.Length > 0 && File.Exists(p)) return p;
        }
        return null;
    }

    private static string FriendlyName(string ext, string? progId, RegistryKey classes)
    {
        uint size = 512;
        var sb = new StringBuilder((int)size);
        // Windows' own name (only for the real HKCR; tests pass their own key).
        if (ReferenceEquals(classes, Registry.ClassesRoot) && AssocQueryString(0, 3 /* ASSOCSTR_FRIENDLYDOCNAME */, ext, null, sb, ref size) == 0 && sb.Length > 0)
            return sb.ToString();
        if (!string.IsNullOrEmpty(progId))
        {
            using var p = classes.OpenSubKey(progId);
            if (p?.GetValue(null) is string s && s.Length > 0 && !s.StartsWith('@')) return s;
        }
        return ext.TrimStart('.').ToUpperInvariant() + " file";
    }

    // ---- Libraries -------------------------------------------------------------------------------------------------

    public sealed record Library(string Name, string Folder, IReadOnlyList<string> Folders);

    /// <summary>The user's libraries (Documents, Music…) with the folders in them; a library opens its save folder.</summary>
    public static List<Library> Libraries()
    {
        var list = new List<Library>();
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Libraries");
        if (!Directory.Exists(dir)) return list;
        foreach (var file in Directory.EnumerateFiles(dir, "*.library-ms"))
        {
            try
            {
                var (name, urls, defaultIndex) = ParseLibrary(File.ReadAllText(file));
                var folders = urls.Select(ResolveLocation).ToList();
                var existing = folders.Where(f => f != null && Directory.Exists(f)).Cast<string>().ToList();
                if (existing.Count == 0) continue;
                string open = defaultIndex >= 0 && folders[defaultIndex] is { } d && Directory.Exists(d) ? d : existing[0];
                string? display = name != null && name.StartsWith('@') ? IndirectString(name) : name;
                list.Add(new Library(string.IsNullOrWhiteSpace(display) ? Path.GetFileNameWithoutExtension(file) : display, open, existing));
            }
            catch (Exception ex) { CoreLog.Error("Reading library " + file, ex); }
        }
        return list.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>A .library-ms file: its name, the location urls, and which one is the default save location (-1: none).</summary>
    internal static (string? Name, List<string> Urls, int DefaultIndex) ParseLibrary(string xml)
    {
        var doc = XDocument.Parse(xml);
        string? name = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value.Trim();
        var urls = new List<string>();
        int def = -1;
        foreach (var conn in doc.Descendants().Where(e => e.Name.LocalName == "searchConnectorDescription"))
        {
            string? url = conn.Descendants().FirstOrDefault(e => e.Name.LocalName == "url")?.Value.Trim();
            if (string.IsNullOrEmpty(url)) continue;
            if (conn.Elements().Any(e => e.Name.LocalName == "isDefaultSaveLocation" && e.Value.Trim() == "true")) def = urls.Count;
            urls.Add(url);
        }
        return (name, urls, def);
    }

    /// <summary>"knownfolder:{GUID}" or a plain path → a folder path.</summary>
    internal static string? ResolveLocation(string url)
    {
        if (url.StartsWith("knownfolder:", StringComparison.OrdinalIgnoreCase))
            return Guid.TryParse(url[12..], out var id) ? PathParser.KnownFolder(id) : null;
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(url, UriKind.Absolute, out var u)) return u.LocalPath;
        return Path.IsPathRooted(url) ? url : null;
    }

    // ---- Quick Access pins -----------------------------------------------------------------------------------------

    /// <summary>
    /// Folders pinned to Quick Access in File Explorer (read through the Shell.Application object on its own STA thread,
    /// at most 3 s). Frequent-but-not-pinned folders are left out.
    /// </summary>
    public static List<string> PinnedQuickAccess()
    {
        var result = new List<string>();
        var t = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic? ns = shell.NameSpace("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}");
                if (ns == null) return;
                foreach (dynamic item in ns.Items())
                {
                    object? pinned = item.ExtendedProperty("System.Home.IsPinned");
                    string? path = item.Path as string;
                    if (pinned is true && !string.IsNullOrEmpty(path) && Path.IsPathRooted(path)) lock (result) result.Add(path);
                }
            }
            catch (Exception ex) { CoreLog.Error("Reading Quick Access pins", ex); }
        }) { IsBackground = true, Name = "QuickAccessPins" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(3000)) CoreLog.Error("Reading Quick Access pins took over 3 s; skipped", null);
        lock (result) return result.ToList();
    }

    private static string IndirectString(string s)
    {
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : "";
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint str, string assoc, string? extra, StringBuilder? outText, ref uint outSize);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder outBuf, int outSize, IntPtr reserved);
}
