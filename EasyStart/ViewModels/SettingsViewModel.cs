using EasyStart.Services;

namespace EasyStart.ViewModels;

public sealed class ShortcutToggle : ObservableObject
{
    private bool _visible;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Group { get; init; } = "";
    public string Glyph { get; init; } = "";
    public bool Visible { get => _visible; set => Set(ref _visible, value); }
}

/// <summary>One row in Settings > Keyboard: a command and the shortcut being edited for it.</summary>
public sealed class ShortcutBinding : ObservableObject
{
    private string _gesture = "", _problem = "";
    public EasyApp.Common.Command Command { get; init; } = null!;
    public string Title => Command.Title;
    public string Category => Command.Category;
    public string Gesture { get => _gesture; set { if (Set(ref _gesture, value)) OnPropertyChanged(nameof(IsCustom)); } }
    public bool IsCustom => Gesture != Command.DefaultGesture;
    /// <summary>Why this shortcut can't be saved, or "".</summary>
    public string Problem { get => _problem; set => Set(ref _problem, value); }
}

/// <summary>One search plugin in Settings > Search: on/off and its prefix.</summary>
public sealed class PluginToggle : ObservableObject
{
    private bool _enabled;
    private string _prefix = "";
    public Search.ISearchPlugin Plugin { get; init; } = null!;
    public string Name => Plugin.Name;
    public string Description => Plugin.Description;
    public bool HasPrefix => Plugin.DefaultPrefix != null;
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public string Prefix { get => _prefix; set => Set(ref _prefix, (value ?? "").Trim()); }
    /// <summary>What the window showed when it opened: only a plugin changed from that is saved.</summary>
    public bool EnabledAtOpen { get; init; }
    public string PrefixAtOpen { get; init; } = "";
    public bool Changed => Enabled != EnabledAtOpen || Prefix != PrefixAtOpen;
}

/// <summary>One search alias in Settings > Search.</summary>
public sealed class AliasRow : ObservableObject
{
    private string _alias = "";
    public string Alias { get => _alias; set => Set(ref _alias, (value ?? "").Trim()); }
    public string Name { get; init; } = "";
    public string Key { get; init; } = "";
    public bool Folder { get; init; }
    /// <summary>Where the result is: the path for files and apps, the page for settings.</summary>
    public string Detail => Key[(Key.IndexOf(':') + 1)..];
}

/// <summary>One widget in Settings > Widgets: on/off; its place in the list is its place in the row.</summary>
public sealed class WidgetToggle : ObservableObject
{
    private bool _visible;
    public string Id { get; init; } = "";
    public string Name => WidgetLayout.NameOf(Id);
    public bool Visible { get => _visible; set => Set(ref _visible, value); }
}

/// <summary>One section in Settings > Layout; its place in the list is its place in the menu.</summary>
public sealed class LayoutRow : ObservableObject
{
    private bool _visible, _right;
    private string _size = "m";
    public string Id { get; init; } = "";
    public string Name => MenuLayout.NameOf(Id);
    public bool CanMove => MenuLayout.CanMove(Id);
    public bool Visible { get => _visible; set => Set(ref _visible, value); }
    /// <summary>In the right column (only toggles and shortcuts).</summary>
    public bool Right { get => _right; set => Set(ref _right, value && CanMove); }
    public string Size { get => _size; set { if (Set(ref _size, value)) { OnPropertyChanged(nameof(IsS)); OnPropertyChanged(nameof(IsM)); OnPropertyChanged(nameof(IsL)); } } }
    public bool IsS { get => _size == "s"; set { if (value) Size = "s"; } }
    public bool IsM { get => _size == "m"; set { if (value) Size = "m"; } }
    public bool IsL { get => _size == "l"; set { if (value) Size = "l"; } }
    public string SizeGroup => "size-" + Id;
}

/// <summary>One profile in Settings > Profiles (removing the row deletes the profile on save).</summary>
public sealed class ProfileRow : ObservableObject
{
    private string _name = "";
    public string Id { get; init; } = "";
    public bool IsActive { get; init; }
    public bool CanDelete => !IsActive;
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
}

