using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EasyApp.Common;

namespace EasyStart.Services;

public sealed class PinEntry
{
    public string Name { get; set; } = "";
    /// <summary>Shortcut path or "shell:AppsFolder\..." (app), a folder path (folder) or an http(s) address (url).</summary>
    public string Target { get; set; } = "";
    /// <summary>"app", "folder" or "url". Pins saved before v1.5.0 have none and are apps.</summary>
    public string? Kind { get; set; } = PinLayout.App;
    /// <summary>Id of the <see cref="PinGroup"/> (page) it is on. Pins saved before v1.5.0 have none.</summary>
    public string? Group { get; set; }
}

/// <summary>A document or task pinned inside a pinned app's jump list.</summary>
public sealed class JumpPin
{
    public string Name { get; set; } = "";
    /// <summary>The document, or the program for a task.</summary>
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
}

/// <summary>A named page of the pinned grid.</summary>
public sealed class PinGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class AppConfig
{
    /// <summary>Layout version of config.json; <see cref="ConfigService.Upgrade"/> brings older files up to <see cref="ConfigService.SchemaVersion"/>.</summary>
    public int SchemaVersion { get; set; } = ConfigService.SchemaVersion;
    public string Theme { get; set; } = "auto";            // auto | dark | light
    public string Accent { get; set; } = "#D71921";
    /// <summary>Use the wallpaper's main colour (made readable) instead of <see cref="Accent"/>.</summary>
    public bool AccentFromWallpaper { get; set; } = false;
    public bool GreyscaleIcons { get; set; } = true;
    public bool WinKeyTakeover { get; set; } = true;
    /// <summary>A left click on the taskbar's Start button opens this menu (<see cref="StartButtonHook"/>).</summary>
    public bool StartButtonTakeover { get; set; } = true;
    public string FallbackHotkey { get; set; } = "Win+Space";
    public bool StartAtLogin { get; set; } = true;
    public int GridColumns { get; set; } = 6;
    public bool BlurBehind { get; set; } = true;
    /// <summary>Skip animations (also skipped when Windows "Animation effects" is off). Files inside EasyStart follows it.</summary>
    public bool ReduceMotion { get; set; } = false;
    /// <summary>Which monitor the menu opens on: mouse (under the pointer) | active (the taskbar or window last used) | primary.</summary>
    public string MenuMonitor { get; set; } = "mouse";
    /// <summary>Saved monitor/position/size of the Settings window and Icon Studio (EasyApp.Theme.Placement).</summary>
    public string? SettingsPlacement { get; set; }
    public string? IconStudioPlacement { get; set; }
    public bool ClipboardHistory { get; set; } = true;
    /// <summary>Typing a pinned snippet's code in any app replaces it with the snippet (keyboard hook while on). Off by default.</summary>
    public bool TextExpansion { get; set; } = false;
    /// <summary>Exe file names where text expansion never runs (it also pauses in every password box).</summary>
    public List<string> TextExpansionExcludedApps { get; set; } = new(DefaultExcludedApps);

