using System.Text.Json;
using System.Text.Json.Nodes;
using EasyApp.Common;
using EasyStart.Services;
using FilesConfig = EasyFile.Services.AppConfig;
using FilesConfigService = EasyFile.Services.ConfigService;
using StartConfig = EasyStart.Services.AppConfig;
using StartConfigService = EasyStart.Services.ConfigService;

namespace EasyApp.Tests;

/// <summary>Settings files are never lost (DATA_SAFETY_REVIEW.md findings 3, 4 and 13). Everything runs in a TempDir.</summary>
public class SettingsSafetyTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    public sealed class Cfg
    {
        public string Theme { get; set; } = "auto";
        public int Size { get; set; } = 1;
        public List<string> Pins { get; set; } = new();
        public Dictionary<string, Plugin> Plugins { get; set; } = new();
        public List<Item> Items { get; set; } = new();
    }

    public sealed class Plugin { public bool On { get; set; } = true; public string? Prefix { get; set; } }
    public sealed class Item { public string Id { get; set; } = ""; public string Title { get; set; } = ""; public bool Shown { get; set; } = true; }

    private static readonly JsonSerializerOptions Opts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private string CfgPath => _t["cfg\\config.json"];

    private JsonSettingsFile<Cfg> NewFile(bool shared = false, List<string>? errors = null) =>
        new(CfgPath, Opts, (m, _) => errors?.Add(m), keepLastGood: true, shared: shared);

    // ---- finding 3: unreadable config ------------------------------------------------------

    [Fact]
    public void Locked_config_runs_on_defaults_and_is_never_saved_over()
    {
        NewFile().Save(new Cfg { Theme = "dark", Pins = { "mine" } });
        string before = File.ReadAllText(CfgPath), lastGoodBefore = File.ReadAllText(NewFile().LastGoodPath);

        var f = NewFile();
        Cfg loaded;
        using (new FileStream(CfgPath, FileMode.Open, FileAccess.Read, FileShare.None)) // another program holds it
        {
            loaded = f.Load(new Cfg { Theme = "light" });
            Assert.Equal("auto", loaded.Theme);
            Assert.True(f.SavingBlocked);
            Assert.Contains("could not be read", f.LoadNotice);
            Assert.Throws<SettingsSaveException>(() => f.Save(loaded)); // the app saves straight after loading
            Assert.Throws<SettingsSaveException>(() => f.Save(new Cfg { Theme = "light" }));
        }
        Assert.Equal(before, File.ReadAllText(CfgPath));
        Assert.Equal(lastGoodBefore, File.ReadAllText(f.LastGoodPath));

        // Once it can be read again, a new start loads the real settings.
        Assert.Equal("dark", f.Load(new Cfg()).Theme);
        Assert.False(f.SavingBlocked);
    }

    [Fact]
    public void Locked_config_saves_again_once_readable_with_only_this_runs_changes_on_top()
    {
        NewFile().Save(new Cfg { Theme = "dark", Pins = { "mine" } });
        var f = NewFile();
        Cfg run;
        using (new FileStream(CfgPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            run = f.Load(new Cfg());
            Assert.Throws<SettingsSaveException>(() => f.Save(run)); // straight after loading: this is what the run started from
            run.Size = 5;
            Assert.Throws<SettingsSaveException>(() => f.Save(run)); // still locked: nothing written
        }
        Assert.Equal(1, JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath), Opts)!.Size);

        run.Size = 6;
        f.Save(run); // readable again
        Assert.False(f.SavingBlocked);
        var onDisk = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath), Opts)!;
        Assert.Equal("dark", onDisk.Theme);            // real settings kept, not the defaults
        Assert.Equal("mine", onDisk.Pins.Single());
        Assert.Equal(6, onDisk.Size);                   // this run's change added
        Assert.Equal("dark", run.Theme);                // and the running copy now has the real settings
        Assert.Equal(File.ReadAllText(CfgPath), File.ReadAllText(f.LastGoodPath));
    }

    // ---- POLISH_Settings X1-X3: save failures reach the caller, window saves keep changes made elsewhere ----

    private JsonObject Json(Cfg c) => JsonSerializer.SerializeToNode(c, Opts)!.AsObject();
    private Cfg OnDisk() => JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath), Opts)!;
    private static Cfg Copy(Cfg c) => JsonSerializer.Deserialize<Cfg>(JsonSerializer.Serialize(c, Opts), Opts)!;

    [Fact]
    public void Save_to_a_read_only_file_throws_and_leaves_the_file_as_it_was()
    {
        var f = NewFile();
        f.Save(new Cfg { Theme = "dark" });
        f.Save(new Cfg { Theme = "light" });
        Assert.Contains("dark", File.ReadAllText(CfgPath + ".bak")); // the previous file is kept as .bak
        string before = File.ReadAllText(CfgPath);
        File.SetAttributes(CfgPath, FileAttributes.ReadOnly);
        try
        {
            var ex = Assert.Throws<SettingsSaveException>(() => f.Save(new Cfg { Theme = "auto" }));
            Assert.Contains(CfgPath, ex.Message);
            var cfg = OnDisk();
            Assert.Throws<SettingsSaveException>(() => f.SaveEdits(Json(cfg), new Cfg { Theme = "auto" }, cfg, keepUnsaved: true));
            Assert.Equal(before, File.ReadAllText(CfgPath));
            Assert.False(File.Exists(CfgPath + ".tmp"));
        }
        finally { File.SetAttributes(CfgPath, FileAttributes.Normal); }
    }

    [Fact]
    public void Window_save_keeps_dictionary_entries_and_list_items_changed_elsewhere()
    {
        var start = new Cfg
        {
            Plugins = { ["a"] = new Plugin(), ["b"] = new Plugin() },
            Items = { new Item { Id = "1", Title = "one" }, new Item { Id = "2", Title = "two" } },
            Pins = { "x" },
        };
        var f = NewFile();
        f.Save(start);
        var running = f.Load(new Cfg());
        var atOpen = Json(running);
        var window = Copy(running);

        // Elsewhere (another process, straight to the file): plugin b off, item 2 renamed, a pin and an item added.
        var other = NewFile(); var o = other.Load(new Cfg());
        o.Plugins["b"].On = false; o.Items[1].Title = "TWO"; o.Pins.Add("y"); o.Items.Add(new Item { Id = "3", Title = "three" });
        other.Save(o);

        // In the window: plugin a off, item 1 hidden, theme changed.
        window.Plugins["a"].On = false; window.Items[0].Shown = false; window.Theme = "dark";
        var (saved, conflicts) = f.SaveEdits(atOpen, window, running, keepUnsaved: true);

        var disk = OnDisk();
        Assert.False(disk.Plugins["a"].On);
        Assert.False(disk.Plugins["b"].On);
        Assert.Equal(new[] { "one", "TWO", "three" }, disk.Items.Select(i => i.Title));
        Assert.False(disk.Items[0].Shown);
        Assert.Equal(new[] { "x", "y" }, disk.Pins);
        Assert.Equal("dark", disk.Theme);
        Assert.Empty(conflicts);
        Assert.Equal(JsonSerializer.Serialize(disk, Opts), JsonSerializer.Serialize(saved, Opts));
    }

    [Fact]
    public void Window_save_wins_when_the_same_setting_changed_elsewhere_and_reports_it()
    {
        var f = NewFile();
        f.Save(new Cfg { Size = 1, Plugins = { ["a"] = new Plugin() } });
        var running = f.Load(new Cfg());
        var atOpen = Json(running);
        var window = Copy(running);
        running.Size = 2; running.Plugins["a"].Prefix = "?"; // changed in this process (not saved yet)
        window.Size = 3; window.Plugins["a"].Prefix = "!";
        var (saved, conflicts) = f.SaveEdits(atOpen, window, running, keepUnsaved: true);
        Assert.Equal(3, OnDisk().Size);
        Assert.Equal("!", saved.Plugins["a"].Prefix);
        Assert.Equal(new[] { "plugins.a.prefix", "size" }, conflicts.OrderBy(c => c, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Window_save_keeps_this_processs_unsaved_changes_and_unchanged_objects()
    {
        var f = NewFile();
        f.Save(new Cfg { Pins = { "x" } });
        var running = f.Load(new Cfg());
        var atOpen = Json(running);
        var window = Copy(running);
        var items = running.Items;
        running.Pins.Insert(0, "recent");       // e.g. a recent folder added but not saved yet
        window.Theme = "light";
        var (saved, _) = f.SaveEdits(atOpen, window, running, keepUnsaved: true);
        Assert.Equal(new[] { "recent", "x" }, OnDisk().Pins);
        Assert.Same(items, saved.Items);         // untouched objects stay the running app's own
    }

    [Fact]
    public void Defaults_after_a_damaged_file_never_become_the_last_good_copy()
    {
        Directory.CreateDirectory(_t["cfg"]);
        File.WriteAllText(CfgPath, "{ not json");
        var f = NewFile();
        var loaded = f.Load(new Cfg());
        f.Save(loaded);
        Assert.False(File.Exists(f.LastGoodPath));

        // The next start reads that file fine, so from then on it is kept.
        var next = NewFile();
        next.Load(new Cfg());
        Assert.True(File.Exists(next.LastGoodPath));
    }

    // ---- hosted Files + EasyFile.exe, and EasyStart's import (findings 3 and 13) -----

    [Fact]
    public void Two_copies_saving_the_same_file_keep_each_others_changes()
    {
        NewFile().Save(new Cfg());
        var hosted = NewFile(shared: true);
        var standalone = NewFile(shared: true);
        var a = hosted.Load(new Cfg());
        var b = standalone.Load(new Cfg());

        a.Theme = "dark";
        hosted.Save(a);
        b.Size = 5;
        standalone.Save(b);

        var onDisk = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath), Opts)!;
        Assert.Equal("dark", onDisk.Theme);
        Assert.Equal(5, onDisk.Size);
        Assert.Equal("dark", b.Theme); // the running copy now has the other one's change in memory too

        // And the first copy's next save keeps the second one's change.
        a.Pins.Add("x");
        hosted.Save(a);
        onDisk = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath), Opts)!;
        Assert.Equal((5, "dark", "x"), (onDisk.Size, onDisk.Theme, onDisk.Pins.Single()));
    }

    [Fact]
    public void Import_while_Files_is_running_is_not_undone_by_its_next_save()
    {
        NewFile().Save(new Cfg { Theme = "dark", Pins = { "old" } });
        var running = NewFile(shared: true);
        var mem = running.Load(new Cfg());

        // EasyStart's settings import writes Files' config.json.
        var imported = JsonSerializer.SerializeToNode(new Cfg { Theme = "light", Pins = { "imported" } }, Opts)!.AsObject();
        BackupService.WriteFilesConfig(imported, CfgPath);

        mem.Size = 9; // the running Files changes one setting and saves
        running.Save(mem);

        var onDisk = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath), Opts)!;
        Assert.Equal("light", onDisk.Theme);
        Assert.Equal("imported", onDisk.Pins.Single());
        Assert.Equal(9, onDisk.Size);
    }

    [Fact]
    public void Safety_copy_must_include_Files_settings_or_the_import_is_refused()
    {
        string path = _t.File("files\\config.json", JsonSerializer.Serialize(new FilesConfig(), FilesConfigService.Json));
        var start = new StartConfig();
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var files = BackupService.ReadFilesConfig(path);
            Assert.Null(files);
            var current = BackupService.Build(start, "", null, files, "2.12.0", DateTime.Now);
            var ex = Assert.Throws<InvalidDataException>(() => BackupService.EnsureFilesPartBackedUp(current, path));
            Assert.Contains("Nothing was changed", ex.Message);
        }
        var ok = BackupService.Build(start, "", null, BackupService.ReadFilesConfig(path), "2.12.0", DateTime.Now);
        Assert.NotNull(ok.EasyFile);
        BackupService.EnsureFilesPartBackedUp(ok, path); // no throw
        BackupService.EnsureFilesPartBackedUp(BackupService.Build(start, "", null, null, "2.12.0", DateTime.Now), _t["missing.json"]);
    }

    // ---- finding 4: Files' own import ------------------------------------------------------

    [Theory]
    [InlineData("{ \"name\": \"my-app\", \"version\": \"1.0.0\", \"dependencies\": {} }")] // package.json
    [InlineData("[1, 2, 3]")]
    [InlineData("not json at all")]
    [InlineData("{ \"format\": \"something.else\", \"version\": 1, \"settings\": {} }")]
    public void Files_import_rejects_files_that_are_not_Files_settings(string text)
    {
        var ex = Assert.Throws<InvalidDataException>(() => FilesConfigService.ReadImport(text));
        Assert.Contains("not an EasyFile settings file", ex.Message);
    }

    [Fact]
    public void Files_import_rejects_EasyStart_config_and_newer_exports()
    {
        string start = JsonSerializer.Serialize(new StartConfig(), StartConfigService.Json);
        Assert.Throws<InvalidDataException>(() => FilesConfigService.ReadImport(start));

        var newer = new JsonObject
        {
            ["format"] = FilesConfigService.ExportFormat,
            ["version"] = FilesConfigService.ExportVersion + 1,
            ["settings"] = JsonSerializer.SerializeToNode(new FilesConfig(), FilesConfigService.Json),
        };
        var ex = Assert.Throws<InvalidDataException>(() => FilesConfigService.ReadImport(newer.ToJsonString()));
        Assert.Contains("newer", ex.Message);
    }

    [Fact]
    public void Files_import_accepts_its_export_and_old_plain_exports_and_lists_changes()
    {
        string export = _t["export.json"];
        FilesConfigService.Export(export);
        var root = JsonNode.Parse(File.ReadAllText(export))!.AsObject();
        Assert.Equal(FilesConfigService.ExportFormat, (string?)root["format"]);
        Assert.Equal(FilesConfigService.ExportVersion, (int?)root["version"]);

        var incoming = FilesConfigService.ReadImport(File.ReadAllText(export));
        Assert.Empty(FilesConfigService.DescribeImport(incoming));
        incoming.SinglePane = !FilesConfigService.Current.SinglePane;
        Assert.Equal(new[] { "Single pane" }, FilesConfigService.DescribeImport(incoming));

        // A plain config.json, as Export wrote before 2.12.0.
        var old = new FilesConfig { Theme = "dark" };
        Assert.Equal("dark", FilesConfigService.ReadImport(JsonSerializer.Serialize(old, FilesConfigService.Json)).Theme);

        // EasyStart's import also takes the new export.
        var b = BackupService.Parse(File.ReadAllText(export));
        Assert.NotNull(b.EasyFile);
        Assert.Null(b.EasyStart);
        Assert.True(b.EasyFile!.ContainsKey("singlePane"));
    }
}
