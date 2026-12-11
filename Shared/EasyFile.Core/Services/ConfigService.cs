using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EasyApp.Common;

namespace EasyFile.Services;

public sealed class EditorConfig
{
    public string FontFamily { get; set; } = "Cascadia Mono, Consolas";
    public double FontSize { get; set; } = 13;
    public int TabSize { get; set; } = 4;
    public bool ConvertTabsToSpaces { get; set; } = true;
    public bool WordWrap { get; set; } = false;
    public bool ShowWhitespace { get; set; } = false;
    public bool ShowLineNumbers { get; set; } = true;
}

public sealed class Workspace
{
    public string Name { get; set; } = "";
    public List<StateService.PaneState> Panes { get; set; } = new();
    public int ActivePane { get; set; }
}

public sealed class SavedSearch
{
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public string Query { get; set; } = "";
}

/// <summary>A pair of folders saved from Compare / sync, to re-run later. Mode: "mirror-lr" | "mirror-rl" | "two-way".</summary>
public sealed class SyncPair
{
    public string Name { get; set; } = "";
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";
    public string Mode { get; set; } = "mirror-lr";
    public bool DeleteExtras { get; set; } = true;
    public bool BySize { get; set; } = true;
    public bool ByDate { get; set; } = true;
    public bool ByHash { get; set; }
    /// <summary>Volume IDs at the last sync (or save) of this pair, to spot a different drive on the same letter.</summary>
    public string? LeftVolume { get; set; }
    public string? RightVolume { get; set; }
}

public sealed class AppConfig
{
    /// <summary>Layout version of config.json; <see cref="ConfigService.Upgrade"/> brings older files up to <see cref="ConfigService.SchemaVersion"/>.</summary>
    public int SchemaVersion { get; set; } = ConfigService.SchemaVersion;

    // Appearance (same keys and meaning as EasyStart's config.json)
    public string Theme { get; set; } = "auto";            // auto | dark | light
    public string Accent { get; set; } = "#D71921";
    public string IconStyle { get; set; } = "glyph";       // glyph | real
    public double FontSize { get; set; } = 13;
    public string Density { get; set; } = "comfortable";   // comfortable | dense
    /// <summary>Skip animations (standalone only; inside EasyStart its setting applies).</summary>
    public bool ReduceMotion { get; set; } = false;

    // Layout
    public bool SinglePane { get; set; } = false;
    public bool SidebarVisible { get; set; } = true;
    public double SidebarWidth { get; set; } = 220;
    public bool SidePanelVisible { get; set; } = false;
    public string SidePanelTab { get; set; } = "preview";  // preview | properties
    public double SidePanelWidth { get; set; } = 320;
    public bool TerminalVisible { get; set; } = false;
    public string LeftStartFolder { get; set; } = "";
    public string RightStartFolder { get; set; } = "";
    public bool RestoreTabs { get; set; } = true;
    public string DefaultView { get; set; } = "details";   // details | list | grid

    // Behaviour
    public bool ShowHidden { get; set; } = false;
    public bool ShowSystem { get; set; } = false;
    public bool ShowExtensions { get; set; } = true;
    public bool ConfirmRecycle { get; set; } = true;
    public bool ConfirmMove { get; set; } = false;
    public bool ConfirmCopy { get; set; } = false;
    public bool VerifyAfterCopy { get; set; } = false;
    public bool OpenTextInEditor { get; set; } = true;
    public bool ArchivesAsFolders { get; set; } = true;
    public bool GitStatus { get; set; } = true;
    public string TerminalShell { get; set; } = "powershell"; // powershell | pwsh | cmd | wsl
    /// <summary>Terminal pane changes to the folder opened in Files.</summary>
    public bool TerminalFollow { get; set; } = true;
    /// <summary>
    /// Master switch for online features (e.g. remote locations). Off by default. Read it through
    /// FilesHost.NetworkAllowed, which uses EasyStart's switch when Files runs inside it.
    /// </summary>
    public bool AllowNetwork { get; set; } = false;