    public static readonly string[] DefaultExcludedApps = { "KeePass.exe", "KeePassXC.exe", "1Password.exe", "Bitwarden.exe" };
    /// <summary>
    /// Master switch for anything that would go online (weather, update check, remote locations).
    /// Off by default. Every network feature must check it first (Files follows it through FilesHost.HostAllowNetwork).
    /// </summary>
    public bool AllowNetwork { get; set; } = false;
    /// <summary>Ask GitHub once a day for a newer release (only while AllowNetwork is on). Off by default.</summary>
    public bool CheckForUpdates { get; set; } = false;
    /// <summary>Let the update check offer pre-releases too.</summary>
    public bool IncludePreReleases { get; set; } = false;
    public List<PinEntry>? Pins { get; set; }
    /// <summary>Pages of the pinned grid, in order. Never empty after <see cref="ConfigService.Sanitize"/>.</summary>
    public List<PinGroup> PinGroups { get; set; } = new();
    /// <summary>Show recent documents and tasks for pinned apps (right-click and the arrow on a tile).</summary>
    public bool ShowJumpLists { get; set; } = true;
    /// <summary>Pinned app target -> items pinned inside its jump list.</summary>
    public Dictionary<string, List<JumpPin>> JumpListPins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The widgets row on the Home view (the window grows to make room while it is on).</summary>
    public bool ShowWidgets { get; set; } = true;
    /// <summary>Widget order and on/off. Filled with every known widget by <see cref="WidgetLayout.Normalize"/>.</summary>
    public List<WidgetSetting> Widgets { get; set; } = new();
    /// <summary>City for the weather widget, as typed. Only sent to Open-Meteo while AllowNetwork is on.</summary>
    public string WeatherCity { get; set; } = "";
    public List<string> PinnedFolders { get; set; } = new();
    public List<string> HiddenShortcuts { get; set; } = new();
    /// <summary>Shortcut ids in the user's order (Settings > Shortcut column). Empty or missing ids: catalog order.</summary>
    public List<string> ShortcutOrder { get; set; } = new();
    /// <summary>Command id -> gesture ("Ctrl+Shift+P"). Missing entries use the defaults.</summary>
    public Dictionary<string, string> KeyBindings { get; set; } = new();
    /// <summary>Command ids picked in the palette, newest first.</summary>
    public List<string> RecentCommands { get; set; } = new();
    /// <summary>Search plugin id -> on/off and prefix. Missing entries use the plugin's defaults.</summary>
    public Dictionary<string, SearchPluginSetting> SearchPlugins { get; set; } = new();
    /// <summary>Result key ("app:…", "file:…") -> how often and how recently it was picked in search.</summary>
    public Dictionary<string, SearchUse> SearchHistory { get; set; } = new();
    /// <summary>Short names that put a result first when typed exactly.</summary>
    public List<SearchAlias> SearchAliases { get; set; } = new();
    public string CommandShell { get; set; } = "powershell";   // powershell | cmd
    public string WebSearchEngine { get; set; } = "duckduckgo"; // duckduckgo | google | bing
    /// <summary>Where file names come from: index | everything | both (Everything falls back to the index when it isn't running).</summary>
    public string FileSearchSource { get; set; } = "both";
    /// <summary>Named sets of apps, folders, files and addresses opened together (see <see cref="WorkspaceService"/>).</summary>
    public List<Workspace> Workspaces { get; set; } = new();
    /// <summary>Snap layouts for the layout editor and the snap keys. Null (first run) gets the defaults.</summary>
    public List<SnapLayout>? SnapLayouts { get; set; }
    /// <summary>Name of the layout the snap keys use; empty uses the first.</summary>
    public string ActiveSnapLayout { get; set; } = "60 / 40";
    /// <summary>Win+Ctrl+Alt+1…9 snap the focused window into that zone of the active layout.</summary>
    public bool SnapHotkeys { get; set; } = true;
    /// <summary>Named chains of palette actions (see <see cref="MacroService"/>).</summary>
    public List<Macro> Macros { get; set; } = new();
    /// <summary>Focus timer work and break lengths, in minutes.</summary>
    public int FocusTimerWorkMinutes { get; set; } = 25;
    public int FocusTimerBreakMinutes { get; set; } = 5;
    /// <summary>Turn Windows focus mode on while the focus timer is in a work phase, off for breaks.</summary>
    public bool FocusTimerFocusMode { get; set; } = false;
    /// <summary>Global key for "Grab text from screen" (e.g. "Win+Shift+G"); "Off" turns it off. Not Win+Shift+T: Windows 11's Snipping Tool has it.</summary>
    public string TextGrabHotkey { get; set; } = "Win+Shift+G";
    /// <summary>Order, column, size and visibility of the menu's sections, and compact mode (layout editor).</summary>
    public MenuLayoutConfig Layout { get; set; } = new();
    /// <summary>
    /// Saved setups (see <see cref="ProfileService"/>). The active one's values are the top-level fields above;
    /// its entry here is refreshed on every save. A config from before profiles gets one, "Personal".
    /// </summary>
    /// <summary>Folder of an Icon Studio icon pack used by this profile; empty = none.</summary>
    public string IconPack { get; set; } = "";
    /// <summary>Give every pinned app, folder and group its matching pack icon (else only items picked one by one).</summary>
    public bool IconPackAll { get; set; } = true;
    /// <summary>Item key ("pin:…", "folder:…", "group:…") -> pack icon id, or "original" to keep its own icon.</summary>
    public Dictionary<string, string> IconOverrides { get; set; } = new();
    public List<Profile> Profiles { get; set; } = new();
    public string ActiveProfile { get; set; } = "";
    /// <summary>Switch profiles by time of day (checked when the menu opens). Off by default.</summary>
    public bool ProfileAutoSwitch { get; set; } = false;
    public List<ProfileRule> ProfileSchedule { get; set; } = new();
    /// <summary>The schedule window that last switched the profile, so a manual switch sticks until the next one.</summary>
    public string LastProfileRule { get; set; } = "";
    /// <summary>Register easystart:// and easyfile:// links for this user (see <see cref="LinkSchemeService"/>). Off by default.</summary>
    public bool LinkScheme { get; set; } = false;
}

