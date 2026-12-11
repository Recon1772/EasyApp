using System.Text.Json.Nodes;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>EasyStart's settings backup file (BackupService) and the pinned-snippet import.</summary>
public class BackupTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0);

    private static AppConfig Config(string theme = "dark", params string[] pins) => new()
    {
        Theme = theme,
        Pins = pins.Select(p => new PinEntry { Name = p, Target = @"shell:AppsFolder\" + p }).ToList(),
        KeyBindings = new() { ["app.palette"] = "Ctrl+K" },
    };

    private static BackupFile Make(AppConfig c, string notes = "", JsonObject? files = null, params ClipEntry[] clips) =>
        BackupService.Build(c, notes, clips, files, "1.3.0", Now);

    [Fact]
    public void RoundTrip_KeepsEverything()
    {
        var files = new JsonObject { ["singlePane"] = true, ["bookmarks"] = new JsonArray("C:\\") };
        var b = Make(Config("light", "Firefox"), "remember milk", files,
            new ClipEntry { Text = "pinned one", Pinned = true }, new ClipEntry { Text = "not pinned" });

        var back = BackupService.Parse(BackupService.Serialize(b));

        Assert.Equal(BackupService.CurrentVersion, back.Version);
        var cfg = BackupService.ReadStartConfig(back.EasyStart!);
        Assert.Equal("light", cfg.Theme);
        Assert.Equal("Firefox", Assert.Single(cfg.Pins!).Name);
        Assert.Equal("Ctrl+K", cfg.KeyBindings["app.palette"]);
        Assert.Equal("remember milk", back.Notes);
        Assert.Equal("pinned one", Assert.Single(back.PinnedClips!).Text); // only pinned snippets are exported
        Assert.True(back.EasyFile!["singlePane"]!.GetValue<bool>());
    }

    [Fact]
    public void Parse_RefusesNewerVersion_AndJunk()
    {
        var json = BackupService.Serialize(Make(Config())).Replace("\"version\": 1", "\"version\": 99");
        var ex = Assert.Throws<InvalidDataException>(() => BackupService.Parse(json));
        Assert.Contains("newer", ex.Message);

        Assert.Throws<InvalidDataException>(() => BackupService.Parse("not json"));
        Assert.Throws<InvalidDataException>(() => BackupService.Parse("{\"hello\": 1}"));
        Assert.Throws<InvalidDataException>(() => BackupService.Parse("[1, 2]"));
    }

    [Fact]
    public void Parse_AcceptsPlainConfigFiles_AsVersionZero()
    {
        // What EasyFile's old "Export…" wrote.
        var files = BackupService.Parse("{\"theme\":\"dark\",\"singlePane\":true,\"bookmarks\":[]}");
        Assert.Equal(0, files.Version);
        Assert.NotNull(files.EasyFile);
        Assert.Null(files.EasyStart);

        var start = BackupService.Parse("{\"theme\":\"light\",\"winKeyTakeover\":true,\"pins\":[]}");
        Assert.Equal("light", BackupService.ReadStartConfig(start.EasyStart!).Theme);
        Assert.Null(start.EasyFile);
    }

    [Fact]
    public void Describe_ListsOnlyWhatChanges()
    {
        var current = Make(Config("dark", "Firefox", "Notepad"), "old", null, new ClipEntry { Text = "a", Pinned = true });
        var incoming = Make(Config("light", "Firefox", "Spotify"), "new", new JsonObject { ["singlePane"] = true },
            new ClipEntry { Text = "a", Pinned = true }, new ClipEntry { Text = "b", Pinned = true });

        var lines = BackupService.Describe(incoming, current);

        Assert.Contains("Theme: dark → light", lines);
        Assert.Contains(lines, l => l.StartsWith("Pins: +1 (Spotify), −1 (Notepad)"));
        Assert.Contains(lines, l => l.StartsWith("Notes: replaced"));
        Assert.Contains("Clipboard: 1 pinned snippet(s) added (nothing is deleted)", lines);
        Assert.Contains("Files settings: Single pane", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("Keyboard")); // same bindings on both sides

        Assert.Empty(BackupService.Describe(current, current));
    }

    [Fact]
    public void Describe_IgnoresMachineSpecificSettings()
    {
        var a = Config(); a.StartAtLogin = true;
        var b = Config(); b.StartAtLogin = false;
        Assert.Empty(BackupService.Describe(Make(b), Make(a)));
    }

    [Fact]
    public void AllowNetwork_IsOffByDefault_InBothApps_AndTravelsInBackups()
    {
        Assert.False(new AppConfig().AllowNetwork);
        Assert.False(new EasyFile.Services.AppConfig().AllowNetwork);

        var c = Config(); c.AllowNetwork = true;
        var back = BackupService.Parse(BackupService.Serialize(Make(c)));
        Assert.True(BackupService.ReadStartConfig(back.EasyStart!).AllowNetwork);
        Assert.Contains("Allow network: off → on", BackupService.Describe(back, Make(Config())));
    }

    [Fact]
    public void ClipboardStore_AddPinned_AddsOrPins_NeverDuplicates()
    {
        var s = new ClipboardStore(Path.Combine(Path.GetTempPath(), "unused-" + Guid.NewGuid() + ".dat"));
        s.Add("existing", Now);
        Assert.True(s.AddPinned("existing", Now));   // pins the existing copy
        Assert.False(s.AddPinned("existing", Now));  // already pinned
        Assert.True(s.AddPinned("new", Now));
        Assert.False(s.AddPinned("  ", Now));
        Assert.Equal(2, s.Entries.Count);
        Assert.All(s.Entries, e => Assert.True(e.Pinned));
    }

    // ---- import edge cases ---------------------------------------------------------------------

    private static string Wrap(string body) =>
        "{\"format\":\"" + BackupService.FormatId + "\",\"version\":" + BackupService.CurrentVersion + "," + body + "}";

    [Fact]
    public void Parse_FilesOnlyOrNotesOnly_IsAccepted()
    {
        var files = BackupService.Parse(Wrap("\"nothingFiles\":{\"singlePane\":true}"));
        Assert.Null(files.EasyStart);
        Assert.True(files.EasyFile!["singlePane"]!.GetValue<bool>());

        var notes = BackupService.Parse(Wrap("\"notes\":\"hi\""));
        Assert.Equal("hi", notes.Notes);
    }

    [Fact]
    public void Parse_RefusesEmptyBackups_MissingVersion_AndMixedPlainConfig()
    {
        Assert.Contains("no settings", Assert.Throws<InvalidDataException>(() => BackupService.Parse(Wrap("\"appVersion\":\"2.0.0\""))).Message);
        Assert.Contains("format version", Assert.Throws<InvalidDataException>(() =>
            BackupService.Parse("{\"format\":\"" + BackupService.FormatId + "\",\"notes\":\"x\"}")).Message);
        Assert.Contains("format version", Assert.Throws<InvalidDataException>(() =>
            BackupService.Parse("{\"format\":\"" + BackupService.FormatId + "\",\"version\":\"one\",\"notes\":\"x\"}")).Message);
        // A plain file with keys of both apps can't be told apart: refused rather than guessed.
        Assert.Throws<InvalidDataException>(() => BackupService.Parse("{\"pins\":[],\"bookmarks\":[]}"));
    }

    [Fact]
    public void Parse_StartSettingsOfTheWrongShape_SayWhy()
    {
        var ex = Assert.Throws<InvalidDataException>(() => BackupService.Parse(Wrap("\"nothingStart\":{\"gridColumns\":\"six\"}")));
        Assert.Contains("don't fit", ex.Message);
    }

    [Fact]
    public void Backup_FromAnOlderConfig_ImportsWithTodaysDefaults()
    {
        // pins without "kind"/"group" (before v1.5), no widgets, plus a field a newer version might add
        var b = BackupService.Parse(Wrap("\"nothingStart\":{\"theme\":\"light\",\"pins\":[{\"name\":\"Mail\",\"target\":\"mail.lnk\"}],\"fromTheFuture\":1}"));
        var cfg = BackupService.ReadStartConfig(b.EasyStart!);
        ConfigService.Sanitize(cfg);

        Assert.Equal("light", cfg.Theme);
        Assert.Equal(PinLayout.App, Assert.Single(cfg.Pins!).Kind);
        Assert.Equal(PinLayout.DefaultGroupId, cfg.Pins![0].Group);
        Assert.Equal(WidgetLayout.All.Length, cfg.Widgets.Count);
        // Unknown fields survive a re-export of the raw section (settings added later round-trip untouched).
        Assert.Equal(1, BackupService.Parse(BackupService.Serialize(b)).EasyStart!["fromTheFuture"]!.GetValue<int>());
    }

    [Fact]
    public void Serialize_IsStable_AndCarriesFormatAndVersion()
    {
        var b = Make(Config("dark", "Firefox"), "n");
        string once = BackupService.Serialize(b);
        Assert.Equal(once, BackupService.Serialize(BackupService.Parse(once)));
        Assert.Contains("\"format\": \"" + BackupService.FormatId + "\"", once);
        Assert.Contains("\"version\": " + BackupService.CurrentVersion, once);
    }

    private static JumpPin Jump(string path, string? args = null) => new() { Name = "x", Path = path, Arguments = args };

    [Fact]
    public void Import_keeps_only_jump_list_pins_this_pc_already_has()
    {
        var current = Config();
        current.JumpListPins[@"C:\Apps\Chrome.lnk"] = new() { Jump(@"C:\Program Files\Chrome\chrome.exe", "--incognito") };
        current.Profiles.Add(new Profile { Id = "p2", Name = "Work", JumpListPins = new() { ["word.lnk"] = new() { Jump(@"C:\Docs\a.docx") } } });

        var incoming = Config();
        incoming.JumpListPins = new()
        {
            // Same as this PC's (app key and path in another case): kept. Other arguments: dropped.
            [@"c:\apps\chrome.lnk"] = new() { Jump(@"C:\PROGRAM FILES\Chrome\chrome.exe", "--incognito"),
                                              Jump(@"C:\Program Files\Chrome\chrome.exe", "--evil") },
            ["evil.lnk"] = new() { Jump(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "-enc AAAA") },
            ["word.lnk"] = new() { Jump(@"C:\Docs\a.docx") }, // known from the other profile: kept
        };
        incoming.Profiles.Add(new Profile { Id = "p3", JumpListPins = new() { ["x.lnk"] = new() { Jump(@"C:\Users\me\Downloads\run.bat") } } });

        Assert.Equal(3, BackupService.DropNewJumpPins(incoming, current));
        Assert.Equal("--incognito", Assert.Single(incoming.JumpListPins[@"C:\Apps\Chrome.lnk"]).Arguments);
        Assert.False(incoming.JumpListPins.ContainsKey("evil.lnk")); // emptied lists are removed
        Assert.True(incoming.JumpListPins.ContainsKey("word.lnk"));
        Assert.Empty(incoming.Profiles.Single(p => p.Id == "p3").JumpListPins);
    }

    [Fact]
    public void Describe_says_when_jump_list_pins_are_skipped()
    {
        var current = Config();
        var incoming = Config();
        incoming.JumpListPins["evil.lnk"] = new() { Jump(@"C:\Windows\System32\cmd.exe", "/c calc") };

        var lines = BackupService.Describe(Make(incoming), Make(current));

        Assert.Contains("Jump list pins: 1 from the file skipped for safety (pin them again by hand)", lines);
        Assert.DoesNotContain("Jump list pins: changed", lines); // nothing else would change
        Assert.Empty(BackupService.Describe(Make(current), Make(current)));
    }
}
