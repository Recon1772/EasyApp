using EasyApp.Plugins;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>
/// An outside plugin's widget card: a title, an optional big value and up to four lines. The plugin is asked
/// once each time the menu opens (on a worker, with its time limit) and never polled. Until the reply arrives,
/// or when the plugin fails, the card stays hidden.
/// </summary>
public sealed class PluginWidget : Widget
{
    private CancellationTokenSource? _cts;
    private string _title, _value = "";
    private IReadOnlyList<string> _lines = Array.Empty<string>();

    public PluginWidget(PluginInfo plugin)
    {
        Plugin = plugin;
        _title = plugin.Widget?.Title ?? plugin.Name;
        IsAvailable = false;
    }

    public PluginInfo Plugin { get; }

    public override string Id => "plugin." + Plugin.Id;
    public override string CardName => _title;

    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Value { get => _value; private set { if (Set(ref _value, value)) OnPropertyChanged(nameof(HasValue)); } }
    public bool HasValue => _value.Length > 0;
    public IReadOnlyList<string> Lines { get => _lines; private set => Set(ref _lines, value); }

    public override async void Open()
    {
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var data = await Task.Run(() => PluginHost.WidgetAsync(Plugin, cts.Token));
            if (cts != _cts || cts.IsCancellationRequested) return;
            if (data == null) { IsAvailable = false; return; }
            Title = data.Title.ToUpperInvariant();
            Value = data.Value;
            Lines = data.Lines;
            IsAvailable = true;
        }
        catch (Exception ex) { Log.Error($"Plugin widget {Plugin.Id}", ex); IsAvailable = false; }
    }

    public override void Close()
    {
        _cts?.Cancel();
        _cts = null;
    }
}
