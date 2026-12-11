using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using EasyApp.Plugins;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>
/// An outside plugin's search part, shown like a built-in search plugin (Settings > Search switch and prefix).
/// The plugin runs as its own process on the slow-search worker, with its time limit (see <see cref="PluginHost"/>).
/// </summary>
public sealed class ExternalSearchPlugin : ISearchPlugin
{
    public const string IdPrefix = "plugin.";
    private readonly Regex? _match;

    public ExternalSearchPlugin(PluginInfo plugin)
    {
        Plugin = plugin;
        if (plugin.Search?.Match is { Length: > 0 } m) _match = new Regex(m, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }

    public PluginInfo Plugin { get; }

    /// <summary>Saved in config "searchPlugins" as "plugin.&lt;plugin id&gt;".</summary>
    public string Id => IdPrefix + Plugin.Id;
    public string Name => Plugin.Name;
    public string Description => (Plugin.Manifest?.Description is { Length: > 0 } d ? d + " " : "") + $"Outside plugin by {Plugin.Manifest?.Author}.";
    public string? DefaultPrefix => Plugin.Search?.Prefix;
    public bool RunsWithoutPrefix => Plugin.Search?.WithoutPrefix == true;
    public bool IsSlow => true;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (text.Length == 0) return Array.Empty<SearchHit>();
        if (!prefixed && _match != null)
        {
            try { if (!_match.IsMatch(text)) return Array.Empty<SearchHit>(); }
            catch (RegexMatchTimeoutException) { return Array.Empty<SearchHit>(); }
        }
        var items = PluginHost.SearchAsync(Plugin, text, prefixed, ct).GetAwaiter().GetResult();
        if (items == null || ct.IsCancellationRequested) return Array.Empty<SearchHit>();
        return items.Select((it, i) => new SearchHit(ToResult(it), it.Score > 0 ? it.Score : 900 - i, Top: prefixed && i == 0)).ToList();
    }

    private PluginResult ToResult(PluginItem it) => new()
    {
        Name = it.Title,
        KindText = it.Subtitle.Length > 0 ? it.Subtitle : Plugin.Name.ToUpperInvariant(),
        GlyphCode = it.Glyph ?? "", // puzzle piece
        SwatchHex = it.Swatch, // drawn on the UI thread when shown (it reads a theme brush)
        ResultGroup = SearchGroup.Plugins,
        PasteText = it.Verb == PluginVerb.Paste ? it.Value : null,
        LocationPath = it.Verb == PluginVerb.Open && !PluginVerbs.IsWeb(it.Value) && File.Exists(it.Value) ? it.Value : null,
        Execute = () => PluginVerbs.Run(Plugin, it.Verb, it.Value),
    };
}

/// <summary>What EasyStart does for a plugin result or action reply. Only these verbs exist; nothing runs a command line.</summary>
public static class PluginVerbs
{
    /// <summary>Runs one of the plugin's own actions (set by the main window: it shows the reply).</summary>
    public static Action<PluginInfo, string>? RunAction { get; set; }

    public static bool IsWeb(string target) => target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <returns>True when the menu should close.</returns>
    public static bool Run(PluginInfo plugin, PluginVerb verb, string value)
    {
        switch (verb)
        {
            case PluginVerb.Copy or PluginVerb.Paste:
                return ClipboardService.Copy(value);
            case PluginVerb.Open:
                return Open(value);
            case PluginVerb.Action:
                RunAction?.Invoke(plugin, value);
                return true;
        }
        return false;
    }

    /// <summary>Web addresses open in the browser, folders in Files, files with their app. Checked again here.</summary>
    public static bool Open(string target)
    {
        if (!PluginProtocol.IsSafeOpenTarget(target)) return false;
        if (IsWeb(target)) return ShellService.Open(target);
        if (Directory.Exists(target)) { FilesLauncher.Open(target); return true; }
        if (File.Exists(target)) return ShellService.Open(target);
        Log.Warn($"Plugin result: {target} doesn't exist");
        return false;
    }

    /// <summary>A rounded square in the plugin's colour (#RGB, #RRGGBB or #RRGGBBAA; user data, not a theme colour).</summary>
    public static ImageSource? Swatch(string hex)
    {
        string h = hex[1..];
        if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
        byte P(int i) => Convert.ToByte(h.Substring(i, 2), 16);
        byte a = h.Length == 8 ? P(6) : (byte)255;
        var fill = new SolidColorBrush(Color.FromArgb(a, P(0), P(2), P(4)));
        fill.Freeze();
        // The theme's line colour at the time, so white and black swatches still show.
        var edge = System.Windows.Application.Current?.TryFindResource("LineBrush") is Brush line ? new Pen(line, 1) : null;
        edge?.Freeze();
        var image = new DrawingImage(new GeometryDrawing(fill, edge, new RectangleGeometry(new System.Windows.Rect(0.5, 0.5, 23, 23), 6, 6)));
        image.Freeze();
        return image;
    }
}
