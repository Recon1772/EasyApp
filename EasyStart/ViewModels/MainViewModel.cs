using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EasyStart.Interop;
using EasyStart.Search;
using EasyStart.Services;

namespace EasyStart.ViewModels;

public enum ViewMode { Home, AllApps, Search, Clipboard, Commands }

public sealed class MainViewModel : ObservableObject
{
    private readonly DispatcherTimer _clock;
    private readonly DispatcherTimer _notesSave;
    private string _query = "";
    private ViewMode _mode = ViewMode.Home;
    private int _selectedIndex, _clipIndex;
    private string _clockText = "", _dateText = "", _greeting = "", _batteryText = "", _ramText = "";
    private bool _batteryLow, _hasBattery;
    private string _notes = "";
    private string _firstName = Environment.UserName;
    private int _tick;

    public ObservableCollection<PinTile> Pinned { get; } = new();
    public ObservableCollection<object> AllAppsItems { get; } = new();
    public ObservableCollection<LetterItem> Letters { get; } = new();
    public ObservableCollection<LaunchItem> Results { get; } = new();
    public ObservableCollection<FolderItem> Folders { get; } = new();
    public ObservableCollection<RecentItem> Recent { get; } = new();
    public ObservableCollection<ShortcutGroup> ShortcutGroups { get; } = new();
    public ObservableCollection<ShortcutItem> PowerItems { get; } = new();
    public ObservableCollection<ClipItem> Clips { get; } = new();
    public QuickTogglesViewModel Quick { get; } = new();
    public WidgetsViewModel Widgets { get; } = new();

