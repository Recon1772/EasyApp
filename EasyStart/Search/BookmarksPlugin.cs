using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>One browser bookmark. <see cref="Profile"/> is the Chromium profile folder ("Default", "Profile 1").</summary>
public sealed record Bookmark(string Title, string Url, string Folder, string Browser, string Profile);

/// <summary>
/// Bookmarks from Chrome, Edge and Firefox, read from their files on this PC (read-only, never the
/// browsing history). Chrome/Edge keep a "Bookmarks" JSON file per profile; Firefox keeps bookmarks
/// in a database, so its newest daily backup (bookmarkbackups\*.jsonlz4) is read instead. Files are
/// re-read only when they change. Off until the user turns it on.
/// </summary>
public sealed class BookmarksPlugin : ISearchPlugin
{
    private static readonly TimeSpan RescanEvery = TimeSpan.FromMinutes(1);
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime Stamp, List<Bookmark> Items)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private List<(string Browser, string File, string Profile)> _sources = new();
    private DateTime _scannedAt = DateTime.MinValue;

    public string Id => "bookmarks";
    public string Name => "Browser bookmarks";
    public string Description => "Bookmarks from Chrome, Edge and Firefox, read on this PC (never your history). Firefox's come from its daily bookmark backup.";
    public string? DefaultPrefix => "*";
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => true;
    public bool DefaultEnabled => false;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (text.Length < (prefixed ? 1 : 2))
            return prefixed ? new[] { new SearchHit(PluginResult.MakeNotice("Type to search your bookmarks"), 1) } : Array.Empty<SearchHit>();
        var all = Load(ct);
        if (all.Count == 0)
            return prefixed ? new[] { new SearchHit(PluginResult.MakeNotice("No Chrome, Edge or Firefox bookmarks found"), 1) } : Array.Empty<SearchHit>();
        return all
            .Select(b => (b, Score: SearchRanker.Score(b.Title, b.Url + " " + b.Folder, text)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(prefixed ? SearchRanker.MaxResults : 10)
            .Select(x => new SearchHit(Make(x.b), x.Score))
            .ToList();
    }

    private List<Bookmark> Load(CancellationToken ct)
    {
        lock (_lock)
        {
            if (DateTime.UtcNow - _scannedAt > RescanEvery)
            {
                _sources = Sources().ToList();
                _scannedAt = DateTime.UtcNow;
            }
            var result = new List<Bookmark>();
            var seen = new HashSet<(string, string)>();
            foreach (var (browser, file, profile) in _sources)
            {
                ct.ThrowIfCancellationRequested();
                DateTime stamp;
                try { stamp = File.GetLastWriteTimeUtc(file); } catch { continue; }
                if (!_cache.TryGetValue(file, out var entry) || entry.Stamp != stamp)
                {
                    entry = (stamp, Read(browser, file, profile));
                    _cache[file] = entry;
                }
                // The same bookmark synced to several profiles shows once per browser.
                result.AddRange(entry.Items.Where(b => seen.Add((b.Browser, b.Url))));
            }
            return result;
        }
    }

    private static List<Bookmark> Read(string browser, string file, string profile)
    {
        try
        {
            byte[] bytes = ReadShared(file);
            return browser == "Firefox"
                ? ParseFirefox(Encoding.UTF8.GetString(MozLz4.Decode(bytes)))
                : ParseChromium(Encoding.UTF8.GetString(bytes), browser, profile);
        }
        catch (Exception ex)
        {
            Log.Warn($"Bookmarks: couldn't read {browser} bookmarks ({Path.GetFileName(file)}): {ex.Message}");
            return new List<Bookmark>();
        }
    }

    /// <summary>Reads a file another program may have open; if it's locked, reads a temporary copy instead.</summary>
    private static byte[] ReadShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            return ms.ToArray();
        }
        catch (IOException)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "EasyStart-bookmarks-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.Copy(path, tmp);
                return File.ReadAllBytes(tmp);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }
    }

    private static IEnumerable<(string Browser, string File, string Profile)> Sources()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var (browser, dir) in new[] { ("Chrome", Path.Combine(local, @"Google\Chrome\User Data")), ("Edge", Path.Combine(local, @"Microsoft\Edge\User Data")) })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var profile in SafeDirs(dir))
            {
                string f = Path.Combine(profile, "Bookmarks");
                if (File.Exists(f)) yield return (browser, f, Path.GetFileName(profile));
            }
        }
        string ff = Path.Combine(roaming, @"Mozilla\Firefox\Profiles");
        if (!Directory.Exists(ff)) yield break;
        foreach (var profile in SafeDirs(ff))
        {
            string backups = Path.Combine(profile, "bookmarkbackups");
            if (!Directory.Exists(backups)) continue;
            var newest = new DirectoryInfo(backups).EnumerateFiles("*.jsonlz4").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest != null) yield return ("Firefox", newest.FullName, Path.GetFileName(profile));
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); }
        catch (Exception ex) { Log.Warn($"Bookmarks: can't list {dir}: {ex.Message}"); return Array.Empty<string>(); }
    }

    /// <summary>Only links a browser can open from its command line (no javascript: or data: bookmarklets).</summary>
    private static bool Usable(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Chrome/Edge "Bookmarks": { roots: { bookmark_bar|other|synced: { type, name, url, children } } }.</summary>
    public static List<Bookmark> ParseChromium(string json, string browser, string profile)
    {
        var list = new List<Bookmark>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object) return list;
        foreach (var root in roots.EnumerateObject())
            if (root.Value.ValueKind == JsonValueKind.Object) Walk(root.Value, "");
        return list;

        void Walk(JsonElement node, string folder)
        {
            string type = Str(node, "type"), name = Str(node, "name");
            if (type == "url")
            {
                string url = Str(node, "url");
                if (Usable(url)) list.Add(new Bookmark(name.Length > 0 ? name : url, url, folder, browser, profile));
            }
            else if (node.TryGetProperty("children", out var kids) && kids.ValueKind == JsonValueKind.Array)
            {
                string sub = folder.Length == 0 ? name : folder + "/" + name;
                foreach (var k in kids.EnumerateArray()) Walk(k, sub);
            }
        }
    }

    /// <summary>A Firefox bookmark backup: nested { title, uri, children } objects.</summary>
    public static List<Bookmark> ParseFirefox(string json)
    {
        var list = new List<Bookmark>();
        using var doc = JsonDocument.Parse(json);
        Walk(doc.RootElement, "");
        return list;

        void Walk(JsonElement node, string folder)
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            string title = Str(node, "title"), uri = Str(node, "uri");
            if (uri.Length > 0)
            {
                if (Usable(uri)) list.Add(new Bookmark(title.Length > 0 ? title : uri, uri, folder, "Firefox", ""));
                return;
            }
            if (node.TryGetProperty("children", out var kids) && kids.ValueKind == JsonValueKind.Array)
            {
                string sub = title.Length == 0 ? folder : folder.Length == 0 ? title : folder + "/" + title;
                foreach (var k in kids.EnumerateArray()) Walk(k, sub);
            }
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static PluginResult Make(Bookmark b) => new()
    {
        Name = b.Title,
        Keywords = b.Url,
        KindText = b.Browser.ToUpperInvariant(),
        GlyphCode = "", // star
        ResultGroup = SearchGroup.Bookmarks,
        Execute = () => Open(b),
    };

    /// <summary>Opens the bookmark in the browser (and Chromium profile) it came from; the default browser if that can't be found.</summary>
    private static bool Open(Bookmark b)
    {
        string? exe = BrowserExe(b.Browser);
        if (exe == null) return ShellService.Open(b.Url);
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (b.Browser != "Firefox" && b.Profile.Length > 0) psi.ArgumentList.Add("--profile-directory=" + b.Profile);
            psi.ArgumentList.Add(b.Url);
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Bookmarks: couldn't start {b.Browser}: {ex.Message}");
            return ShellService.Open(b.Url);
        }
    }

    private static string? BrowserExe(string browser)
    {
        string exe = browser switch { "Chrome" => "chrome.exe", "Edge" => "msedge.exe", _ => "firefox.exe" };
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if (key?.GetValue(null) is string p && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
            catch { }
        }
        return null;
    }
}

