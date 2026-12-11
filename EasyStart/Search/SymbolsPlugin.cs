using System.IO;
using System.Reflection;

namespace EasyStart.Search;

/// <summary>One emoji or symbol from the embedded symbols.txt.</summary>
public sealed record SymbolEntry(string Text, string Name, string Tags);

/// <summary>
/// ":" + a name finds emoji and symbols (arrows, maths, Greek, Hebrew, currency, …) by their Unicode
/// names. Enter pastes the character into the app the user came from; Shift+Enter copies it.
/// The names come from an embedded file, loaded on first use.
/// </summary>
public sealed class SymbolsPlugin : ISearchPlugin
{
    private static readonly Lazy<List<SymbolEntry>> Data = new(Load);

    public string Id => "symbols";
    public string Name => "Emoji and symbols";
    public string Description => "Finds emoji and symbols by name, e.g. :heart, :right arrow, :alpha. Enter pastes into the last app, Shift+Enter copies.";
    public string? DefaultPrefix => ":";
    public bool RunsWithoutPrefix => false;
    public bool IsSlow => true;

    public static IReadOnlyList<SymbolEntry> All => Data.Value;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (text.Length == 0)
            return new[] { new SearchHit(PluginResult.MakeNotice("Type a name, e.g. :smile, :right arrow, :alpha, :not equal"), 1) };
        var hits = Find(text, SearchRanker.MaxResults, ct)
            .Select(x => new SearchHit(Make(x.Entry), x.Score))
            .ToList();
        return hits.Count > 0 ? hits : new[] { new SearchHit(PluginResult.MakeNotice("No emoji or symbol by that name"), 1) };
    }

    /// <summary>The best matches by name (then tags).</summary>
    public static List<(SymbolEntry Entry, int Score)> Find(string text, int max, CancellationToken ct = default)
    {
        var found = new List<(SymbolEntry, int, int)>();
        var all = All;
        for (int i = 0; i < all.Count; i++)
        {
            if ((i & 511) == 0) ct.ThrowIfCancellationRequested();
            int score = SearchRanker.Score(all[i].Name, all[i].Tags, text);
            if (score > 0) found.Add((all[i], score, i));
        }
        // Among equal scores the shortest name first ("alpha" before "alpha with tonos"), then file order.
        return found.OrderByDescending(x => x.Item2).ThenBy(x => x.Item1.Name.Length).ThenBy(x => x.Item3).Take(max).Select(x => (x.Item1, x.Item2)).ToList();
    }

    private static PluginResult Make(SymbolEntry s) => new()
    {
        Name = s.Text + "   " + s.Name,
        Keywords = s.Tags,
        KindText = "ENTER PASTES",
        ResultGroup = SearchGroup.Symbols,
        PasteText = s.Text,
    };

    private static List<SymbolEntry> Load()
    {
        var list = new List<SymbolEntry>(4200);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("EasyStart.symbols.txt");
        if (stream == null) return list;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split('\t');
            if (parts.Length >= 2) list.Add(new SymbolEntry(parts[0], parts[1], parts.Length > 2 ? parts[2] : ""));
        }
        return list;
    }
}
