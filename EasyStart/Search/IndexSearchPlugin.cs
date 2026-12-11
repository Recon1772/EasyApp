using System.Runtime.InteropServices;
using System.Text;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>
/// Documents, media and folders from the Windows Search index (names first, then file contents),
/// through the built-in Search.CollatorDSO OLE DB provider and late-bound ADO, so no package is
/// needed. Runs off the UI thread, one query at a time; a query that is no longer wanted is
/// skipped or stopped between rows. If Windows Search is off or the index is empty, one quiet
/// notice line says so instead of an error.
/// </summary>
public sealed class IndexSearchPlugin : ISearchPlugin
{
    private const int NameRows = 20, ContentRows = 10;
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1), EmptyCheckEvery = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private dynamic? _connection;
    private DateTime _failedAt = DateTime.MinValue, _emptyCheckedAt = DateTime.MinValue;
    private bool _indexEmpty;

    public string Id => "files";
    public string Name => "Files (Windows Search)";
    public string Description => "Documents, pictures and folders by name and content, from the Windows Search index and Everything if it's running.";
    public string? DefaultPrefix => "/";
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => true;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        // A sum, conversion or date sum answered elsewhere ("15% of 80", "today + 3 days") would only match random file contents.
        if (!prefixed && IsCalculation(text)) return Array.Empty<SearchHit>();
        string? contains = ContainsTerms(text);
        if (contains == null)
            return prefixed ? new[] { new SearchHit(PluginResult.MakeNotice("Type at least 2 letters to search files"), 1) } : Array.Empty<SearchHit>();

        // Everything (if chosen and running) gives names instantly; the index adds contents, or stands in for it.
        string source = ConfigService.Current.FileSearchSource;
        var fast = source == "index" ? null : EverythingHits(text, ct);
        if (fast != null && source == "everything") return fast;
        var indexed = IndexHits(text, contains, ct);
        if (fast == null) return indexed;
        var seen = fast.Select(h => ((PluginResult)h.Item).LocationPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return fast.Concat(indexed.Where(h => !h.Item.IsNotice && !seen.Contains(((PluginResult)h.Item).LocationPath ?? ""))).ToList();
    }

    private static List<SearchHit>? EverythingHits(string text, CancellationToken ct)
    {
        List<(string Path, bool Folder)>? found;
        try { found = EverythingClient.Search(text, NameRows, TimeSpan.FromMilliseconds(1500), ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Warn($"Everything query failed: {ex.Message}"); return null; }
        if (found == null) return null;
        return found
            .Where(f => !f.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                string name = Path.GetFileName(f.Path.TrimEnd('\\'));
                return new SearchHit(Make(f.Path, name, f.Folder ? "Directory" : "", KindOf(f.Path)), Math.Max(SearchRanker.Score(name, "", text), 350));
            })
            .ToList();
    }

    private static readonly HashSet<string> PictureExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".svg" };
    private static readonly HashSet<string> MediaExt = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".mp3", ".flac", ".wav", ".m4a", ".ogg", ".aac" };

    /// <summary>Everything gives no kind, so pictures and media are told apart by extension.</summary>
    private static string KindOf(string path)
    {
        string ext = Path.GetExtension(path);
        return PictureExt.Contains(ext) ? "Picture" : MediaExt.Contains(ext) ? "Video" : "";
    }

    private IEnumerable<SearchHit> IndexHits(string text, string contains, CancellationToken ct)
    {
        _gate.Wait(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow - _failedAt < RetryAfterFailure) return Off();
            try
            {
                var hits = Run(text, contains, ct);
                if (hits.Count == 0 && IsIndexEmpty())
                    return new[] { new SearchHit(PluginResult.MakeNotice("The Windows Search index is empty, so files aren't searched"), 1) };
                return hits;
            }
            catch (COMException ex)
            {
                // Service stopped or disabled, or the provider is missing.
                Log.Warn($"Windows Search query failed (0x{ex.HResult:X8}): {ex.Message}");
                _failedAt = DateTime.UtcNow;
                Close();
                return Off();
            }
        }
        finally { _gate.Release(); }
    }

    public static bool IsCalculation(string text) =>
        Units.TryConvert(text, out _, out _) || (Calculator.LooksLikeMaths(text) && Calculator.TryEvaluate(text, out _))
        || DateMaths.TryEvaluate(text, DateTime.Today, System.Globalization.CultureInfo.CurrentCulture, out _, out _);

    private static SearchHit[] Off() =>
        new[] { new SearchHit(PluginResult.MakeNotice("Windows Search is off, so files aren't searched"), 1) };

    /// <summary>
    /// The full-text condition: each word as a prefix term ("rep*" AND "2024*"). Null when the query
    /// has fewer than 2 usable characters. Quotes are dropped, so the user can't break the SQL.
    /// </summary>
    public static string? ContainsTerms(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').ToArray()).Trim('.'))
            .Where(w => w.Length > 0)
            .Take(6)
            .ToList();
        if (words.Sum(w => w.Length) < 2) return null;
        return string.Join(" AND ", words.Select(w => $"\"{w}*\""));
    }

    private List<SearchHit> Run(string text, string contains, CancellationToken ct)
    {
        _connection ??= Open();
        const string where = "SCOPE='file:'";
        string sql = "SELECT TOP {0} System.ItemPathDisplay, System.ItemNameDisplay, System.ItemType, System.KindText FROM SystemIndex WHERE {1} ORDER BY System.Search.Rank DESC";
        string c = contains.Replace("'", "''");

        var hits = new List<SearchHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Names first (they rank higher), then files whose contents match.
        Read(string.Format(sql, NameRows, $"{where} AND CONTAINS(System.FileName, '{c}')"), byName: true);
        ct.ThrowIfCancellationRequested();
        Read(string.Format(sql, ContentRows, $"{where} AND CONTAINS(*, '{c}')"), byName: false);
        return hits;

        void Read(string query, bool byName)
        {
            dynamic rs = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Recordset")!)!;
            try
            {
                rs.Open(query, _connection);
                while (!rs.EOF)
                {
                    ct.ThrowIfCancellationRequested();
                    string path = Field(rs, 0), name = Field(rs, 1), type = Field(rs, 2), kind = Field(rs, 3);
                    // Shortcuts are left out: apps already come from the Start menu.
                    if (path.Length > 0 && !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && seen.Add(path))
                    {
                        int score = byName ? Math.Max(SearchRanker.Score(name, "", text), 350) : 250;
                        hits.Add(new SearchHit(Make(path, name, type, kind), score));
                    }
                    rs.MoveNext();
                }
            }
            finally
            {
                try { if (rs.State != 0) rs.Close(); } catch { }
                Marshal.FinalReleaseComObject(rs);
            }
        }
    }

    private static string Field(dynamic rs, int i)
    {
        object? v = rs.Fields.Item(i).Value;
        return v is string s ? s : v?.ToString() ?? "";
    }

    /// <summary>A file or folder result for a known path (aliases), built without touching the disk.</summary>
    public static PluginResult FileResult(string path, string name, bool folder) => Make(path, name, folder ? "Directory" : "", "");

    private static PluginResult Make(string path, string name, string type, string kind)
    {
        bool folder = type == "Directory";
        var group = folder ? SearchGroup.Folders
            : kind is "Picture" or "Video" or "Music" ? SearchGroup.Media
            : SearchGroup.Documents;
        return new PluginResult
        {
            Name = name.Length > 0 ? name : Path.GetFileName(path),
            Keywords = path,
            KindText = ShortFolder(path),
            IconPath = path,
            LocationPath = path,
            ResultGroup = group,
            Execute = () =>
            {
                if (!folder) return ShellService.Open(path);
                FilesLauncher.Open(path);
                return true;
            },
        };
    }

    /// <summary>The parent folder, shortened for the narrow right-hand column ("…\Reports\2024").</summary>
    public static string ShortFolder(string path)
    {
        string dir = Path.GetDirectoryName(path) ?? "";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && dir.StartsWith(home, StringComparison.OrdinalIgnoreCase)) dir = "~" + dir[home.Length..];
        if (dir.Length <= 28) return dir;
        var parts = dir.Split('\\');
        var sb = new StringBuilder(parts[^1]);
        for (int i = parts.Length - 2; i >= 0 && sb.Length + parts[i].Length < 24; i--) sb.Insert(0, parts[i] + "\\");
        return "…\\" + sb;
    }

    private static dynamic Open()
    {
        dynamic conn = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection") ?? throw new COMException("ADO is not available"))!;
        conn.CommandTimeout = 5;
        conn.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
        return conn;
    }

    private bool IsIndexEmpty()
    {
        if (DateTime.UtcNow - _emptyCheckedAt < EmptyCheckEvery) return _indexEmpty;
        _emptyCheckedAt = DateTime.UtcNow;
        dynamic rs = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Recordset")!)!;
        try
        {
            rs.Open("SELECT TOP 1 System.ItemUrl FROM SystemIndex WHERE SCOPE='file:'", _connection);
            _indexEmpty = rs.EOF;
            rs.Close();
        }
        finally { Marshal.FinalReleaseComObject(rs); }
        return _indexEmpty;
    }

    private void Close()
    {
        try { if (_connection != null) { _connection.Close(); Marshal.FinalReleaseComObject(_connection); } } catch { }
        _connection = null;
    }
}