/// <summary>One time-of-day rule in Settings > Profiles.</summary>
public sealed class ProfileRuleRow : ObservableObject
{
    private string _profileId = "", _profileName = "", _from = "09:00", _to = "17:00";
    public string ProfileId { get => _profileId; set => Set(ref _profileId, value); }
    public string ProfileName { get => _profileName; set => Set(ref _profileName, value); }
    public string From { get => _from; set => Set(ref _from, (value ?? "").Trim()); }
    public string To { get => _to; set => Set(ref _to, (value ?? "").Trim()); }
}

/// <summary>One step of a macro in Settings > Macros.</summary>
public sealed class MacroStepRow : ObservableObject
{
    private string _delay = "0";
    public string Command { get; init; } = "";
    public string Title => CommandService.Get(Command)?.Title ?? Command + " (not available)";
    /// <summary>Seconds to wait after this step, as typed.</summary>
    public string Delay { get => _delay; set => Set(ref _delay, (value ?? "").Trim()); }

    public bool TryDelayMs(out int ms)
    {
        ms = 0;
        if (!double.TryParse(Delay.Length == 0 ? "0" : Delay.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double s) || s < 0 || s * 1000 > MacroService.MaxDelayMs) return false;
        ms = (int)Math.Round(s * 1000);
        return true;
    }
}

/// <summary>One macro in Settings > Macros.</summary>
public sealed class MacroRow : ObservableObject
{
    private string _name = "";
    public string Id { get; init; } = "";
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public System.Collections.ObjectModel.ObservableCollection<MacroStepRow> Steps { get; } = new();
}

