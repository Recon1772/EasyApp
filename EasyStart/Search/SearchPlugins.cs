using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>The search plugins (built in, then enabled outside ones) and their on/off and prefix settings (config.json "searchPlugins").</summary>
public static class SearchPlugins
{
    private static readonly ISearchPlugin[] BuiltIn =
    {
        new WindowSwitcherPlugin(),
        new WorkspacesPlugin(),
        new SettingsPagesPlugin(),
        new IndexSearchPlugin(),
        new CalculatorPlugin(),
        new CommandRunnerPlugin(),
        new WebSearchPlugin(),
        new BookmarksPlugin(),
        new SymbolsPlugin(),
        new DateMathsPlugin(),
        new ProcessPlugin(),
    };

    private static IReadOnlyList<ISearchPlugin> _all = BuiltIn;

    public static IReadOnlyList<ISearchPlugin> All => _all;

    /// <summary>Replaces the outside plugins' search parts (on the UI thread, when plugins are turned on or off).</summary>
    public static void SetExternal(IEnumerable<ISearchPlugin> external) => _all = BuiltIn.Concat(external).ToArray();

    public static ISearchPlugin? Get(string id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>Whether the plugin runs now: switched on, and EasyStart is not in safe mode.</summary>
    public static bool IsEnabled(ISearchPlugin p) => !SafeMode.IsOn && IsSwitchedOn(p);

    /// <summary>The user's on/off setting (what Settings and the palette show and change).</summary>
    public static bool IsSwitchedOn(ISearchPlugin p) =>
        ConfigService.Current.SearchPlugins.TryGetValue(p.Id, out var s) ? s.Enabled : p.DefaultEnabled;

    /// <summary>The prefix in use: the user's own, else the default. "" or null means none.</summary>
    public static string? PrefixOf(ISearchPlugin p) =>
        ConfigService.Current.SearchPlugins.TryGetValue(p.Id, out var s) && s.Prefix != null ? s.Prefix : p.DefaultPrefix;

    /// <summary>
    /// Which plugins answer this query. A query that starts with an enabled plugin's prefix goes to
    /// that plugin alone (the longest matching prefix wins); otherwise every enabled plugin that runs
    /// without a prefix answers.
    /// </summary>
    public static (List<ISearchPlugin> Plugins, string Text, bool Prefixed) Resolve(string query)
    {
        var enabled = All.Where(IsEnabled).ToList();
        var byPrefix = enabled
            .Select(p => (Plugin: p, Prefix: PrefixOf(p)))
            .Where(x => !string.IsNullOrEmpty(x.Prefix) && query.StartsWith(x.Prefix!, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Prefix!.Length)
            .FirstOrDefault();
        if (byPrefix.Plugin != null)
            return (new List<ISearchPlugin> { byPrefix.Plugin }, query[byPrefix.Prefix!.Length..].Trim(), true);
        return (enabled.Where(p => p.RunsWithoutPrefix).ToList(), query, false);
    }

    public static void SetEnabled(string id, bool enabled)
    {
        var map = ConfigService.Current.SearchPlugins;
        if (!map.TryGetValue(id, out var s)) map[id] = s = new SearchPluginSetting();
        s.Enabled = enabled;
        ConfigService.Save();
    }

    /// <summary>Why this prefix can't be used, or null. Prefixes are 1 to 3 symbols, so they never eat a normal search.</summary>
    public static string? PrefixProblem(string prefix)
    {
        if (prefix.Length is < 1 or > 3) return "Use 1 to 3 symbols";
        if (prefix.Any(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c))) return "Use symbols only, no letters, digits or spaces";
        return null;
    }
}