/// <summary>One result's learned weight (see <see cref="Search.SearchHistory"/>).</summary>
public sealed class SearchUse
{
    /// <summary>Picks, already decayed to <see cref="LastUsed"/>.</summary>
    public double Count { get; set; }
    public DateTime LastUsed { get; set; }
}

/// <summary>One search alias. <see cref="Key"/> is the result's history key ("app:…", "file:…").</summary>
public sealed class SearchAlias
{
    public string Alias { get; set; } = "";
    public string Key { get; set; } = "";
    /// <summary>The result's name when the alias was set (shown in Settings, used for file results).</summary>
    public string Name { get; set; } = "";
    /// <summary>A folder (opens in Files) rather than a file.</summary>
    public bool Folder { get; set; }
}

public sealed class SearchPluginSetting
{
    public bool Enabled { get; set; } = true;
    /// <summary>Null uses the plugin's default prefix.</summary>
    public string? Prefix { get; set; }
}

/// <summary>Loads and saves %APPDATA%\EasyStart\config.json.</summary>
public static class ConfigService
{
    public static readonly string DataDir = AppPaths.Roaming("EasyStart");

    public static readonly string CacheDir = Path.Combine(AppPaths.Local("EasyStart"), "IconCache");

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string NotesPath => Path.Combine(DataDir, "notes.txt");

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        // Local file only: keep "Win+Space" and paths human-readable instead of + escapes.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The current config.json layout version. To change the layout: add a step to <see cref="UpgradeSteps"/> and raise this by one.</summary>
    public const int SchemaVersion = 3;

    /// <summary>UpgradeSteps[v] turns a version-v config (JSON, camelCase names) into version v + 1.</summary>
    private static readonly Action<JsonObject>[] UpgradeSteps =
    {
        // 0 → 1: v2.10.0 turned the built-in colour tool into the bundled outside plugin "plugin.colour"; keep a user's "off".
        o =>
        {
            if (o["searchPlugins"] is JsonObject plugins && plugins["colour"] is JsonObject old && !plugins.ContainsKey("plugin.colour"))
                plugins["plugin.colour"] = new JsonObject { ["enabled"] = old["enabled"]?.DeepClone() ?? true };
        },
        // 1 → 2: "runElevated" (unused since "Run elevated at login" was removed in v2.13.0) is gone.
        o => o.Remove("runElevated"),
        // 2 → 3: v4.0.2 moved the default grab text key, because Windows 11's Snipping Tool took Win+Shift+T. Other keys stay.
        o =>
        {
            if (o["textGrabHotkey"] is JsonValue v && v.TryGetValue(out string? key) && key.Trim().Equals("Win+Shift+T", StringComparison.OrdinalIgnoreCase))
                o["textGrabHotkey"] = "Win+Shift+G";
        },
    };

