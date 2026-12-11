using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Search;

/// <summary>
/// Short names for results ("ps" for PowerShell, "thesis" for a folder), in config.json "searchAliases".
/// Typing an alias exactly puts its result first. One alias per result; aliases are unique (case ignored).
/// </summary>
public static class SearchAliases
{
    public const int MaxLength = 20;

    /// <summary>Why this alias can't be used, or null. <paramref name="key"/> is the result it is for (its own alias may repeat).</summary>
    public static string? Problem(IEnumerable<SearchAlias> all, string alias, string key)
    {
        alias = alias.Trim();
        if (alias.Length is < 1 or > MaxLength) return $"Use 1 to {MaxLength} characters";
        if (!char.IsLetterOrDigit(alias[0])) return "Start with a letter or digit (symbols start a plugin prefix)";
        if (alias.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' '))) return "Use letters, digits, spaces, - _ or . only";
        var other = all.FirstOrDefault(a => a.Key != key && a.Alias.Equals(alias, StringComparison.CurrentCultureIgnoreCase));
        return other != null ? $"\"{alias}\" is already the alias of {other.Name}" : null;
    }

    /// <summary>Sets (or with an empty alias removes) the alias of one result.</summary>
    public static void Set(List<SearchAlias> all, string alias, LaunchItem item)
    {
        if (item.HistoryKey is not { } key) return;
        all.RemoveAll(a => a.Key == key);
        alias = alias.Trim();
        if (alias.Length > 0)
            all.Add(new SearchAlias { Alias = alias, Key = key, Name = item.Name, Folder = item.DefaultGroup == SearchGroup.Folders });
    }

    public static string AliasOf(IEnumerable<SearchAlias> all, LaunchItem item) =>
        item.HistoryKey is { } key ? all.FirstOrDefault(a => a.Key == key)?.Alias ?? "" : "";

    /// <summary>The alias typed exactly (case and outer spaces ignored), or null.</summary>
    public static SearchAlias? Find(IEnumerable<SearchAlias> all, string query)
    {
        query = query.Trim();
        return query.Length == 0 ? null : all.FirstOrDefault(a => a.Alias.Equals(query, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// The result an alias points to: the installed app, settings page or tile, or a file result made from
    /// the saved path without touching the disk (a file that has gone just fails to open, as from the index). Null when
    /// the app or tile is gone.
    /// </summary>
    public static LaunchItem? Resolve(SearchAlias a)
    {
        int colon = a.Key.IndexOf(':');
        if (colon < 0) return null;
        string kind = a.Key[..colon], value = a.Key[(colon + 1)..];
        var cmp = StringComparison.OrdinalIgnoreCase;
        return kind switch
        {
            "app" => AppIndexService.Apps.FirstOrDefault(x => x.Target.Equals(value, cmp)),
            "settings" => CatalogService.SettingsPages.FirstOrDefault(x => x.Uri.Equals(value, cmp)),
            "shortcut" => CatalogService.Shortcuts.FirstOrDefault(x => x.Id == value),
            "file" => IndexSearchPlugin.FileResult(value, a.Name, a.Folder),
            _ => null,
        };
    }

    /// <summary>The hit for a query that is exactly an alias: Top, above every other result.</summary>
    public static SearchHit? Hit(string query) =>
        Find(ConfigService.Current.SearchAliases, query) is { } a && Resolve(a) is { } item
            ? new SearchHit(item, SearchRanker.AliasScore, Top: true)
            : null;
}
