using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Search;

/// <summary>Windows Settings pages (ms-settings: links) found by name or keyword, e.g. "bluetooth".</summary>
public sealed class SettingsPagesPlugin : ISearchPlugin
{
    public string Id => "settings";
    public string Name => "Windows Settings pages";
    public string Description => "Finds pages such as Bluetooth, Display or Wi-Fi by name.";
    public string? DefaultPrefix => null;
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => false;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (text.Length == 0) return CatalogService.SettingsPages.Select(p => new SearchHit(p, 1));
        return CatalogService.SettingsPages.Select(p => new SearchHit(p, SearchRanker.Score(p.Name, p.Keywords, text)));
    }
}

/// <summary>
/// "Search the web for …": opens the default browser with the query. The app itself never goes
/// online (no suggestions are fetched).
/// </summary>
public sealed class WebSearchPlugin : ISearchPlugin
{
    public static readonly (string Id, string Name, string Url)[] Engines =
    {
        ("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q="),
        ("google", "Google", "https://www.google.com/search?q="),
        ("bing", "Bing", "https://www.bing.com/search?q="),
    };

    public string Id => "web";
    public string Name => "Web search";
    public string Description => "Last result opens your browser with the search. Nothing is sent until you pick it.";
    public string? DefaultPrefix => "?";
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => false;

    public static (string Id, string Name, string Url) Engine
    {
        get
        {
            var e = Engines.FirstOrDefault(x => x.Id == ConfigService.Current.WebSearchEngine);
            return e.Id != null ? e : Engines[0];
        }
    }

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (text.Length == 0)
        {
            if (prefixed) yield return new SearchHit(PluginResult.MakeNotice("Type what to search the web for"), 1);
            yield break;
        }
        var engine = Engine;
        string url = engine.Url + Uri.EscapeDataString(text);
        yield return new SearchHit(new PluginResult
        {
            Name = $"Search {engine.Name} for \"{text}\"",
            KindText = "BROWSER",
            GlyphCode = "", // globe
            ResultGroup = SearchGroup.Web,
            Execute = () => ShellService.Open(url),
        }, 1, Top: prefixed);
    }
}

/// <summary>"&gt;" runs a command in PowerShell or cmd, always as the normal user, and keeps a short history.</summary>
public sealed class CommandRunnerPlugin : ISearchPlugin
{
    public string Id => "commands";
    public string Name => "Command runner";
    public string Description => "Runs a command in a new PowerShell or cmd window, as you, never as administrator.";
    public string? DefaultPrefix => ">";
    public bool RunsWithoutPrefix => false;
    public bool IsSlow => false;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        string shell = CommandRunner.UseCmd ? "CMD" : "POWERSHELL";
        if (text.Length > 0)
            yield return new SearchHit(Run(text, shell), 1000, Top: true);
        else
            yield return new SearchHit(PluginResult.MakeNotice($"Type a command to run in {(CommandRunner.UseCmd ? "cmd" : "PowerShell")}"), 1);

        int score = 900;
        foreach (var h in CommandRunner.History)
        {
            if (h == text || (text.Length > 0 && !h.Contains(text, StringComparison.CurrentCultureIgnoreCase))) continue;
            yield return new SearchHit(Run(h, "HISTORY"), score--);
        }
    }

    private static PluginResult Run(string command, string kind) => new()
    {
        Name = command,
        KindText = kind,
        GlyphCode = "", // command prompt
        ResultGroup = SearchGroup.Commands,
        Execute = () => CommandRunner.Run(command),
    };
}