    public EditorConfig Editor { get; set; } = new();

    /// <summary>Command id -> gesture ("Ctrl+Shift+P"). Missing entries use the defaults.</summary>
    public Dictionary<string, string> KeyBindings { get; set; } = new();
    /// <summary>Command ids picked in the palette, newest first.</summary>
    public List<string> RecentCommands { get; set; } = new();
    /// <summary>Ids of outside plugins whose actions are hidden in Files (they stay on in EasyStart).</summary>
    public List<string> PluginActionsOff { get; set; } = new();

    public List<string> Bookmarks { get; set; } = new();
    public List<string> RecentFolders { get; set; } = new();
    public List<string> NetworkLocations { get; set; } = new();
    /// <summary>Named sets of tabs for both panes (palette: Save / Open workspace).</summary>
    public List<Workspace> Workspaces { get; set; } = new();
    /// <summary>Quick-filter searches shown in the sidebar.</summary>
    public List<SavedSearch> SavedSearches { get; set; } = new();
    /// <summary>Saved Compare / sync folder pairs ("syncPairs"; never rename).</summary>
    public List<SyncPair> SyncPairs { get; set; } = new();
    /// <summary>Saved SFTP / FTP servers ("remoteConnections"; never rename). No passwords: those are in Credential Manager.</summary>
    public List<Core.Remote.RemoteConnection> RemoteConnections { get; set; } = new();

    // Windows integration (all HKCU / Task Scheduler, all reversible)
    public bool ContextMenuEntry { get; set; } = false;
    /// <summary>Right-click shows Windows' own menu (shell extensions like 7-Zip at the top level) with Files' entries on top.</summary>
    public bool NativeContextMenu { get; set; } = true;
    /// <summary>
    /// The one switch "Open EasyFile instead of File Explorer": Win+E and other apps' "Show in folder" open here while
    /// EasyStart or EasyFile runs (EasyApp.Theme.ExplorerTakeover). Changes nothing in Windows. JSON name
    /// "winETakeover" kept from when it only covered Win+E.
    /// </summary>
    public bool WinETakeover { get; set; } = false;
    public bool StartAtLogin { get; set; } = false;
    public bool ShowTray { get; set; } = true;
    public bool CloseToTray { get; set; } = false;

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; } = false;
    /// <summary>Monitor-aware placement (EasyApp.Theme.Placement); the fields above are the fallback.</summary>
    public string? WindowPlacement { get; set; }
}

/// <summary>Loads and saves %APPDATA%\EasyFile\config.json (same conventions as EasyStart).</summary>
public static class ConfigService
{
    public static readonly string DataDir = AppPaths.Roaming("EasyFile");

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string BackupDir => Path.Combine(DataDir, "backups");
    public static string SyncLogDir => Path.Combine(DataDir, "sync-logs");
    /// <summary>Per folder pair: what was in sync after the last sync (two-way sync uses it to spot deletions).</summary>
    public static string SyncStateDir => Path.Combine(DataDir, "sync-state");

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    // shared: Files inside EasyStart and EasyFile.exe both save this file; each save merges instead of overwriting.
    /// <summary>The current config.json layout version. To change the layout: add a step to <see cref="UpgradeSteps"/> and raise this by one.</summary>
    public const int SchemaVersion = 1;

    /// <summary>UpgradeSteps[v] turns a version-v config (JSON, camelCase names) into version v + 1.</summary>
    private static readonly Action<JsonObject>[] UpgradeSteps =
    {
        _ => { }, // 0 → 1: files from before versions existed already fit; they only get the number
    };

    /// <summary>Brings config JSON written by an older version up to <see cref="SchemaVersion"/> (in place). Used on load and on import.</summary>
    public static void Upgrade(JsonObject o)
    {
        int from = SettingsMigration.Upgrade(o, SchemaVersion, UpgradeSteps);
        if (from > SchemaVersion) Log.Info($"Settings were written by a newer EasyFile (layout {from}); unknown settings are ignored");
    }

