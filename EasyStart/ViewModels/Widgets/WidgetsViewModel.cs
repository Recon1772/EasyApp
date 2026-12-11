using System.Collections.ObjectModel;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>
/// One card in the widgets row. <see cref="Open"/> runs when the menu opens and <see cref="Close"/> when it
/// hides; a widget does no work at all between Close and the next Open (no timers, no event handlers).
/// </summary>
public abstract class Widget : ObservableObject
{
    private bool _available = true;

    public abstract string Id { get; }

    /// <summary>Short card name read by screen readers (the Settings names are longer and explain more).</summary>
    public virtual string CardName => Id switch
    {
        WidgetLayout.Calendar => "Calendar",
        WidgetLayout.Media => "Media",
        WidgetLayout.Weather => "Weather",
        WidgetLayout.System => "System use",
        WidgetLayout.FocusTimer => "Focus timer",
        WidgetLayout.DotClock => "Clock",
        _ => Id,
    };

    /// <summary>False hides the card for now (for example, nothing is playing).</summary>
    public bool IsAvailable
    {
        get => _available;
        protected set { if (Set(ref _available, value)) AvailabilityChanged?.Invoke(); }
    }

    public event Action? AvailabilityChanged;

    public virtual void Open() { }
    public virtual void Close() { }
}

/// <summary>The widgets row: which widgets are on (Settings order) and which of those show right now.</summary>
public sealed class WidgetsViewModel : ObservableObject
{
    private readonly Dictionary<string, Widget> _all;
    private List<Widget> _active = new();
    private bool _open;

    public WidgetsViewModel()
    {
        Calendar = new CalendarWidget();
        Media = new MediaWidget();
        Weather = new WeatherWidget();
        _all = new Widget[] { Calendar, Media, Weather, new SystemWidget(), new FocusTimerWidget(), new DotClockWidget() }.ToDictionary(w => w.Id);
        foreach (var w in _all.Values) w.AvailabilityChanged += RebuildShown;
        Apply();
    }

    public CalendarWidget Calendar { get; }
    public MediaWidget Media { get; }
    public WeatherWidget Weather { get; }

    /// <summary>Cards on screen, in order. Bound to the row.</summary>
    public ObservableCollection<Widget> Shown { get; } = new();

    /// <summary>The row is on and has at least one widget switched on. The window is taller while this is true.</summary>
    public bool RowEnabled => _active.Count > 0;

    /// <summary>Re-reads the row settings (startup, Settings saved, palette toggle).</summary>
    public void Apply()
    {
        var c = ConfigService.Current;
        var next = c.ShowWidgets && !SafeMode.IsOn
            ? c.Widgets.Where(w => w.Visible && _all.ContainsKey(w.Id) && !_failed.Contains(w.Id)).Select(w => _all[w.Id])
                .Concat(PluginWidgets().Where(w => !_failed.Contains(w.Id))).ToList()
            : new List<Widget>();
        if (_open)
        {
            foreach (var w in _active.Except(next)) Run(w, w.Close);
            foreach (var w in next.Except(_active)) Run(w, w.Open);
            next.RemoveAll(w => _failed.Contains(w.Id));
        }
        _active = next;
        RebuildShown();
        OnPropertyChanged(nameof(RowEnabled));
    }

    // Outside plugins' widgets come after the built-in ones, while their plugin is on (Settings > Plugins).
    private readonly Dictionary<string, PluginWidget> _plugins = new();

    private List<Widget> PluginWidgets()
    {
        var list = new List<Widget>();
        foreach (var p in EasyApp.Plugins.PluginHost.EnabledFor(EasyApp.Plugins.PluginApps.Start).Where(p => p.Widget != null))
        {
            if (!_plugins.TryGetValue(p.Id, out var w) || w.Plugin != p)
            {
                _plugins[p.Id] = w = new PluginWidget(p);
                w.AvailabilityChanged += RebuildShown;
            }
            list.Add(w);
        }
        return list;
    }

    public void Open()
    {
        _open = true;
        foreach (var w in _active.ToList()) Run(w, w.Open);
        if (_active.RemoveAll(w => _failed.Contains(w.Id)) > 0) { RebuildShown(); OnPropertyChanged(nameof(RowEnabled)); }
    }

    public void Close()
    {
        _open = false;
        foreach (var w in _active) Run(w, w.Close);
    }

    // Widgets that threw: hidden until EasyStart restarts, so one broken widget can't break the menu.
    private readonly HashSet<string> _failed = new();

    private void Run(Widget w, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Log.Error($"Widget '{w.Id}' failed and is hidden until EasyStart restarts", ex);
            _failed.Add(w.Id);
            try { w.Close(); } catch { }
        }
    }

    private void RebuildShown()
    {
        var want = _active.Where(w => w.IsAvailable).ToList();
        if (want.SequenceEqual(Shown)) return; // keep the cards (and their templates) when nothing changed
        Shown.Clear();
        foreach (var w in want) Shown.Add(w);
    }
}