    /// <summary>Brings config JSON written by an older version up to <see cref="SchemaVersion"/> (in place). Used on load and on every import.</summary>
    public static void Upgrade(JsonObject o)
    {
        int from = SettingsMigration.Upgrade(o, SchemaVersion, UpgradeSteps);
        if (from > SchemaVersion) Log.Info($"Settings were written by a newer EasyStart (layout {from}); unknown settings are ignored");
    }

    private static readonly JsonSettingsFile<AppConfig> SettingsFile = new(ConfigPath, Json, (m, ex) => Log.Error(m, ex), keepLastGood: true, upgrade: Upgrade);

    /// <summary>Set when the last Load restored config.lastgood.json or reset to defaults: tell the user.</summary>
    public static string? LoadNotice => SettingsFile.LoadNotice;

    public static AppConfig Current { get; private set; } = new();

    public static void Load()
    {
        Current = SettingsFile.Load(Current);
        Sanitize(Current);
        Save();
    }

    /// <summary>Fixes out-of-range or missing values (after loading or importing).</summary>
    public static void Sanitize(AppConfig c)
    {
        c.GridColumns = Math.Clamp(c.GridColumns, 4, 8);
        if (c.MenuMonitor is not ("mouse" or "active" or "primary")) c.MenuMonitor = "mouse";
        WorkspaceService.Normalize(c); // before the pins: workspace pins need their workspace
        WindowLayoutService.Normalize(c);
        MacroService.Normalize(c);
        c.FocusTimerWorkMinutes = Math.Clamp(c.FocusTimerWorkMinutes, 1, 180);
        c.FocusTimerBreakMinutes = Math.Clamp(c.FocusTimerBreakMinutes, 1, 60);
        PinLayout.Normalize(c);
        c.Widgets = WidgetLayout.Normalize(c.Widgets);
        c.Layout = MenuLayout.Normalize(c.Layout);
        c.WeatherCity = (c.WeatherCity ?? "").Trim();
        // JSON loading makes a case-sensitive dictionary; app targets are paths, so match them case-insensitively.
        c.JumpListPins = new Dictionary<string, List<JumpPin>>(
            (c.JumpListPins ?? new()).Where(kv => kv.Value != null && kv.Value.Count > 0)
                .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new KeyValuePair<string, List<JumpPin>>(g.Key, g.First().Value.Where(p => p != null && p.Path.Length > 0).ToList())),
            StringComparer.OrdinalIgnoreCase);
        c.TextExpansionExcludedApps = (c.TextExpansionExcludedApps ?? new(AppConfig.DefaultExcludedApps))
            .Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        c.PinnedFolders ??= new();
        c.HiddenShortcuts ??= new();
        c.ShortcutOrder ??= new();
        c.KeyBindings ??= new();
        c.RecentCommands ??= new();
        c.SearchPlugins ??= new();
        foreach (var id in c.SearchPlugins.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) c.SearchPlugins.Remove(id);
        c.SearchHistory = (c.SearchHistory ?? new()).Where(kv => kv.Value != null && kv.Value.Count > 0 && !double.IsNaN(kv.Value.Count))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        c.SearchAliases = (c.SearchAliases ?? new())
            .Where(a => a != null && !string.IsNullOrWhiteSpace(a.Alias) && !string.IsNullOrEmpty(a.Key))
            .DistinctBy(a => a.Alias.Trim().ToLowerInvariant())
            .ToList();
        foreach (var a in c.SearchAliases) { a.Alias = a.Alias.Trim(); a.Name ??= ""; }
        if (c.CommandShell is not ("powershell" or "cmd")) c.CommandShell = "powershell";
        c.WebSearchEngine ??= "duckduckgo";
        if (c.FileSearchSource is not ("index" or "everything" or "both")) c.FileSearchSource = "both";
        c.Accent ??= "#D71921";
        c.FallbackHotkey ??= "Win+Space";
        c.TextGrabHotkey ??= "Win+Shift+G";
        if (c.Theme is not ("auto" or "dark" or "light")) c.Theme = "auto";
        c.IconPack = (c.IconPack ?? "").Trim();
        c.IconOverrides = (c.IconOverrides ?? new()).Where(kv => !string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        ProfileService.Normalize(c); // last: a new first profile copies the repaired values
    }