/// <summary>Editable copy of the config; nothing is applied until Save.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    public static readonly string[] HotkeyChoices = { "Win+Space", "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Win+Alt+S", "Off" };
    public static readonly string[] AccentChoices = EasyApp.Theme.Palette.AccentPresets.Select(p => p.Hex).ToArray();

    private string _theme, _accent, _hotkey;
    private bool _greyscale, _takeover, _startButton, _startAtLogin, _blur, _clipboard, _network, _jumpLists, _checkUpdates, _includePre;
    private int _columns;

    public bool InitialStartAtLogin { get; }

    /// <summary>Settings > Shortcut column: on/off, and the list order is the order in the menu.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ShortcutToggle> Shortcuts { get; } = new();

    private void LoadShortcuts(IReadOnlyList<string> order, IEnumerable<string> hiddenIds)
    {
        var hidden = new HashSet<string>(hiddenIds, StringComparer.OrdinalIgnoreCase);
        Shortcuts.Clear();
        foreach (var s in CatalogService.Ordered(order))
            Shortcuts.Add(new ShortcutToggle { Id = s.Id, Name = s.Name, Group = s.Group, Glyph = s.Glyph, Visible = !hidden.Contains(s.Id) });
    }

    /// <summary>Swaps a shortcut with the previous (-1) or next (+1) one of the same group; the menu shows them by group.</summary>
    public void MoveShortcut(ShortcutToggle s, int delta)
    {
        int i = Shortcuts.IndexOf(s);
        if (i < 0) return;
        for (int j = i + delta; j >= 0 && j < Shortcuts.Count; j += delta)
        {
            if (Shortcuts[j].Group != s.Group) continue;
            (Shortcuts[i], Shortcuts[j]) = (Shortcuts[j], Shortcuts[i]); // rows of other groups in between stay put
            return;
        }
    }

    public SettingsViewModel()
    {
        var c = ConfigService.Current;
        _theme = c.Theme;
        _accent = c.Accent;
        _hotkey = c.FallbackHotkey;
        _greyscale = c.GreyscaleIcons;
        _takeover = c.WinKeyTakeover;
        _startButton = c.StartButtonTakeover;
        _blur = c.BlurBehind;
        _reduceMotion = c.ReduceMotion;
        _menuMonitor = c.MenuMonitor;
        _clipboard = c.ClipboardHistory;
        _textExpansion = c.TextExpansion;
        _excludedApps = string.Join(", ", c.TextExpansionExcludedApps);
        _network = c.AllowNetwork;
        _checkUpdates = c.CheckForUpdates;
        _includePre = c.IncludePreReleases;
        _jumpLists = c.ShowJumpLists;
        _showWidgets = c.ShowWidgets;
        _weatherCity = c.WeatherCity;
        _timerWork = c.FocusTimerWorkMinutes.ToString();
        _timerBreak = c.FocusTimerBreakMinutes.ToString();
        _timerFocusMode = c.FocusTimerFocusMode;
        Widgets = new(c.Widgets.Select(w => new WidgetToggle { Id = w.Id, Visible = w.Visible }));
        _columns = c.GridColumns;
        LoadLayout(c.Layout);
        _accentFromWallpaper = c.AccentFromWallpaper;
        _iconPack = c.IconPack;
        _iconPackAll = c.IconPackAll;
        HasPackOverrides = c.IconOverrides.Count > 0;
        foreach (var p in c.Profiles) Profiles.Add(new ProfileRow { Id = p.Id, Name = p.Name, IsActive = p.Id == c.ActiveProfile });
        foreach (var r in c.ProfileSchedule)
            ProfileRules.Add(new ProfileRuleRow { ProfileId = r.ProfileId, ProfileName = ProfileService.Find(c, r.ProfileId)?.Name ?? "", From = r.From, To = r.To });
        _profileAutoSwitch = c.ProfileAutoSwitch;

        // Reflect the real Task Scheduler state rather than what the config file claims.
        InitialStartAtLogin = StartupService.TaskExists();
        _startAtLogin = InitialStartAtLogin;

        var hidden = new HashSet<string>(c.HiddenShortcuts, StringComparer.OrdinalIgnoreCase);
        LoadShortcuts(c.ShortcutOrder, hidden);

        Bindings = CommandService.All.OrderBy(x => x.Category).ThenBy(x => x.Title)
            .Select(x => new ShortcutBinding { Command = x, Gesture = x.Gesture }).ToList();
        UpdateBindingProblems();

        Plugins = Search.SearchPlugins.All
            .Select(p => (p, on: Search.SearchPlugins.IsSwitchedOn(p), prefix: Search.SearchPlugins.PrefixOf(p) ?? ""))
            .Select(x => new PluginToggle { Plugin = x.p, Enabled = x.on, Prefix = x.prefix, EnabledAtOpen = x.on, PrefixAtOpen = x.prefix })
            .ToList();
        _commandShell = c.CommandShell;
        _webEngine = c.WebSearchEngine;
        _fileSearchSource = c.FileSearchSource;
        Aliases = new(c.SearchAliases.Select(a => new AliasRow { Alias = a.Alias, Name = a.Name, Key = a.Key, Folder = a.Folder }));
        _atOpen = ConfigService.Snapshot();
        foreach (var m in c.Macros)
        {
            var row = new MacroRow { Id = m.Id, Name = m.Name };
            foreach (var s in m.Steps)
                row.Steps.Add(new MacroStepRow { Command = s.Command, Delay = (s.DelayMs / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture) });
            Macros.Add(row);
        }
    }

    // ---- Macros --------------------------------------------------------------------------

    public System.Collections.ObjectModel.ObservableCollection<MacroRow> Macros { get; } = new();

    public MacroRow AddMacro()
    {
        var row = new MacroRow { Id = MacroService.NewId(), Name = "New macro" };
        Macros.Add(row);
        return row;
    }

    public static void MoveStep(MacroRow m, MacroStepRow s, int delta)
    {
        int from = m.Steps.IndexOf(s), to = from + delta;
        if (from >= 0 && to >= 0 && to < m.Steps.Count) m.Steps.Move(from, to);
    }

    /// <summary>The first macro that can't be saved (no name, bad delay), or null.</summary>
    public string? MacroProblem
    {
        get
        {
            foreach (var m in Macros)
            {
                if (m.Name.Trim().Length == 0) return "Give every macro a name.";
                if (m.Steps.FirstOrDefault(s => !s.TryDelayMs(out _)) is { } bad)
                    return $"{m.Name}: the wait after \"{bad.Title}\" must be 0 to {MacroService.MaxDelayMs / 1000} seconds.";
            }
            return null;
        }
    }

    // ---- Widgets -----------------------------------------------------------------------

    private bool _showWidgets;
    private string _weatherCity;

    public bool ShowWidgets { get => _showWidgets; set => Set(ref _showWidgets, value); }
    public string WeatherCity { get => _weatherCity; set => Set(ref _weatherCity, value ?? ""); }

    private string _timerWork, _timerBreak;
    private bool _timerFocusMode;
    /// <summary>Focus timer lengths in minutes, as typed.</summary>
    public string TimerWork { get => _timerWork; set => Set(ref _timerWork, (value ?? "").Trim()); }
    public string TimerBreak { get => _timerBreak; set => Set(ref _timerBreak, (value ?? "").Trim()); }
    public bool TimerFocusMode { get => _timerFocusMode; set => Set(ref _timerFocusMode, value); }

    /// <summary>Why the focus timer lengths can't be saved, or null.</summary>
    public string? TimerProblem =>
        !int.TryParse(TimerWork, out int w) || w is < 1 or > 180 ? "Work length must be 1 to 180 minutes."
        : !int.TryParse(TimerBreak, out int b) || b is < 1 or > 60 ? "Break length must be 1 to 60 minutes."
        : null;

    /// <summary>In row order; the up/down buttons move them.</summary>
    public System.Collections.ObjectModel.ObservableCollection<WidgetToggle> Widgets { get; }

    public void MoveWidget(WidgetToggle w, int delta)
    {
        int from = Widgets.IndexOf(w), to = from + delta;
        if (from >= 0 && to >= 0 && to < Widgets.Count) Widgets.Move(from, to);
    }

    private bool _accentFromWallpaper;
    /// <summary>Use the wallpaper's colour as the accent (the colour picked above is kept for when it is off).</summary>
    public bool AccentFromWallpaper { get => _accentFromWallpaper; set => Set(ref _accentFromWallpaper, value); }

    // ---- Icon pack ---------------------------------------------------------------------

    private string _iconPack;
    private bool _iconPackAll, _resetPackIcons;
    public string IconPack
    {
        get => _iconPack;
        set { if (Set(ref _iconPack, value ?? "")) { OnPropertyChanged(nameof(HasIconPack)); OnPropertyChanged(nameof(IconPackText)); } }
    }
    public bool HasIconPack => _iconPack.Length > 0;
    public string IconPackText => HasIconPack
        ? "Using " + _iconPack
        : "Use the icons of a pack made in Icon Studio (its \"Export full icon pack\" folder) on pinned apps, folders and groups.";
    public bool IconPackAll { get => _iconPackAll; set => Set(ref _iconPackAll, value); }
    public bool HasPackOverrides { get; }
    public bool ResetPackIcons { get => _resetPackIcons; set => Set(ref _resetPackIcons, value); }

    // ---- Profiles ----------------------------------------------------------------------

    private bool _profileAutoSwitch;
    public bool ProfileAutoSwitch { get => _profileAutoSwitch; set => Set(ref _profileAutoSwitch, value); }
    public System.Collections.ObjectModel.ObservableCollection<ProfileRow> Profiles { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<ProfileRuleRow> ProfileRules { get; } = new();

    public void RemoveProfile(ProfileRow row)
    {
        if (row.IsActive) return; // switch to another profile first
        Profiles.Remove(row);
        foreach (var r in ProfileRules.Where(r => r.ProfileId == row.Id).ToList()) ProfileRules.Remove(r);
    }

    public void AddRule()
    {
        var p = Profiles.First();
        ProfileRules.Add(new ProfileRuleRow { ProfileId = p.Id, ProfileName = p.Name });
    }

    /// <summary>The first profile or rule that can't be saved, or null.</summary>
    public string? ProfileProblem =>
        Profiles.Any(p => p.Name.Trim().Length == 0) ? "Give every profile a name."
        : ProfileRules.FirstOrDefault(r => ProfileService.ParseTime(r.From) == null || ProfileService.ParseTime(r.To) == null) is { } bad
            ? $"{bad.ProfileName}: times must look like 09:00 or 17:30."
        : null;

    private void SaveProfiles(AppConfig c)
    {
        foreach (var row in Profiles) ProfileService.Rename(c, row.Id, row.Name);
        foreach (var gone in c.Profiles.Where(p => Profiles.All(r => r.Id != p.Id)).Select(p => p.Id).ToList())
            ProfileService.Delete(c, gone);
        c.ProfileAutoSwitch = ProfileAutoSwitch;
        c.ProfileSchedule = ProfileRules.Select(r => new ProfileRule { ProfileId = r.ProfileId, From = r.From, To = r.To }).ToList();
        ProfileService.Normalize(c);
    }

    // ---- Layout ------------------------------------------------------------------------

    private bool _compact;
    public bool Compact { get => _compact; set => Set(ref _compact, value); }
    public System.Collections.ObjectModel.ObservableCollection<LayoutRow> LayoutRows { get; } = new();

    private void LoadLayout(MenuLayoutConfig layout)
    {
        LayoutRows.Clear();
        foreach (var s in layout.Sections)
            LayoutRows.Add(new LayoutRow { Id = s.Id, Visible = s.Visible, Right = s.Column == MenuLayout.Right, Size = s.Size });
        Compact = layout.Compact;
    }

    public void ResetLayout() => LoadLayout(MenuLayout.Default());

    public void MoveSection(LayoutRow row, int delta)
    {
        int from = LayoutRows.IndexOf(row), to = from + delta;
        if (from >= 0 && to >= 0 && to < LayoutRows.Count) LayoutRows.Move(from, to);
    }

    public MenuLayoutConfig BuildLayout() => MenuLayout.Normalize(new MenuLayoutConfig
    {
        Compact = Compact,
        Sections = LayoutRows.Select(r => new LayoutSection { Id = r.Id, Visible = r.Visible, Size = r.Size, Column = r.Right ? MenuLayout.Right : MenuLayout.Left }).ToList(),
    });

    // ---- Search ------------------------------------------------------------------------

    private string _commandShell, _webEngine, _fileSearchSource;

    public List<PluginToggle> Plugins { get; }

    public string CommandShell { get => _commandShell; set => Set(ref _commandShell, value); }
    public string WebEngine { get => _webEngine; set => Set(ref _webEngine, value); }
    public string FileSearchSource { get => _fileSearchSource; set => Set(ref _fileSearchSource, value); }

    /// <summary>The first prefix problem (bad symbols or two plugins sharing one), or null.</summary>
    public string? PluginProblem
    {
        get
        {
            foreach (var p in Plugins.Where(p => p.HasPrefix))
            {
                if (Search.SearchPlugins.PrefixProblem(p.Prefix) is { } bad) return $"{p.Name} prefix \"{p.Prefix}\": {bad}.";
                var clash = Plugins.FirstOrDefault(o => o != p && o.HasPrefix && o.Prefix == p.Prefix);
                if (clash != null) return $"{p.Name} and {clash.Name} both use the prefix \"{p.Prefix}\".";
            }
            return null;
        }
    }

    public List<ShortcutBinding> Bindings { get; }

    // ---- Search aliases ------------------------------------------------------------------

    /// <summary>Editable here; an alias cleared to empty is removed on save.</summary>
    public System.Collections.ObjectModel.ObservableCollection<AliasRow> Aliases { get; }
    private readonly System.Text.Json.Nodes.JsonObject _atOpen; // the config when the window opened

    /// <summary>The first bad or duplicate alias, or null.</summary>
    public string? AliasProblem
    {
        get
        {
            var rows = Aliases.Where(a => a.Alias.Length > 0).Select(a => new SearchAlias { Alias = a.Alias, Key = a.Key, Name = a.Name }).ToList();
            foreach (var a in rows)
                if (Search.SearchAliases.Problem(rows, a.Alias, a.Key) is { } bad) return $"{a.Name}: {bad}.";
            return null;
        }
    }

    /// <summary>Marks shortcuts that are not allowed or that two commands share.</summary>
    public void UpdateBindingProblems()
    {
        foreach (var b in Bindings)
        {
            var clash = b.Gesture.Length == 0 ? null
                : Bindings.FirstOrDefault(o => o != b && EasyApp.Common.CommandRegistry<EasyApp.Common.Command>.Overlaps(o.Gesture, b.Gesture, EasyApp.Theme.KeyGestures.Normalize));
            b.Problem = !CommandService.IsAllowed(b.Gesture) ? "Use Ctrl, Alt or Win, or an F-key"
                : clash != null ? $"Also used by \"{clash.Title}\""
                : "";
        }
    }

    /// <summary>The first shortcut problem, or null when every shortcut can be saved.</summary>
    public string? BindingProblem => Bindings.FirstOrDefault(b => b.Problem.Length > 0) is { } p ? $"{p.Title}: {p.Problem}." : null;

    public void ResetBindings()
    {
        foreach (var b in Bindings) b.Gesture = b.Command.DefaultGesture;
        UpdateBindingProblems();
    }

    public string Theme { get => _theme; set => Set(ref _theme, value); }
    public string Accent { get => _accent; set { if (Set(ref _accent, value)) OnPropertyChanged(nameof(AccentPreview)); } }

    /// <summary>Live preview of the typed colour (Nothing red while it is not a valid colour).</summary>
    public System.Windows.Media.Brush AccentPreview => new System.Windows.Media.SolidColorBrush(EasyApp.Theme.Palette.ParseColor(_accent, EasyApp.Theme.Palette.DefaultAccent));
    public string FallbackHotkey { get => _hotkey; set => Set(ref _hotkey, value); }
    public static readonly string[] TextGrabChoices = { "Win+Shift+G", "Win+Shift+T", "Ctrl+Alt+T", "Ctrl+Shift+T", "Off" };
    private string _textGrabHotkey = ConfigService.Current.TextGrabHotkey;
    public string TextGrabHotkey { get => _textGrabHotkey; set => Set(ref _textGrabHotkey, value); }
    public bool GreyscaleIcons { get => _greyscale; set => Set(ref _greyscale, value); }
    public bool WinKeyTakeover { get => _takeover; set => Set(ref _takeover, value); }
    public bool StartButtonTakeover { get => _startButton; set => Set(ref _startButton, value); }
    public bool BlurBehind { get => _blur; set => Set(ref _blur, value); }
    private bool _reduceMotion;
    public bool ReduceMotion { get => _reduceMotion; set => Set(ref _reduceMotion, value); }
    private string _menuMonitor = "mouse";
    public string MenuMonitor { get => _menuMonitor; set => Set(ref _menuMonitor, value); }
    public bool ClipboardHistory { get => _clipboard; set => Set(ref _clipboard, value); }
    private bool _textExpansion;
    private string _excludedApps;
    public bool TextExpansion { get => _textExpansion; set => Set(ref _textExpansion, value); }
    /// <summary>Exe names, separated by commas, semicolons or new lines.</summary>
    public string ExcludedApps { get => _excludedApps; set => Set(ref _excludedApps, value ?? ""); }
    public bool AllowNetwork { get => _network; set => Set(ref _network, value); }
    private bool _linkScheme = ConfigService.Current.LinkScheme;
    /// <summary>easystart:// and easyfile:// links (registered for this user when saved).</summary>
    public bool LinkScheme { get => _linkScheme; set => Set(ref _linkScheme, value); }
    public bool CheckForUpdates { get => _checkUpdates; set => Set(ref _checkUpdates, value); }
    public bool IncludePreReleases { get => _includePre; set => Set(ref _includePre, value); }
    public bool ShowJumpLists { get => _jumpLists; set => Set(ref _jumpLists, value); }
    /// <summary>Shown under the jump-list switch when Windows keeps no recent items.</summary>
    public string JumpListHint => JumpListService.RecentTrackingOff
        ? "Right-click a pinned app or use its arrow. Recent files are off in Windows (Settings > Personalisation > Start), so only tasks and your pinned items show."
        : "Right-click a pinned app or use its arrow for recent files and tasks, as in the Windows Start menu.";
    public int GridColumns { get => _columns; set => Set(ref _columns, Math.Clamp(value, 4, 8)); }

    public bool StartAtLogin
    {
        get => _startAtLogin;
        set => Set(ref _startAtLogin, value);
    }

    /// <summary>The pages "Reset this page" works on (Advanced changes Windows; About and File manager have nothing of this model).</summary>
    public static readonly string[] ResettablePages = { "General", "Appearance", "StartMenu", "Search", "Productivity", "Keyboard", "Icons", "Privacy" };

    /// <summary>
    /// Puts one page's settings back to their defaults in this window (saved only by Save). Data on the page stays:
    /// profiles and their rules, aliases, macros, outside plugins.
    /// </summary>
    public void ResetPage(string page)
    {
        var d = new AppConfig();
        switch (page)
        {
            case "General":
                WinKeyTakeover = d.WinKeyTakeover; StartButtonTakeover = d.StartButtonTakeover; FallbackHotkey = d.FallbackHotkey; MenuMonitor = d.MenuMonitor;
                StartAtLogin = d.StartAtLogin; ProfileAutoSwitch = d.ProfileAutoSwitch;
                break;
            case "Appearance":
                Theme = d.Theme; Accent = d.Accent; AccentFromWallpaper = d.AccentFromWallpaper; BlurBehind = d.BlurBehind; ReduceMotion = d.ReduceMotion;
                break;
            case "StartMenu":
                ResetLayout();
                GridColumns = d.GridColumns; ShowJumpLists = d.ShowJumpLists;
                LoadShortcuts(d.ShortcutOrder, d.HiddenShortcuts);
                ShowWidgets = d.ShowWidgets;
                Widgets.Clear();
                foreach (var w in WidgetLayout.Normalize(d.Widgets)) Widgets.Add(new WidgetToggle { Id = w.Id, Visible = w.Visible });
                WeatherCity = d.WeatherCity;
                TimerWork = d.FocusTimerWorkMinutes.ToString(); TimerBreak = d.FocusTimerBreakMinutes.ToString(); TimerFocusMode = d.FocusTimerFocusMode;
                break;
            case "Search":
                foreach (var p in Plugins) { p.Enabled = p.Plugin.DefaultEnabled; p.Prefix = p.Plugin.DefaultPrefix ?? ""; }
                CommandShell = d.CommandShell; WebEngine = d.WebSearchEngine; FileSearchSource = d.FileSearchSource;
                break;
            case "Productivity":
                ClipboardHistory = d.ClipboardHistory; TextExpansion = d.TextExpansion; ExcludedApps = string.Join(", ", d.TextExpansionExcludedApps);
                break;
            case "Keyboard":
                ResetBindings(); TextGrabHotkey = d.TextGrabHotkey;
                break;
            case "Icons":
                IconPack = d.IconPack; IconPackAll = d.IconPackAll; GreyscaleIcons = d.GreyscaleIcons;
                break;
            case "Privacy":
                AllowNetwork = d.AllowNetwork; CheckForUpdates = d.CheckForUpdates; IncludePreReleases = d.IncludePreReleases;
                break;
        }
    }

    /// <summary>Writes config.json and updates the logon task. Returns a message for the user, if any. Throws <see cref="EasyApp.Common.SettingsSaveException"/> when nothing was saved.</summary>
    public string? Save()
    {
        // Written into a copy of the config as it was when the window opened; SaveEdits then saves only what changed here.
        var c = ConfigService.EditCopy(_atOpen);
        c.Theme = Theme;
        c.Accent = EasyApp.Theme.Palette.ToHex(EasyApp.Theme.Palette.ParseColor(Accent, EasyApp.Theme.Palette.DefaultAccent));
        c.FallbackHotkey = FallbackHotkey;
        c.TextGrabHotkey = TextGrabHotkey;
        c.GreyscaleIcons = GreyscaleIcons;
        c.WinKeyTakeover = WinKeyTakeover;
        c.StartButtonTakeover = StartButtonTakeover;
        c.BlurBehind = BlurBehind;
        c.ReduceMotion = ReduceMotion;
        c.MenuMonitor = MenuMonitor;
        c.ClipboardHistory = ClipboardHistory;
        c.TextExpansion = TextExpansion;
        c.TextExpansionExcludedApps = ExcludedApps.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        c.AllowNetwork = AllowNetwork;
        c.LinkScheme = LinkScheme;
        c.CheckForUpdates = CheckForUpdates;
        c.IncludePreReleases = IncludePreReleases;
        c.ShowJumpLists = ShowJumpLists;
        c.ShowWidgets = ShowWidgets;
        c.WeatherCity = WeatherCity.Trim();
        if (int.TryParse(TimerWork, out int work)) c.FocusTimerWorkMinutes = work;
        if (int.TryParse(TimerBreak, out int pause)) c.FocusTimerBreakMinutes = pause;
        c.FocusTimerFocusMode = TimerFocusMode;
        c.Widgets = Widgets.Select(w => new WidgetSetting { Id = w.Id, Visible = w.Visible }).ToList();
        c.GridColumns = GridColumns;
        c.Layout = BuildLayout();
        c.AccentFromWallpaper = AccentFromWallpaper;
        c.IconPack = IconPack;
        c.IconPackAll = IconPackAll;
        if (ResetPackIcons) c.IconOverrides.Clear();
        SaveProfiles(c);
        c.HiddenShortcuts = Shortcuts.Where(s => !s.Visible).Select(s => s.Id).ToList();
        c.ShortcutOrder = Shortcuts.Select(s => s.Id).ToList();
        c.StartAtLogin = StartAtLogin;
        // Keep bindings for commands that are not registered right now; replace the rest.
        var shown = Bindings.Select(b => b.Command.Id).ToHashSet();
        c.KeyBindings = c.KeyBindings.Where(kv => !shown.Contains(kv.Key))
            .Concat(Bindings.Where(b => b.IsCustom).Select(b => new KeyValuePair<string, string>(b.Command.Id, b.Gesture)))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var p in Plugins.Where(p => p.Changed)) // untouched plugins keep whatever the palette set meanwhile
            c.SearchPlugins[p.Plugin.Id] = new SearchPluginSetting
            {
                Enabled = p.Enabled,
                Prefix = p.HasPrefix && p.Prefix != p.Plugin.DefaultPrefix ? p.Prefix : null,
            };
        c.CommandShell = CommandShell;
        c.WebSearchEngine = WebEngine;
        c.FileSearchSource = FileSearchSource;
        // Aliases set from the menu while this window was open are kept by SaveEdits.
        c.SearchAliases = Aliases.Where(a => a.Alias.Length > 0)
            .Select(a => new SearchAlias { Alias = a.Alias, Key = a.Key, Name = a.Name, Folder = a.Folder })
            .ToList();
        c.Macros = Macros.Select(m => new Macro
        {
            Id = m.Id,
            Name = m.Name.Trim(),
            Steps = m.Steps.Select(s => new MacroStep { Command = s.Command, DelayMs = s.TryDelayMs(out int ms) ? ms : 0 }).ToList(),
        }).ToList();
        MacroService.Normalize(c);
        ConfigService.SaveEdits(_atOpen, c); // throws SettingsSaveException when nothing was saved; also in safe mode
        CommandService.ReloadBindings();

        string? message = null;
        if (StartAtLogin != InitialStartAtLogin)
        {
            string exe = Environment.ProcessPath ?? "";
            bool ok = StartAtLogin ? StartupService.CreateTask(exe) : StartupService.DeleteTask();
            if (!ok) message = "The logon task could not be changed (was the administrator prompt cancelled?). See the log (Settings > About > Open log folder).";
        }
        return message;
    }
}
