using System.Windows.Media;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Search;

/// <summary>Result groups, in the order they are shown.</summary>
public enum SearchGroup { None, Top, Processes, Apps, Workspaces, Windows, Settings, System, Documents, Media, Folders, Bookmarks, Clipboard, Dates, Calculator, Colours, Symbols, Plugins, Commands, Web, Notice }

/// <summary>One scored result. <paramref name="Top"/> puts it in "Top result" whatever its group.</summary>
public readonly record struct SearchHit(LaunchItem Item, int Score, bool Top = false);

/// <summary>
/// A source of search results. Plugins with a prefix answer alone when the query starts with it
/// (e.g. "&gt;dir"); plugins that run without a prefix also answer every plain query.
/// </summary>
public interface ISearchPlugin
{
    /// <summary>Saved in config.json ("searchPlugins"), so never rename one.</summary>
    string Id { get; }
    string Name { get; }
    string Description { get; }
    /// <summary>Null when the plugin has no prefix.</summary>
    string? DefaultPrefix { get; }
    bool RunsWithoutPrefix { get; }
    /// <summary>Slow plugins run off the UI thread after a short pause in typing, and can be cancelled.</summary>
    bool IsSlow { get; }
    /// <summary>Whether the plugin is on before the user has changed its switch (opt-in plugins return false).</summary>
    bool DefaultEnabled => true;
    /// <param name="text">The query without the prefix.</param>
    /// <param name="prefixed">True when the user typed this plugin's prefix.</param>
    IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct);
}

/// <summary>A result made by a plugin. <see cref="Execute"/> returns true when the menu should close.</summary>
public sealed class PluginResult : LaunchItem
{
    private IconService.IconPair? _icons;
    private bool _requested;

    public SearchGroup ResultGroup { get; init; }
    public string GlyphCode { get; init; } = "";
    public string KindText { get; init; } = "";
    /// <summary>A file or exe whose shell icon is shown (loaded lazily).</summary>
    public string? IconPath { get; init; }
    /// <summary>When set, the right-click menu offers "Open file location".</summary>
    public string? LocationPath { get; init; }
    public Func<bool> Execute { get; init; } = () => false;
    /// <summary>When set, Enter pastes this text into the app the user came from (Shift+Enter copies it) instead of <see cref="Execute"/>.</summary>
    public string? PasteText { get; init; }
    /// <summary>A ready-made picture (a colour swatch) shown instead of a shell icon.</summary>
    public ImageSource? Image { get; init; }
    /// <summary>An information line ("Windows Search is off"): shown dimmed and never selected.</summary>
    public bool Notice { get; init; }
    /// <summary>An outside plugin's colour swatch (#RGB, #RRGGBB or #RRGGBBAA), drawn when first shown.</summary>
    public string? SwatchHex { get; init; }
    private ImageSource? _swatch;

    public override SearchGroup DefaultGroup => ResultGroup;
    public override string Kind => KindText;
    public override string? Glyph => GlyphCode;
    public override bool IsNotice => Notice;
    public override bool CanOpenLocation => LocationPath != null;
    public override string? HistoryKey => LocationPath != null && !Notice ? "file:" + LocationPath : null;

    public override ImageSource? Icon
    {
        get
        {
            if (Image != null) return Image;
            if (SwatchHex != null) return _swatch ??= PluginVerbs.Swatch(SwatchHex);
            if (IconPath == null) return null;
            if (!_requested)
            {
                _requested = true;
                IconService.Request(IconPath, pair => { _icons = pair; OnPropertyChanged(nameof(Icon)); });
            }
            if (_icons == null) return null;
            return IconService.Greyscale ? _icons.Grey : _icons.Color;
        }
    }

    public static PluginResult MakeNotice(string text) =>
        new() { Name = text, ResultGroup = SearchGroup.Notice, GlyphCode = "", Notice = true };
}
