using EasyStart.ViewModels;

namespace EasyStart.Search;

/// <summary>Scores names against the query and merges results from every source into one ordered list.</summary>
public static class SearchRanker
{
    public const int Exact = 1000;
    public const int MaxResults = 40;

    /// <summary>Most results shown per group in a plain search (a prefixed search shows up to <see cref="MaxResults"/>).</summary>
    private static int Cap(SearchGroup g) => g switch
    {
        SearchGroup.Top => 3,
        SearchGroup.Processes => 30, // only answers "kill …" / "end …", so it may fill the list
        SearchGroup.Apps => 8,
        SearchGroup.Windows => 5,
        SearchGroup.Settings => 5,
        SearchGroup.System => 4,
        SearchGroup.Documents => 8,
        SearchGroup.Media => 5,
        SearchGroup.Folders => 5,
        SearchGroup.Bookmarks => 5,
        SearchGroup.Symbols => 8,
        SearchGroup.Colours => 3,
        SearchGroup.Plugins => 5,
        SearchGroup.Clipboard => 3,
        SearchGroup.Commands => 5,
        _ => 2,
    };

    /// <summary>Exact beats prefix beats word-prefix beats acronym beats substring beats keyword match.</summary>
    public static int Score(string name, string keywords, string q)
    {
        var cmp = StringComparison.CurrentCultureIgnoreCase;
        if (name.Equals(q, cmp)) return Exact;
        if (name.StartsWith(q, cmp)) return 800;
        var words = name.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(w => w.StartsWith(q, cmp))) return 600;
        if (q.Length >= 2 && string.Concat(words.Select(w => w[0])).StartsWith(q, cmp)) return 500;
        if (name.Contains(q, cmp)) return 400;
        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 1 && tokens.All(t => name.Contains(t, cmp) || keywords.Contains(t, cmp))) return 300;
        if (keywords.Contains(q, cmp)) return 200;
        return 0;
    }

    /// <summary>Score of a result whose alias was typed exactly: first of all.</summary>
    public const int AliasScore = 2000;

    /// <summary>The match score plus the learned boost, kept below <see cref="Exact"/> so an exact name match still wins.</summary>
    public static int Learned(int score, double frecency) =>
        score >= Exact ? score : Math.Min(Exact - 1, score + SearchHistory.Boost(frecency));

    /// <summary>A good match (prefix or word start) the user picks often is promoted to Top result.</summary>
    public static bool LearnedTop(int score, double frecency) => score >= 600 && frecency >= SearchHistory.TopFrecency;

    /// <summary>
    /// Exact name matches (and hits marked Top) first, then by group (apps, windows, settings, files,
    /// plugins), then by score and shorter name. Sets each item's <see cref="LaunchItem.ShownGroup"/>.
    /// <paramref name="frecency"/> (learned ranking) only boosts results that already match; a result found
    /// twice (same item, or same file path) keeps its best score.
    /// </summary>
    public static List<LaunchItem> Rank(IEnumerable<SearchHit> hits, bool prefixed, Func<LaunchItem, double>? frecency = null)
    {
        var best = new Dictionary<object, (LaunchItem Item, int Score, SearchGroup Group, int Order)>();
        int order = 0;
        foreach (var h in hits)
        {
            if (h.Score <= 0) continue;
            double f = h.Score < Exact && frecency != null ? frecency(h.Item) : 0;
            int score = Learned(h.Score, f);
            var group = h.Top || h.Score >= Exact || LearnedTop(h.Score, f) ? SearchGroup.Top : h.Item.DefaultGroup;
            // The same file can come from the index and from an alias as two objects; everything else by reference.
            object key = h.Item is PluginResult { HistoryKey: { } k } ? k : h.Item;
            if (!best.TryGetValue(key, out var old) || score > old.Score || (group == SearchGroup.Top && old.Group != SearchGroup.Top))
                best[key] = (h.Item, score, group, old.Item == null ? order++ : old.Order);
        }
        var ordered = best.Values
            .OrderBy(x => x.Group)
            .ThenBy(x => x.Score >= AliasScore ? 0 : 1) // an alias typed exactly comes first
            .ThenBy(x => x.Group == SearchGroup.Top ? x.Item.DefaultGroup : 0) // apps first among exact matches
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Item.Name.Length)
            .ThenBy(x => x.Order);

        var result = new List<LaunchItem>();
        var counts = new Dictionary<SearchGroup, int>();
        foreach (var (item, _, group, _) in ordered)
        {
            int n = counts.GetValueOrDefault(group);
            if (!prefixed && n >= Cap(group)) continue;
            counts[group] = n + 1;
            item.ShownGroup = group;
            result.Add(item);
            if (result.Count >= MaxResults) break;
        }
        return result;
    }
}