    /// <summary>Replaces the whole config (settings import) and saves it.</summary>
    public static void Replace(AppConfig c)
    {
        Sanitize(c);
        Current = c;
        SaveFromUser();
    }

    /// <summary>
    /// Automatic save (palette commands, toggles, window positions): skipped in safe mode (safe mode never writes config),
    /// and a failure is logged rather than shown, as before.
    /// </summary>
    /// <returns>False only when the write failed (safe mode skips the save without failing).</returns>
    public static bool Save()
    {
        if (SafeMode.IsOn) return true;
        try { SaveFromUser(); return true; }
        catch (SettingsSaveException ex) { Log.Error("Automatic settings save failed", ex); return false; }
    }

    /// <summary>
    /// Saves even in safe mode. Only for the user's own explicit saves (the Settings window, a settings import), so a
    /// setting that makes the app crash can still be turned off from safe mode. Throws <see cref="SettingsSaveException"/> when nothing was saved.
    /// </summary>
    public static void SaveFromUser()
    {
        if (Current.Profiles.Count > 0) ProfileService.CaptureActive(Current); // the file always holds every profile as it is
        SettingsFile.Save(Current);
    }

    /// <summary>The config as JSON when the Settings window opens (with the active profile's copy up to date), to find its changes later.</summary>
    public static JsonObject Snapshot()
    {
        var node = JsonSerializer.SerializeToNode(Current, Json)!.AsObject();
        if (Current.Profiles.Count == 0 || node.Deserialize<AppConfig>(Json) is not { } copy) return node;
        ProfileService.CaptureActive(copy);
        return JsonSerializer.SerializeToNode(copy, Json)!.AsObject();
    }

    /// <summary>A copy of <paramref name="atOpen"/> for the Settings window to write its values into.</summary>
    public static AppConfig EditCopy(JsonObject atOpen) => atOpen.Deserialize<AppConfig>(Json) ?? new AppConfig();

    /// <summary>
    /// The Settings window's save: only what it changed (<paramref name="atOpen"/> → <paramref name="edited"/>, down to single
    /// plugins, dictionary entries and list items) goes on top of config.json as it is now, so changes made elsewhere while it
    /// was open are kept; where both changed the same setting the window wins (logged). Also in safe mode (the user's own
    /// save; then palette changes made in safe mode are not added). Throws <see cref="SettingsSaveException"/> when nothing was saved.
    /// </summary>
    public static void SaveEdits(JsonObject atOpen, AppConfig edited)
    {
        if (edited.Profiles.Count > 0) ProfileService.CaptureActive(edited); // the window's values into the active profile's copy
        var (saved, conflicts) = SettingsFile.SaveEdits(atOpen, edited, Current, keepUnsaved: !SafeMode.IsOn, prepare: c =>
        {
            Sanitize(c);
            if (c.Profiles.Count > 0) ProfileService.CaptureActive(c);
        });
        foreach (string place in conflicts)
            Log.Info($"Settings window: \"{place}\" was also changed elsewhere while the window was open; the window's value was kept");
        Current = saved;
    }
}