/// <summary>Firefox's "mozLz40" files: an 8-byte magic, the decompressed size, then one LZ4 block.</summary>
public static class MozLz4
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("mozLz40\0");

    public static byte[] Decode(byte[] file)
    {
        if (file.Length < 12 || !file.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("Not a mozLz4 file");
        int size = BitConverter.ToInt32(file, 8);
        if (size < 0 || size > 256 * 1024 * 1024) throw new InvalidDataException("Bad mozLz4 size");
        return Lz4Block(file.AsSpan(12), size);
    }

    /// <summary>Decodes one LZ4 block: tokens of (literal length, match length), literals, then a 2-byte back offset.</summary>
    public static byte[] Lz4Block(ReadOnlySpan<byte> src, int size)
    {
        var dst = new byte[size];
        int s = 0, d = 0;
        try
        {
            while (s < src.Length)
            {
                int token = src[s++];
                int lit = token >> 4;
                if (lit == 15) { int b; do { b = src[s++]; lit += b; } while (b == 255); }
                src.Slice(s, lit).CopyTo(dst.AsSpan(d, lit));
                s += lit; d += lit;
                if (s >= src.Length) break; // the last sequence has literals only

                int offset = src[s] | (src[s + 1] << 8);
                s += 2;
                int len = token & 15;
                if (len == 15) { int b; do { b = src[s++]; len += b; } while (b == 255); }
                len += 4;
                if (offset == 0 || offset > d || d + len > size) throw new InvalidDataException("Bad LZ4 data");
                for (int i = 0; i < len; i++, d++) dst[d] = dst[d - offset]; // overlapping copies repeat bytes
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("Bad LZ4 data", ex);
        }
        return d == size ? dst : dst[..d];
    }
}
