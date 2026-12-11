using System.Reflection;
using System.Text.Json;
using EasyApp.Common;
using StartConfig = EasyStart.Services.AppConfig;
using StartConfigService = EasyStart.Services.ConfigService;
using FilesConfig = EasyFile.Services.AppConfig;
using FilesConfigService = EasyFile.Services.ConfigService;

namespace EasyApp.Tests;

/// <summary>
/// Loading config.json files written by older versions of both apps: missing fields get defaults,
/// removed fields are ignored, odd values are repaired, and a load → save → load round trip is stable.
/// Uses the apps' own serializer options and <see cref="JsonSettingsFile{T}"/> on a temp file.
/// </summary>
public class ConfigMigrationTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private StartConfig LoadStart(string json)
    {
        string path = _t.File("start\\config.json", json);
        var file = new JsonSettingsFile<StartConfig>(path, StartConfigService.Json, (_, _) => { }, keepLastGood: true, upgrade: StartConfigService.Upgrade);
        var c = file.Load(new StartConfig());
        StartConfigService.Sanitize(c);
        file.Save(c);
        return c;
    }

    private static void SanitizeFiles(FilesConfig c) =>
        typeof(FilesConfigService).GetMethod("Sanitize", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { c });

    private FilesConfig LoadFiles(string json)
    {
        string path = _t.File("files\\config.json", json);
        var file = new JsonSettingsFile<FilesConfig>(path, FilesConfigService.Json, (_, _) => { }, keepLastGood: true, upgrade: FilesConfigService.Upgrade);
        var c = file.Load(new FilesConfig());
        SanitizeFiles(c);
        file.Save(c);
        return c;
    }

    // ---- EasyStart ------------------------------------------------------------------------

    /// <summary>Roughly what v1.0–v1.4 wrote: no pin kinds, no groups, no widgets, no plugin settings.</summary>
    private const string StartV1 = """
        {
          "theme": "dark",
          "accent": "#D71921",
          "winKeyTakeover": true,
          "gridColumns": 6,
          "pins": [
            { "name": "Firefox", "target": "C:\\Firefox.lnk" },
            { "name": "", "target": "" },
            null
          ],
          "removedLongAgo": 42
        }
        """;

    [Fact]
    public void Start_OldConfig_GetsDefaultsForNewFields()
    {
        var c = LoadStart(StartV1);

        Assert.Equal("dark", c.Theme);
        var pin = Assert.Single(c.Pins!);                                        // empty and null pins dropped
        Assert.Equal(EasyStart.Services.PinLayout.App, pin.Kind);             // pins before v1.5 are apps
        Assert.Equal(EasyStart.Services.PinLayout.DefaultGroupId, pin.Group); // and land on the first page
        Assert.Equal(EasyStart.Services.PinLayout.DefaultGroupId, Assert.Single(c.PinGroups).Id);
        Assert.Equal(EasyStart.Services.WidgetLayout.All.Select(w => w.Id), c.Widgets.Select(w => w.Id));
        Assert.Equal("mouse", c.MenuMonitor);
        Assert.False(c.AllowNetwork);                                            // new switches start off
        Assert.False(c.CheckForUpdates);
        Assert.False(c.ReduceMotion);
        Assert.NotNull(c.SearchPlugins);
        Assert.NotNull(c.KeyBindings);
    }

    [Fact]
    public void Start_NullsAndOutOfRangeValues_AreRepaired()
    {
        var c = LoadStart("""
            {
              "theme": "purple", "gridColumns": 99, "menuMonitor": "left", "commandShell": "bash",
              "accent": null, "fallbackHotkey": null, "webSearchEngine": null, "weatherCity": "  Oslo ",
              "pinnedFolders": null, "hiddenShortcuts": null, "keyBindings": null, "recentCommands": null,
              "searchPlugins": { "apps": null, "calc": { "enabled": false } },
              "widgets": [ { "id": "weather", "visible": true }, { "id": "gone", "visible": true }, { "id": "weather", "visible": false } ],
              "pins": [ { "name": "Bad link", "target": "javascript:alert(1)", "kind": "url", "group": "nope" } ],
              "pinGroups": [ { "id": "", "name": "" }, null ]
            }
            """);

        Assert.Equal("auto", c.Theme);
        Assert.Equal(8, c.GridColumns);
        Assert.Equal("mouse", c.MenuMonitor);
        Assert.Equal("powershell", c.CommandShell);
        Assert.Equal("#D71921", c.Accent);
        Assert.Equal("Win+Space", c.FallbackHotkey);
        Assert.Equal("duckduckgo", c.WebSearchEngine);
        Assert.Equal("Oslo", c.WeatherCity);
        Assert.NotNull(c.PinnedFolders);
        Assert.NotNull(c.HiddenShortcuts);
        Assert.False(c.SearchPlugins.ContainsKey("apps"));
        Assert.False(c.SearchPlugins["calc"].Enabled);
        Assert.Equal("weather", c.Widgets[0].Id);                                // saved order kept, duplicates and unknown ids dropped
        Assert.True(c.Widgets[0].Visible);
        Assert.Equal(EasyStart.Services.WidgetLayout.All.Length, c.Widgets.Count);
        var group = Assert.Single(c.PinGroups);
        Assert.False(string.IsNullOrWhiteSpace(group.Id));
        Assert.Equal(EasyStart.Services.PinLayout.DefaultGroupName, group.Name);
        var pin = Assert.Single(c.Pins!);
        Assert.Equal(EasyStart.Services.PinLayout.App, pin.Kind);             // odd schemes never become links
        Assert.Equal(group.Id, pin.Group);
    }

    [Fact]
    public void Start_SaveThenLoad_IsStable()
    {
        var first = LoadStart(StartV1);
        string saved = File.ReadAllText(_t["start\\config.json"]);
        var second = LoadStart(saved);
        Assert.Equal(saved, File.ReadAllText(_t["start\\config.json"]));
        Assert.Equal(JsonSerializer.Serialize(first, StartConfigService.Json), JsonSerializer.Serialize(second, StartConfigService.Json));
        Assert.DoesNotContain("removedLongAgo", saved);                          // removed fields are not carried forever
    }

    [Fact]
    public void Start_FieldNames_StayCamelCase()
    {
        // Saved names must never change (CLAUDE.md); a few that older files and backups depend on.
        string json = JsonSerializer.Serialize(new StartConfig(), StartConfigService.Json);
        foreach (var key in new[] { "\"theme\"", "\"pins\"", "\"pinGroups\"", "\"winKeyTakeover\"", "\"gridColumns\"",
                                    "\"keyBindings\"", "\"searchPlugins\"", "\"allowNetwork\"", "\"widgets\"" })
            Assert.Contains(key, json);
    }

    // ---- EasyFile ------------------------------------------------------------------------

    [Fact]
    public void Files_OldConfig_GetsDefaultsAndRepairs()
    {
        var c = LoadFiles("""
            {
              "theme": "neon", "iconStyle": "emoji", "density": "huge", "defaultView": "tiles",
              "fontSize": 99, "sidebarWidth": 5, "sidePanelWidth": 5000,
              "editor": null, "keyBindings": null, "bookmarks": null, "workspaces": [ { "name": "", "panes": [] }, null ],
              "savedSearches": [ { "name": "Big", "root": "C:\\", "query": "size:>1GB" }, { "name": "", "root": "C:\\" } ],
              "syncPairs": null, "remoteConnections": [ { "host": "" } ],
              "windowLeft": "NaN", "singlePane": true, "removedLongAgo": "x"
            }
            """);

        Assert.Equal("auto", c.Theme);
        Assert.Equal("glyph", c.IconStyle);
        Assert.Equal("comfortable", c.Density);
        Assert.Equal("details", c.DefaultView);
        Assert.Equal(20, c.FontSize);
        Assert.Equal(150, c.SidebarWidth);
        Assert.Equal(900, c.SidePanelWidth);
        Assert.NotNull(c.Editor);
        Assert.NotNull(c.KeyBindings);
        Assert.NotNull(c.Bookmarks);
        Assert.Empty(c.Workspaces);
        Assert.Equal("Big", Assert.Single(c.SavedSearches).Name);
        Assert.Empty(c.SyncPairs);
        Assert.Empty(c.RemoteConnections);
        Assert.True(double.IsNaN(c.WindowLeft));
        Assert.True(c.SinglePane);
    }

    [Fact]
    public void Files_SaveThenLoad_IsStable()
    {
        LoadFiles("""{ "theme": "dark", "fontSize": 13, "bookmarks": [ "C:\\Work" ] }""");
        string saved = File.ReadAllText(_t["files\\config.json"]);
        var again = LoadFiles(saved);
        Assert.Equal(saved, File.ReadAllText(_t["files\\config.json"]));
        Assert.Equal("dark", again.Theme);
        Assert.Contains(@"C:\Work", again.Bookmarks);
    }

    [Fact]
    public void OldFile_KeepsLastGoodCopy_ForTheNextDamagedLoad()
    {
        LoadStart(StartV1);
        Assert.True(File.Exists(_t["start\\config.lastgood.json"]));
        var c = LoadStart("{ this is not json");
        Assert.Equal("dark", c.Theme);                                           // restored from the last good copy
    }
    // ---- schemaVersion ------------------------------------------------------------------------

    [Fact]
    public void Start_FileWithoutVersion_RunsTheUpgradeStepsAndGetsTheCurrentVersion()
    {
        // Before v2.10.0 the colour tool was the built-in plugin "colour"; turning it off must survive.
        var c = LoadStart("""{ "theme": "dark", "searchPlugins": { "colour": { "enabled": false } } }""");

        Assert.Equal(StartConfigService.SchemaVersion, c.SchemaVersion);
        Assert.False(c.SearchPlugins["plugin.colour"].Enabled);
        var onDisk = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(_t["start\\config.json"]))!;
        Assert.Equal(StartConfigService.SchemaVersion, (int)onDisk["schemaVersion"]!);
    }

    [Fact]
    public void Start_CurrentFile_IsNotUpgradedAgain()
    {
        // Version 1 already ran the colour step: a later "colour" entry is not copied over a newer choice.
        var c = LoadStart("""{ "schemaVersion": 1, "searchPlugins": { "colour": { "enabled": false }, "plugin.colour": { "enabled": true } } }""");
        Assert.True(c.SearchPlugins["plugin.colour"].Enabled);
    }

    [Fact]
    public void Start_Version1File_LosesTheRetiredRunElevatedKey()
    {
        var c = LoadStart("""{ "schemaVersion": 1, "theme": "dark", "runElevated": true }""");
        Assert.Equal("dark", c.Theme);
        Assert.Equal(StartConfigService.SchemaVersion, c.SchemaVersion);
        Assert.DoesNotContain("runElevated", File.ReadAllText(_t["start\\config.json"]));
    }

    [Theory]
    [InlineData(2, "Win+Shift+T", "Win+Shift+G")]   // the old default, which Windows 11's Snipping Tool took
    [InlineData(2, "Ctrl+Shift+T", "Ctrl+Shift+T")] // chosen keys stay
    [InlineData(2, "Off", "Off")]
    [InlineData(3, "Win+Shift+T", "Win+Shift+T")]   // picked again after the update
    public void Start_OldDefaultGrabTextKey_MovesOnce(int version, string saved, string expected)
    {
        var c = LoadStart($$"""{ "schemaVersion": {{version}}, "textGrabHotkey": "{{saved}}" }""");
        Assert.Equal(expected, c.TextGrabHotkey);
    }

    [Fact]
    public void Start_FileFromANewerApp_LoadsAndKeepsItsVersion()
    {
        var c = LoadStart("""{ "schemaVersion": 99, "theme": "light", "settingFromTheFuture": [1, 2] }""");
        Assert.Equal("light", c.Theme);
        Assert.Equal(99, c.SchemaVersion);
        Assert.Contains("\"schemaVersion\": 99", File.ReadAllText(_t["start\\config.json"]));
    }

    [Fact]
    public void Start_LastGoodCopy_IsUpgradedWhenRestored()
    {
        _t.File("start\\config.lastgood.json", """{ "theme": "dark", "searchPlugins": { "colour": { "enabled": false } } }""");
        var c = LoadStart("{ damaged");
        Assert.Equal("dark", c.Theme);
        Assert.Equal(StartConfigService.SchemaVersion, c.SchemaVersion);
        Assert.False(c.SearchPlugins["plugin.colour"].Enabled);
    }

    [Fact]
    public void Files_FileWithoutVersion_GetsTheCurrentVersion()
    {
        var c = LoadFiles("""{ "singlePane": true }""");
        Assert.True(c.SinglePane);
        Assert.Equal(FilesConfigService.SchemaVersion, c.SchemaVersion);
    }

    [Fact]
    public void Files_ImportOfAnOldExport_IsUpgraded()
    {
        var c = FilesConfigService.ReadImport("""
            { "format": "NothingFiles.settings", "version": 1,
              "settings": { "singlePane": true, "bookmarks": [], "theme": "dark" } }
            """);
        Assert.Equal(FilesConfigService.SchemaVersion, c.SchemaVersion);
        Assert.True(c.SinglePane);
    }

    [Fact]
    public void Migration_RunsOnlyTheStepsAfterTheFilesVersion_InOrder()
    {
        var ran = new List<int>();
        var steps = new Action<System.Text.Json.Nodes.JsonObject>[] { _ => ran.Add(0), _ => ran.Add(1), _ => ran.Add(2) };
        var o = new System.Text.Json.Nodes.JsonObject { ["schemaVersion"] = 1 };
        Assert.Equal(1, SettingsMigration.Upgrade(o, 3, steps));
        Assert.Equal(new[] { 1, 2 }, ran);
        Assert.Equal(3, SettingsMigration.VersionOf(o));
        Assert.Throws<ArgumentException>(() => SettingsMigration.Upgrade(new System.Text.Json.Nodes.JsonObject(), 4, steps));
    }
}