    public MainViewModel()
    {
        _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateClock();
        _notesSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _notesSave.Tick += (_, _) => { _notesSave.Stop(); SaveNotes(); };

        try { if (File.Exists(ConfigService.NotesPath)) _notes = File.ReadAllText(ConfigService.NotesPath); }
        catch (Exception ex) { Log.Warn($"Reading notes failed: {ex.Message}"); }

        Task.Run(SystemInfoService.FirstName).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) Application.Current.Dispatcher.BeginInvoke(() => { _firstName = t.Result; UpdateClock(); });
        }, TaskScheduler.Default);

        AppIndexService.IndexChanged += OnIndexChanged;
        ClipboardService.Changed += () => { if (IsClipboard) RebuildClips(); };
        UpdateService.Changed += RefreshUpdate;
        RefreshUpdate();
        RebuildShortcuts();
        RebuildFolders();
        UpdateClock();
        UpdateSystemInfo();
    }

    // ---- Bindable state ---------------------------------------------------------------

    public string Query
    {
        get => _query;
        set
        {
            if (Set(ref _query, value ?? ""))
            {
                OnPropertyChanged(nameof(HasQuery));
                ScheduleSearch();
            }
        }
    }

    public bool HasQuery => _query.Length > 0;

    public ViewMode Mode
    {
        get => _mode;
        set
        {
            if (Set(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsHome));
                OnPropertyChanged(nameof(IsAllApps));
                OnPropertyChanged(nameof(IsSearch));
                OnPropertyChanged(nameof(IsClipboard));
                OnPropertyChanged(nameof(IsCommands));
                OnPropertyChanged(nameof(ShowResults));
                OnPropertyChanged(nameof(Placeholder));
            }
        }
    }

    public bool IsCommands => _mode == ViewMode.Commands;
    /// <summary>The results list serves both search and the command palette.</summary>
    public bool ShowResults => _mode is ViewMode.Search or ViewMode.Commands;
    public string Placeholder => IsCommands ? "Type a command" : "Search apps, settings and commands";

    public bool IsHome => _mode == ViewMode.Home;
    public bool IsAllApps => _mode == ViewMode.AllApps;
    public bool IsSearch => _mode == ViewMode.Search;
    public bool IsClipboard => _mode == ViewMode.Clipboard;

    public int SelectedIndex { get => _selectedIndex; set => Set(ref _selectedIndex, value); }

    /// <summary>Compact mode caps the grid at 4 columns.</summary>
    public int GridColumns => _compact ? Math.Min(4, ConfigService.Current.GridColumns) : ConfigService.Current.GridColumns;

    private bool _compact;
    private string _pinsSize = "m";

    /// <summary>Name of the active profile, on the pill in the top bar.</summary>
    public string ProfileName => ProfileService.Active(ConfigService.Current).Name.ToUpperInvariant();
    public void RefreshProfile() => OnPropertyChanged(nameof(ProfileName));

    /// <summary>Set by the window (layout editor): compact mode, and the pinned section's size.</summary>
    public bool IsCompact { get => _compact; set { if (Set(ref _compact, value)) RaiseTileSize(); } }
    public string PinsSize { get => _pinsSize; set { if (Set(ref _pinsSize, value)) RaiseTileSize(); } }
    public double TileHeight => MenuLayout.TileSize(_compact ? "s" : _pinsSize).Tile;
    public double TileIconSize => MenuLayout.TileSize(_compact ? "s" : _pinsSize).Icon;

    private void RaiseTileSize()
    {
        OnPropertyChanged(nameof(GridColumns));
        OnPropertyChanged(nameof(TileHeight));
        OnPropertyChanged(nameof(TileIconSize));
    }

    public string ClockText { get => _clockText; private set => Set(ref _clockText, value); }
    public string DateText { get => _dateText; private set => Set(ref _dateText, value); }
    public string Greeting { get => _greeting; private set => Set(ref _greeting, value); }
    public string BatteryText { get => _batteryText; private set => Set(ref _batteryText, value); }
    public string RamText { get => _ramText; private set => Set(ref _ramText, value); }
    public bool BatteryLow { get => _batteryLow; private set => Set(ref _batteryLow, value); }
    public bool HasBattery { get => _hasBattery; private set => Set(ref _hasBattery, value); }

    public string Notes
    {
        get => _notes;
        set
        {
            if (Set(ref _notes, value ?? ""))
            {
                _notesSave.Stop();
                _notesSave.Start();
            }
        }
    }

    // ---- Lifecycle --------------------------------------------------------------------

    private bool _open;

    public void OnOpening()
    {
        _open = true;
        Query = "";
        Mode = ViewMode.Home;
        UpdateClock();
        _clock.Start();
        // Everything else refreshes right after the first frame, so the menu appears at once; it still
        // shows the values from last time for that frame, while the opening zoom has barely started.
        Application.Current.Dispatcher.BeginInvoke(RefreshAfterOpen, DispatcherPriority.Background);
    }

    private void RefreshAfterOpen()
    {
        if (!_open) return; // closed again before the first frame
        // Each part on its own, so one that fails is logged and the rest still refresh.
        Try("system info", UpdateSystemInfo);
        Try("recent files", () => _ = RefreshRecentAsync());
        Try("quick toggles", Quick.Refresh);
        Try("wallpaper accent", ThemeService.RefreshWallpaperAccent); // a slideshow may have moved on
        Try("widgets", Widgets.Open);
        Try("update check", () => { RefreshUpdate(); UpdateService.CheckIfDue(); });
        Try("window list", () => { if (SearchPlugins.Get(WindowSwitcherPlugin.PluginId) is { } w && SearchPlugins.IsEnabled(w)) WindowSwitcherPlugin.Refresh(); });
    }

    private static void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"Refreshing {what} failed", ex); }
    }

    // ---- Update check (opt-in) -------------------------------------------------------------

    private ReleaseInfo? _update;

    /// <summary>A newer release to show next to the settings button, or null.</summary>
    public ReleaseInfo? Update { get => _update; private set { if (Set(ref _update, value)) OnPropertyChanged(nameof(HasUpdate)); } }
    public bool HasUpdate => _update != null;

    private void RefreshUpdate() => Update = UpdateService.Available;

    public void OnClosing()
    {
        _open = false;
        CancelSlowSearch();
        _clock.Stop();
        Widgets.Close();
        Quick.CloseMixer(); // lets go of the apps' audio sessions
        if (_notesSave.IsEnabled) { _notesSave.Stop(); SaveNotes(); }
    }

    private bool _notesSaveFailed; // tells the user once per run of failed saves

    /// <summary>Saves notes in one step (the previous version is kept as notes.txt.bak). A failed save leaves the old file and tells the user.</summary>
    public void SaveNotes()
    {
        try
        {
            AtomicFile.WriteAllText(ConfigService.NotesPath, _notes, ConfigService.NotesPath + ".bak");
            _notesSaveFailed = false;
        }
        catch (Exception ex)
        {
            Log.Error("Saving notes failed", ex);
            if (_notesSaveFailed) return;
            _notesSaveFailed = true;
            App.Current?.Notify("NOTES NOT SAVED", $"Your last changes to Notes could not be saved ({ex.Message}). The previous version is still on disk. Details are in the log.");
        }
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        bool twelve = culture.DateTimeFormat.ShortTimePattern.Contains('h');
        ClockText = now.ToString(twelve ? "h:mm" : "HH:mm", culture);
        DateText = now.ToString("ddd dd MMM", culture).ToUpper(culture);
        string part = now.Hour switch { < 5 => "Good night", < 12 => "Good morning", < 17 => "Good afternoon", < 22 => "Good evening", _ => "Good night" };
        Greeting = $"{part}, {_firstName}";
        if (++_tick % 3 == 0) UpdateSystemInfo();
    }

    private void UpdateSystemInfo()
    {
        var (pct, charging) = SystemInfoService.Battery();
        HasBattery = pct.HasValue;
        BatteryText = pct.HasValue ? $"{pct}%{(charging ? "+" : "")}" : "AC";
        BatteryLow = pct is < 20 && !charging;
        RamText = $"{SystemInfoService.RamPercent()}%";
    }

    public async Task RefreshRecentAsync()
    {
        var items = await CatalogService.RecentFilesAsync(8);
        Recent.Clear();
        foreach (var i in items) Recent.Add(i);
    }

    // ---- Apps / pins ------------------------------------------------------------------

    private void OnIndexChanged()
    {
        RebuildPins();
        RebuildAllApps();
        if (IsSearch) UpdateSearch();
    }

    private static readonly string[] DefaultPins =
    {
        "File Explorer", "Microsoft Edge", "Google Chrome", "Firefox", "Settings", "Terminal", "Notepad",
        "Calculator", "Paint", "Photos", "Visual Studio Code", "Word", "Excel", "Outlook", "Spotify", "Microsoft Store",
    };

    // All tiles of every group, in saved order; Pinned shows the current group's share of them.
    private readonly List<PinTile> _tiles = new();
    // App pins whose app is missing right now (e.g. on an unplugged drive): kept and saved, not shown.
    private readonly List<PinEntry> _missingPins = new();
    private int _page;

    public ObservableCollection<PageDot> PageDots { get; } = new();

    public IReadOnlyList<PinGroup> Groups => ConfigService.Current.PinGroups;
    public int PageIndex => _page;
    public PinGroup CurrentGroup => Groups[Math.Clamp(_page, 0, Groups.Count - 1)];
    public string PageTitle => CurrentGroup.Name.ToUpperInvariant();
    public bool HasPages => Groups.Count > 1;

    public void RebuildPins()
    {
        var cfg = ConfigService.Current;
        if (cfg.Pins == null)
        {
            // First run: pin common apps that are actually installed.
            var apps = DefaultPins.Select(AppIndexService.FindByName).Where(a => a != null).Select(a => a!).Take(12).ToList();
            if (apps.Count == 0) apps = AppIndexService.Apps.Take(12).ToList();
            cfg.Pins = apps.Select(a => new PinEntry { Name = a.Name, Target = a.Target, Group = cfg.PinGroups[0].Id }).ToList();
            ConfigService.Save();
        }

        _tiles.Clear();
        _missingPins.Clear();
        foreach (var p in cfg.Pins)
        {
            if (p.Kind == PinLayout.Workspace)
            {
                // Renamed or deleted in the workspace editor since: follow it.
                if (WorkspaceService.Find(p.Target) is { } ws) _tiles.Add(new PinTile { Entry = p, Name = p.Name = ws.Name, Keywords = ws.Name });
                continue;
            }
            if (p.Kind != PinLayout.App) { _tiles.Add(new PinTile { Entry = p, Name = p.Name, Keywords = p.Target }); continue; }
            // Missing shortcut? Fall back to name match; if still nothing, keep it hidden (never crash).
            var app = AppIndexService.Find(p.Target) ?? AppIndexService.FindByName(p.Name);
            if (app == null) _missingPins.Add(p);
            else if (!_tiles.Any(t => t.App == app)) _tiles.Add(new PinTile { Entry = p, App = app, Name = app.Name, Keywords = app.Keywords });
        }
        ShowPage(_page);
    }

    /// <summary>Shows group <paramref name="index"/> (clamped) in the grid and updates the page dots.</summary>
    public void ShowPage(int index)
    {
        _page = Math.Clamp(index, 0, Groups.Count - 1);
        string id = CurrentGroup.Id;
        Pinned.Clear();
        foreach (var t in _tiles.Where(t => t.Entry.Group == id)) Pinned.Add(t);
        PageDots.Clear();
        for (int i = 0; i < Groups.Count; i++) PageDots.Add(new PageDot { Index = i, Name = Groups[i].Name, IsCurrent = i == _page });
        OnPropertyChanged(nameof(PageIndex));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(HasPages));
        foreach (var t in Pinned) ApplyPackIcon(t);
        UpdateGroupIcon();
    }

    /// <summary>Next/previous page, wrapping round.</summary>
    public void StepPage(int delta)
    {
        if (Groups.Count > 1) ShowPage((_page + delta + Groups.Count) % Groups.Count);
    }

    public bool IsPinned(AppEntry app) => _tiles.Any(t => t.App == app);

    /// <summary>Pins an app at the end of the page being shown.</summary>
    public void Pin(AppEntry app)
    {
        if (IsPinned(app)) return;
        AddTile(new PinTile { Entry = new PinEntry { Name = app.Name, Target = app.Target, Kind = PinLayout.App }, App = app, Name = app.Name, Keywords = app.Keywords });
    }

    public void Unpin(AppEntry app)
    {
        if (_tiles.FirstOrDefault(t => t.App == app) is { } t) Unpin(t);
    }

    public void Unpin(PinTile tile)
    {
        if (_tiles.Remove(tile)) { SavePins(); ShowPage(_page); }
    }

    /// <summary>False when the folder is already pinned.</summary>
    public bool PinFolder(string path)
    {
        if (_tiles.Any(t => t.IsFolder && string.Equals(t.Target, path, StringComparison.OrdinalIgnoreCase))) return false;
        string name = PinLayout.FolderName(path);
        AddTile(new PinTile { Entry = new PinEntry { Name = name, Target = path, Kind = PinLayout.Folder }, Name = name, Keywords = path });
        return true;
    }

    public bool IsWorkspacePinned(string id) => _tiles.Any(t => t.IsWorkspace && t.Target == id);

    /// <summary>Pins a workspace at the end of the page being shown (once).</summary>
    public void PinWorkspace(Workspace w)
    {
        if (IsWorkspacePinned(w.Id)) return;
        AddTile(new PinTile { Entry = new PinEntry { Name = w.Name, Target = w.Id, Kind = PinLayout.Workspace }, Name = w.Name, Keywords = w.Name });
    }

    /// <summary>Pins a web address; null when it is not a valid http(s) address.</summary>
    public string? PinUrl(string address, string? name)
    {
        if (PinLayout.NormalizeUrl(address) is not { } url) return null;
        string n = string.IsNullOrWhiteSpace(name) ? PinLayout.UrlName(url) : name.Trim();
        AddTile(new PinTile { Entry = new PinEntry { Name = n, Target = url, Kind = PinLayout.Url }, Name = n, Keywords = url });
        return url;
    }

    private void AddTile(PinTile tile)
    {
        tile.Entry.Group = CurrentGroup.Id;
        _tiles.Add(tile);
        SavePins();
        ShowPage(_page);
    }

    /// <summary>Drag onto another tile: takes the target's place (and its group).</summary>
    public void MovePin(PinTile source, PinTile target)
    {
        int from = _tiles.IndexOf(source), to = _tiles.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        _tiles.RemoveAt(from);
        source.Entry.Group = target.Entry.Group;
        _tiles.Insert(to, source);
        SavePins();
        ShowPage(_page);
    }

    /// <summary>Keyboard reorder: swaps places with the previous (-1) or next (+1) tile of its group. False at either end.</summary>
    public bool MovePinBy(PinTile tile, int delta)
    {
        var same = _tiles.Where(t => t.Entry.Group == tile.Entry.Group).ToList();
        int i = same.IndexOf(tile), j = i + delta;
        if (i < 0 || j < 0 || j >= same.Count) return false;
        MovePin(tile, same[j]);
        return true;
    }

    /// <summary>Moves a tile to the end of another group (drop on a page dot, or the "Move to" menu).</summary>
    public void MoveToGroup(PinTile tile, int groupIndex)
    {
        if (groupIndex < 0 || groupIndex >= Groups.Count || tile.Entry.Group == Groups[groupIndex].Id || !_tiles.Remove(tile)) return;
        tile.Entry.Group = Groups[groupIndex].Id;
        _tiles.Add(tile);
        SavePins();
        ShowPage(_page);
    }

    /// <summary>Adds a group after the last one and shows it.</summary>
    public void AddGroup(string name)
    {
        ConfigService.Current.PinGroups.Add(new PinGroup { Id = PinLayout.NewGroupId(), Name = CleanGroupName(name) });
        ConfigService.Save();
        ShowPage(Groups.Count - 1);
    }

    public void RenameGroup(int index, string name)
    {
        if (index < 0 || index >= Groups.Count) return;
        Groups[index].Name = CleanGroupName(name);
        ConfigService.Save();
        ShowPage(_page);
    }

    /// <summary>Deletes a group; its pins move to the first remaining group. The last group can't be deleted.</summary>
    public void DeleteGroup(int index)
    {
        var groups = ConfigService.Current.PinGroups;
        if (groups.Count < 2 || index < 0 || index >= groups.Count) return;
        string gone = groups[index].Id;
        groups.RemoveAt(index);
        string into = groups[0].Id;
        foreach (var p in _tiles.Select(t => t.Entry).Concat(_missingPins).Where(p => p.Group == gone)) p.Group = into;
        SavePins();
        ShowPage(Math.Min(_page, groups.Count - 1));
    }

    public int PinCount(int groupIndex) =>
        groupIndex >= 0 && groupIndex < Groups.Count ? _tiles.Count(t => t.Entry.Group == Groups[groupIndex].Id) : 0;

    private static string CleanGroupName(string name) =>
        string.IsNullOrWhiteSpace(name) ? PinLayout.DefaultGroupName : name.Trim()[..Math.Min(name.Trim().Length, 40)];

    private void SavePins()
    {
        // Saved group by group, so the file reads in page order; missing apps keep their place at the end.
        var order = Groups.Select(g => g.Id).ToList();
        ConfigService.Current.Pins = _tiles.Select(t => t.Entry).OrderBy(p => order.IndexOf(p.Group!)).Concat(_missingPins).ToList();
        if (ConfigService.Save()) { _pinsSaveFailed = false; return; }
        if (_pinsSaveFailed) return; // one notice until a save works again
        _pinsSaveFailed = true;
        App.Current?.Notify("PINS NOT SAVED", "Your pin changes could not be saved, so they will be lost when EasyStart restarts. Details are in the log.");
    }

    private bool _pinsSaveFailed;

    public void RebuildAllApps()
    {
        AllAppsItems.Clear();
        Letters.Clear();
        var groups = AppIndexService.Apps.GroupBy(a => a.Letter).ToDictionary(g => g.Key, g => g.ToList());
        foreach (char c in "#ABCDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            bool has = groups.TryGetValue(c, out var list);
            Letters.Add(new LetterItem { Letter = c.ToString(), Enabled = has });
            if (!has) continue;
            AllAppsItems.Add(new LetterHeader { Letter = c.ToString() });
            foreach (var a in list!) AllAppsItems.Add(a);
        }
    }

    public void RefreshIcons()
    {
        foreach (var a in AppIndexService.Apps) a.RefreshIcon();
        foreach (var t in _tiles) t.RefreshIcon();
    }

    // ---- Folders / shortcuts ------------------------------------------------------------

    public void RebuildFolders()
    {
        Folders.Clear();
        string? downloads = NativeMethods.KnownFolder(NativeMethods.FOLDERID_Downloads);
        AddFolder("Downloads", downloads, "", false);
        AddFolder("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "", false);
        AddFolder("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "", false);
        foreach (var f in ConfigService.Current.PinnedFolders)
            AddFolder(Path.GetFileName(f.TrimEnd('\\')) is { Length: > 0 } n ? n : f, f, "", true);
    }

    private void AddFolder(string name, string? path, string glyph, bool user)
    {
        if (string.IsNullOrEmpty(path)) return;
        var item = new FolderItem { Name = name, Path = path, Glyph = glyph, IsUser = user };
        Folders.Add(item);
        ApplyPackIcon(item);
    }

    // ---- Icon packs ----------------------------------------------------------------------

    private ImageSource? _groupIcon;
    /// <summary>The icon pack's icon for the group shown, next to its name (groups have no icon otherwise).</summary>
    public ImageSource? GroupIcon { get => _groupIcon; private set { if (Set(ref _groupIcon, value)) OnPropertyChanged(nameof(HasGroupIcon)); } }
    public bool HasGroupIcon => _groupIcon != null;

    /// <summary>Gives the shown tiles, the folder chips and the current group their pack icon (or back their original).</summary>
    public void ApplyPackIcons()
    {
        foreach (var t in Pinned) ApplyPackIcon(t);
        foreach (var f in Folders) ApplyPackIcon(f);
        UpdateGroupIcon();
    }

    private static string? PackIconId(string key, Func<string?> auto)
    {
        var c = ConfigService.Current;
        return c.IconPack.Length == 0 ? null : IconPackService.Resolve(c.IconOverrides, c.IconPackAll, key, auto);
    }

    private static void ApplyPackIcon(PinTile t)
    {
        string? id = PackIconId(IconPackService.PinKey(t.Entry), () =>
            t.IsFolder ? IconPackService.MatchFolder(t.Target) : t.App is { } app ? IconPackService.MatchApp(t.Name, app.Target) : null);
        if (id == null) { t.PackIcon = null; return; }
        IconPackService.Load(ConfigService.Current.IconPack, id, img => t.PackIcon = img);
    }

    private static void ApplyPackIcon(FolderItem f)
    {
        string? id = PackIconId(IconPackService.FolderKey(f.Path), () => IconPackService.MatchFolder(f.Path));
        if (id == null) { f.PackIcon = null; return; }
        IconPackService.Load(ConfigService.Current.IconPack, id, img => f.PackIcon = img);
    }

    private void UpdateGroupIcon()
    {
        if (Groups.Count == 0) return;
        var g = CurrentGroup;
        string? id = PackIconId(IconPackService.GroupKey(g), () => IconPackService.MatchGroup(g.Name));
        if (id == null) { GroupIcon = null; return; }
        IconPackService.Load(ConfigService.Current.IconPack, id, img => { if (CurrentGroup == g) GroupIcon = img; });
    }

    public void AddUserFolder(string path)
    {
        var list = ConfigService.Current.PinnedFolders;
        if (list.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        list.Add(path);
        ConfigService.Save();
        RebuildFolders();
    }

    public void RemoveUserFolder(FolderItem f)
    {
        ConfigService.Current.PinnedFolders.RemoveAll(p => string.Equals(p, f.Path, StringComparison.OrdinalIgnoreCase));
        ConfigService.Save();
        RebuildFolders();
    }

    public void RebuildShortcuts()
    {
        var hidden = new HashSet<string>(ConfigService.Current.HiddenShortcuts, StringComparer.OrdinalIgnoreCase);
        var ordered = CatalogService.Ordered(ConfigService.Current.ShortcutOrder);
        ShortcutGroups.Clear();
        PowerItems.Clear();
        foreach (var g in new[] { "System", "Tools" })
        {
            var items = ordered.Where(s => s.Group == g && !hidden.Contains(s.Id)).ToList();
            if (items.Count > 0) ShortcutGroups.Add(new ShortcutGroup { Title = g.ToUpperInvariant(), Items = items });
        }
        foreach (var p in ordered.Where(s => s.IsPower && !hidden.Contains(s.Id))) PowerItems.Add(p);
    }

    public void ApplySettings()
    {
        OnPropertyChanged(nameof(GridColumns));
        IconPackService.ClearCache(); // the pack may be another one, or re-exported in the same folder
        if (AppIndexService.Apps.Count > 0) RebuildPins(); // pins may have been imported
        RebuildFolders();
        RebuildShortcuts();
        RefreshIcons();
        ApplyPackIcons();
        Widgets.Apply();
    }

    // ---- Search -------------------------------------------------------------------------

    public void RefreshSearch() => UpdateSearch();

    // Typing: the search runs just after the frame that shows the typed letter, so a long results list never
    // holds the letter back, and keys typed faster than the list can redraw share one search.
    private bool _searchQueued;
    private long _keyAt;

    private void ScheduleSearch()
    {
        if (_query.Length == 0) { _searchQueued = false; UpdateSearch(); return; } // clearing is instant
        if (_searchQueued) return;
        _searchQueued = true;
        _keyAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Application.Current.Dispatcher.BeginInvoke(FlushSearch, DispatcherPriority.Input);
    }

    /// <summary>Runs a search still waiting for the next frame now (before Enter, arrows or a command reads the results).</summary>
    public void FlushSearch()
    {
        if (!_searchQueued) return;
        _searchQueued = false;
        UpdateSearch();
    }

    // Two passes per query: the instant pass (apps, shortcuts, clips and fast plugins) runs on every
    // key press; slow plugins (the Windows Search index) run on a worker after a short pause in
    // typing. Each new key press cancels the slow pass, and late answers for an old query are dropped.
    private const int SlowDelayMs = 150;
    private DispatcherTimer? _slowTimer;
    private CancellationTokenSource? _slowCts;
    private List<SearchHit> _instantHits = new();
    private List<ISearchPlugin> _slowPlugins = new();
    private string _slowText = "";
    private bool _prefixed;

    private void UpdateSearch()
    {
        string q = _query.Trim();
        CancelSlowSearch();
        if (IsClipboard) { RebuildClips(); return; } // in the Clipboard view, typing filters the list
        if (IsCommands) { RebuildCommands(); return; }
        if (q.Length == 0)
        {
            Results.Clear();
            if (IsSearch) Mode = ViewMode.Home;
            return;
        }
        Mode = ViewMode.Search;
        LogKeyTime(q, _keyAt);

        var (plugins, text, prefixed) = SearchPlugins.Resolve(q);
        var hits = new List<SearchHit>();
        if (!prefixed)
        {
            foreach (var i in AppIndexService.Apps.Cast<LaunchItem>().Concat(CatalogService.Shortcuts).Concat(ClipItems(q).Take(5)))
                hits.Add(new SearchHit(i, SearchRanker.Score(i.Name, i.Keywords, q)));
            if (SearchAliases.Hit(q) is { } alias) hits.Add(alias);
        }
        foreach (var p in plugins.Where(p => !p.IsSlow)) hits.AddRange(QueryPlugin(p, text, prefixed, CancellationToken.None));

        _instantHits = hits;
        _prefixed = prefixed;
        SetResults(SearchRanker.Rank(hits, prefixed, SearchHistory.Of), keepSelection: false);

        _slowPlugins = plugins.Where(p => p.IsSlow).ToList();
        if (_slowPlugins.Count > 0)
        {
            _slowText = text;
            _slowTimer ??= CreateSlowTimer();
            _slowTimer.Start();
        }
    }

    /// <summary>Logs how long one key press took until the results were drawn (slow ones only, or all with EASYSTART_PERF=1).</summary>
    private static void LogKeyTime(string q, long keyAt)
    {
        long start = keyAt != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(keyAt).TotalSeconds < 1 ? keyAt : System.Diagnostics.Stopwatch.GetTimestamp();
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (ms > 50 || Log.Verbose) Log.Info($"Search key ({q.Length} chars): drawn in {ms:N0} ms");
        }, DispatcherPriority.Loaded); // runs right after the layout-and-render pass that shows the new results
    }

    private DispatcherTimer CreateSlowTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SlowDelayMs) };
        t.Tick += (_, _) => { t.Stop(); RunSlowSearch(); };
        return t;
    }

    private void RunSlowSearch()
    {
        var cts = _slowCts = new CancellationTokenSource();
        var plugins = _slowPlugins;
        string text = _slowText;
        bool prefixed = _prefixed;
        // In parallel, so one plugin waiting out its time limit doesn't hold back the others' results.
        Task.Run(() => plugins.AsParallel().AsOrdered().WithCancellation(cts.Token).SelectMany(p => QueryPlugin(p, text, prefixed, cts.Token)).ToList(), cts.Token)
            .ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully || cts != _slowCts || cts.IsCancellationRequested || !IsSearch) return;
                SetResults(SearchRanker.Rank(_instantHits.Concat(t.Result), prefixed, SearchHistory.Of), keepSelection: true);
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void CancelSlowSearch()
    {
        _slowTimer?.Stop();
        _slowCts?.Cancel();
        _slowCts = null;
    }

    /// <summary>Runs one plugin; a failing plugin logs and gives no results instead of breaking search.</summary>
    private static List<SearchHit> QueryPlugin(ISearchPlugin p, string text, bool prefixed, CancellationToken ct)
    {
        try { return p.Query(text, prefixed, ct).ToList(); }
        catch (OperationCanceledException) { return new(); }
        catch (Exception ex)
        {
            Log.Warn($"Search plugin {p.Id} failed: {ex.Message}");
            return new();
        }
    }

    /// <summary>Replaces the results. With keepSelection the selected item stays selected, so late results never move it.</summary>
    private void SetResults(List<LaunchItem> items, bool keepSelection)
    {
        var keep = keepSelection ? SelectedResult : null;
        Results.Clear();
        foreach (var r in items) Results.Add(r);
        int i = keep != null ? Results.IndexOf(keep) : -1;
        SelectedIndex = i >= 0 ? i : FirstSelectable(0, 1);
    }

    /// <summary>The first non-notice index from <paramref name="start"/> in direction <paramref name="step"/>, or -1.</summary>
    private int FirstSelectable(int start, int step)
    {
        for (int i = start; i >= 0 && i < Results.Count; i += step)
            if (!Results[i].IsNotice) return i;
        return -1;
    }

    // ---- Command palette ---------------------------------------------------------------

    public void ShowCommands()
    {
        Query = "";
        Mode = ViewMode.Commands;
        RebuildCommands();
    }

    /// <summary>Recently used first when the box is empty; fuzzy matches otherwise.</summary>
    private void RebuildCommands()
    {
        Results.Clear();
        foreach (var c in CommandService.Search(_query)) Results.Add(new CommandItem { Command = c, Name = c.Title, Keywords = c.Keywords });
        SelectedIndex = Results.Count > 0 ? 0 : -1;
    }

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0) return;
        int target = Math.Clamp(SelectedIndex + delta, 0, Results.Count - 1);
        int step = delta >= 0 ? 1 : -1;
        int i = FirstSelectable(target, step);
        if (i < 0) i = FirstSelectable(target, -step); // only notices past this point: stay on the nearest real result
        if (i >= 0) SelectedIndex = i;
    }

    // ---- Clipboard history ---------------------------------------------------------------

    public int ClipIndex { get => _clipIndex; set => Set(ref _clipIndex, value); }

    public ClipItem? SelectedClip => _clipIndex >= 0 && _clipIndex < Clips.Count ? Clips[_clipIndex] : null;

    public bool HasClips => ClipboardService.Store.Entries.Count > 0;

    public void ShowClipboard()
    {
        Query = "";
        Mode = ViewMode.Clipboard;
        RebuildClips();
    }

    /// <summary>Pinned entries first, then newest first; filtered by the search box.</summary>
    public void RebuildClips()
    {
        var selected = SelectedClip?.Entry;
        Clips.Clear();
        foreach (var c in ClipItems(_query.Trim()).OrderByDescending(c => c.Pinned)) Clips.Add(c);
        int i = Clips.ToList().FindIndex(c => c.Entry == selected);
        ClipIndex = i >= 0 ? i : (Clips.Count > 0 ? 0 : -1);
        OnPropertyChanged(nameof(HasClips));
    }

    private static IEnumerable<ClipItem> ClipItems(string q) => ClipboardService.Store.Entries
        .Where(e => q.Length == 0 || e.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase))
        .Select(e => new ClipItem { Entry = e, Name = ClipItem.Preview(e.Text), Keywords = e.Text, When = (e.Code != null ? e.Code + " · " : "") + CatalogService.Ago(e.Copied) });

    public void MoveClip(int delta)
    {
        if (Clips.Count == 0) return;
        ClipIndex = Math.Clamp(ClipIndex + delta, 0, Clips.Count - 1);
    }

    public LaunchItem? SelectedResult => SelectedIndex >= 0 && SelectedIndex < Results.Count ? Results[SelectedIndex] : null;
}