    private static readonly JsonSettingsFile<AppConfig> SettingsFile = new(ConfigPath, Json, (m, ex) => Log.Error(m, ex), keepLastGood: true, shared: true, upgrade: Upgrade);

    /// <summary>Safety copies of the settings made before an import.</summary>
    public static string SettingsBackupDir => Path.Combine(DataDir, "settings-backups");

    /// <summary>The "format" of a Files settings export; <see cref="ExportVersion"/> goes up when its layout changes.</summary>
    public const string ExportFormat = "NothingFiles.settings";
    public const int ExportVersion = 1;

    /// <summary>Set when the last Load restored config.lastgood.json or reset to defaults: tell the user.</summary>
    public static string? LoadNotice => SettingsFile.LoadNotice;

    public static AppConfig Current { get; private set; } = new();

    public static void Load()
    {
        Current = SettingsFile.Load(Current);
        Sanitize(Current);
        Save();
    }

    private static void Sanitize(AppConfig c)
    {
        if (c.Theme is not ("auto" or "dark" or "light")) c.Theme = "auto";
        if (c.IconStyle is not ("glyph" or "real")) c.IconStyle = "glyph";
        if (c.Density is not ("comfortable" or "dense")) c.Density = "comfortable";
        if (c.DefaultView is not ("details" or "list" or "grid")) c.DefaultView = "details";
        c.FontSize = Math.Clamp(c.FontSize, 10, 20);
        c.SidebarWidth = Math.Clamp(c.SidebarWidth, 150, 500);
        c.SidePanelWidth = Math.Clamp(c.SidePanelWidth, 200, 900);
        c.Editor ??= new EditorConfig();
        c.Editor.TabSize = Math.Clamp(c.Editor.TabSize, 1, 16);
        c.Editor.FontSize = Math.Clamp(c.Editor.FontSize, 8, 32);
        c.KeyBindings ??= new();
        c.RecentCommands ??= new();
        c.PluginActionsOff ??= new();
        c.Bookmarks ??= new();
        c.RecentFolders ??= new();
        c.NetworkLocations ??= new();
        c.Workspaces ??= new();
        c.SavedSearches ??= new();
        c.SavedSearches.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Root));
        c.Workspaces.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.Name) || w.Panes == null);
        c.SyncPairs ??= new();
        c.SyncPairs.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Left) || string.IsNullOrWhiteSpace(p.Right));
        foreach (var p in c.SyncPairs) if (p.Mode is not ("mirror-lr" or "mirror-rl" or "two-way")) p.Mode = "mirror-lr";
        c.RemoteConnections ??= new();
        c.RemoteConnections.RemoveAll(r => r == null || string.IsNullOrWhiteSpace(r.Host));
        foreach (var r in c.RemoteConnections) r.Sanitize();
    }

    /// <summary>Automatic save (palette, tray, window state): a failure is logged, as before. User saves use <see cref="SaveEdits"/> / <see cref="Import"/>.</summary>
    public static void Save()
    {
        try { SettingsFile.Save(Current); }
        catch (SettingsSaveException ex) { Log.Error("Automatic settings save failed", ex); }
    }

    public static AppConfig Clone() => JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(Current, Json), Json)!;

    /// <summary>The settings as JSON, to find a settings window's changes later (see <see cref="SaveEdits"/>).</summary>
    public static JsonObject Snapshot(AppConfig c) => JsonSerializer.SerializeToNode(c, Json)!.AsObject();

    /// <summary>
    /// The Settings window's save: only what it changed (<paramref name="atOpen"/> → <paramref name="edited"/>) goes on top of
    /// config.json as it is now (plus this process's unsaved changes), so workspaces, saved searches, sync pairs, plugin
    /// actions and the tray's Win+E toggle changed meanwhile are kept; where both changed the same setting the window wins
    /// (logged). Throws <see cref="SettingsSaveException"/> when nothing was saved.
    /// </summary>
    public static void SaveEdits(JsonObject atOpen, AppConfig edited)
    {
        var (saved, conflicts) = SettingsFile.SaveEdits(atOpen, edited, Current, keepUnsaved: true, prepare: Sanitize);
        foreach (string place in conflicts)
            Log.Info($"Settings window: \"{place}\" was also changed elsewhere while the window was open; the window's value was kept");
        Current = saved;
    }

    public static void Export(string path)
    {
        var o = new JsonObject
        {
            ["format"] = ExportFormat,
            ["version"] = ExportVersion,
            ["appVersion"] = FilesHost.AppVersion,
            ["exported"] = DateTime.Now,
            ["settings"] = JsonSerializer.SerializeToNode(Current, Json),
        };
        File.WriteAllText(path, o.ToJsonString(Json));
    }

    /// <summary>
    /// Checks a file chosen for import and returns its settings. Accepts an export ("format" + "version" + "settings")
    /// or a plain config.json from before 2.12.0 (recognised by its fields). Anything else throws
    /// <see cref="InvalidDataException"/> with a message for the user.
    /// </summary>
    public static AppConfig ReadImport(string text)
    {
        JsonObject root;
        try { root = JsonNode.Parse(text) as JsonObject ?? throw NotSettings(); }
        catch (JsonException) { throw NotSettings(); }

        JsonObject settings;
        if (root.ContainsKey("format"))
        {
            if (root["format"] is not JsonValue fv || !fv.TryGetValue(out string? format) || format != ExportFormat) throw NotSettings();
            int version = root["version"] is JsonValue v && v.TryGetValue(out int n) ? n : -1;
            if (version > ExportVersion)
                throw new InvalidDataException("This file was exported by a newer EasyFile. Update EasyFile, then import it. Nothing was changed.");
            if (version < 1) throw new InvalidDataException("This settings file has no valid version. Nothing was changed.");
            settings = root["settings"] as JsonObject ?? throw new InvalidDataException("This settings file contains no settings. Nothing was changed.");
        }
        else settings = root;

        // Every Files config has these (all fields are always written); EasyStart's config.json has its own.
        if (!settings.ContainsKey("singlePane") || !settings.ContainsKey("bookmarks") || !settings.ContainsKey("theme")
            || settings.ContainsKey("winKeyTakeover") || settings.ContainsKey("gridColumns") || settings.ContainsKey("pins"))
            throw NotSettings();
        Upgrade(settings);
        AppConfig c;
        try { c = settings.Deserialize<AppConfig>(Json) ?? throw NotSettings(); }
        catch (JsonException ex) { throw new InvalidDataException("These settings don't fit this version of EasyFile (" + ex.Message + "). Nothing was changed."); }
        Sanitize(c);
        return c;
    }

    private static InvalidDataException NotSettings() =>
        new("This file is not an EasyFile settings file, so nothing was changed. Choose a file made with Export in EasyFile's Settings.");

    /// <summary>The settings an import of <paramref name="incoming"/> would change, as readable names ("singlePane" → "Single pane").</summary>
    public static List<string> DescribeImport(AppConfig incoming)
    {
        var now = JsonSerializer.SerializeToNode(Current, Json) as JsonObject ?? new JsonObject();
        var next = JsonSerializer.SerializeToNode(incoming, Json) as JsonObject ?? new JsonObject();
        return next.Where(p => !JsonNode.DeepEquals(now[p.Key], p.Value)).Select(p => Label(p.Key)).ToList();
    }

    private static string Label(string key)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(key, "(?<=[a-z])([A-Z])", " $1").ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>Saves the current settings to <see cref="SettingsBackupDir"/> (returned path), then applies <paramref name="c"/>.</summary>
    public static string Import(AppConfig c)
    {
        if (SettingsFile.SavingBlocked)
            throw new InvalidDataException("config.json could not be read when EasyFile started, so settings can't be saved now. Restart EasyFile, then import again. Nothing was changed.");
        Directory.CreateDirectory(SettingsBackupDir);
        string safety = Path.Combine(SettingsBackupDir, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(safety, JsonSerializer.Serialize(Current, Json));
        Log.Info($"Settings import: current settings saved to {safety}");
        Sanitize(c);
        SettingsFile.Save(c); // throws SettingsSaveException: the import is then reported as failed
        Current = c;
        return safety;
    }

    public static void AddRecent(string folder)
    {
        var list = Current.RecentFolders;
        list.RemoveAll(p => string.Equals(p, folder, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, folder);
        if (list.Count > 30) list.RemoveRange(30, list.Count - 30);
    }
}

/// <summary>Per-folder view settings (folders.json) and open tabs (session.json).</summary>
public static class StateService
{
    public sealed class FolderView
    {
        public string View { get; set; } = "details";
        public string Sort { get; set; } = "Name";
        public bool Descending { get; set; }
        public double[]? Columns { get; set; }
    }

    public sealed class PaneState
    {
        public List<string> Tabs { get; set; } = new();
        public int Active { get; set; }
    }

    public sealed class Session
    {
        public List<PaneState> Panes { get; set; } = new();
        public int ActivePane { get; set; }
        /// <summary>False while Files runs (saved every few seconds); true once the window closed normally.
        /// A false one at start means Files crashed or was killed, so its tabs come back even with "Restore tabs" off.</summary>
        public bool CleanExit { get; set; } = true;
    }

    private static string FoldersPath => Path.Combine(ConfigService.DataDir, "folders.json");
    private static string SessionPath => Path.Combine(ConfigService.DataDir, "session.json");

    private static Dictionary<string, FolderView> _folders = new(StringComparer.OrdinalIgnoreCase);
    private static bool _dirty;

    public static void Load()
    {
        try
        {
            if (File.Exists(FoldersPath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, FolderView>>(File.ReadAllText(FoldersPath), ConfigService.Json);
                if (d != null) _folders = new Dictionary<string, FolderView>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) { Log.Error("folders.json unreadable; ignoring", ex); }
    }

    public static FolderView? GetView(string folder) => _folders.TryGetValue(folder, out var v) ? v : null;

    public static void SetView(string folder, FolderView v)
    {
        _folders[folder] = v;
        if (_folders.Count > 2000)
            foreach (var k in _folders.Keys.Take(200).ToList()) _folders.Remove(k);
        _dirty = true;
    }

    public static void SaveFolders()
    {
        if (!_dirty) return;
        try
        {
            WriteJson(FoldersPath, _folders);
            _dirty = false;
        }
        catch (Exception ex) { Log.Error("Saving folders.json failed", ex); }
    }

    public static Session? LoadSession()
    {
        try
        {
            if (File.Exists(SessionPath)) return JsonSerializer.Deserialize<Session>(File.ReadAllText(SessionPath), ConfigService.Json);
        }
        catch (Exception ex) { Log.Error("session.json unreadable; ignoring", ex); }
        return null;
    }

    private static string? _lastSession;

    public static void SaveSession(Session s)
    {
        string json = JsonSerializer.Serialize(s, ConfigService.Json);
        try
        {
            WriteJson(SessionPath, s);
            _lastSession = json;
        }
        catch (Exception ex) { Log.Error("Saving session.json failed", ex); }
    }

    /// <summary>Saves only when the tabs changed since the last save (the crash-safety timer calls this often).</summary>
    public static void SaveSessionIfChanged(Session s)
    {
        if (JsonSerializer.Serialize(s, ConfigService.Json) != _lastSession) SaveSession(s);
    }

    /// <summary>
    /// Writes JSON all-or-nothing (temp file, flushed, then swapped in), so a crash or power loss mid-write leaves the
    /// previous file intact instead of a broken one that would lose every tab or folder view.
    /// </summary>
    internal static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Core.IO.SafeReplace.WriteFile(path, fs => JsonSerializer.Serialize(fs, value, ConfigService.Json));
    }
}
