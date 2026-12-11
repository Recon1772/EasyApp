using System.Text.Json;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Pinned-grid layout: upgrade of pre-1.5.0 pins into a default group, kinds, web addresses, backups.</summary>
public class PinLayoutTests
{
    private static AppConfig Load(string json)
    {
        var c = JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        ConfigService.Sanitize(c);
        return c;
    }

    [Fact]
    public void OldConfig_PinsMoveIntoDefaultGroup_InSameOrder()
    {
        // A v1.4.0 config.json: pins have only name and target, and there are no groups.
        var c = Load("{\"theme\":\"dark\",\"pins\":[{\"name\":\"Firefox\",\"target\":\"C:\\\\f.lnk\"},{\"name\":\"Notepad\",\"target\":\"C:\\\\n.lnk\"}]}");

        var g = Assert.Single(c.PinGroups);
        Assert.Equal(PinLayout.DefaultGroupName, g.Name);
        Assert.Equal(new[] { "Firefox", "Notepad" }, c.Pins!.Select(p => p.Name));
        Assert.All(c.Pins!, p => { Assert.Equal(PinLayout.App, p.Kind); Assert.Equal(g.Id, p.Group); });
    }

    [Fact]
    public void FirstRun_HasOneGroup_AndPinsStayNull()
    {
        var c = Load("{}");
        Assert.Single(c.PinGroups);
        Assert.Null(c.Pins); // RebuildPins still picks the default apps
    }

    [Fact]
    public void Normalize_FixesUnknownGroups_Kinds_AndDuplicateIds()
    {
        var c = new AppConfig
        {
            PinGroups = { new PinGroup { Id = "a", Name = "Work" }, new PinGroup { Id = "a", Name = " " }, null! },
            Pins = new()
            {
                new PinEntry { Name = "x", Target = "x.lnk", Kind = "weird", Group = "gone" },
                new PinEntry { Name = "bad", Target = "javascript:alert(1)", Kind = PinLayout.Url, Group = "a" },
                new PinEntry { Name = "empty", Target = "" },
            },
        };
        ConfigService.Sanitize(c);

        Assert.Equal(2, c.PinGroups.Count);
        Assert.NotEqual(c.PinGroups[0].Id, c.PinGroups[1].Id);
        Assert.Equal(PinLayout.DefaultGroupName, c.PinGroups[1].Name);
        Assert.Equal(2, c.Pins!.Count);                         // the empty target is dropped
        Assert.Equal(PinLayout.App, c.Pins[0].Kind);
        Assert.Equal("a", c.Pins[0].Group);                     // unknown group -> first group
        Assert.Equal(PinLayout.App, c.Pins[1].Kind);            // never kept as an openable "url"
    }

    [Theory]
    [InlineData("github.com", "https://github.com/")]
    [InlineData("  http://example.org/a?b=1 ", "http://example.org/a?b=1")]
    [InlineData("https://localhost:8080", "https://localhost:8080/")]
    [InlineData("ftp://example.org", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/Windows", null)]
    [InlineData("two words", null)]
    [InlineData("nodot", null)]
    [InlineData("", null)]
    public void NormalizeUrl_AcceptsOnlyHttp(string input, string? expected) =>
        Assert.Equal(expected, PinLayout.NormalizeUrl(input));

    [Fact]
    public void Names_ForUrlsAndFolders()
    {
        Assert.Equal("github.com", PinLayout.UrlName("https://www.github.com/x"));
        Assert.Equal("Projects", PinLayout.FolderName(@"D:\Work\Projects\"));
        Assert.Equal(@"D:\", PinLayout.FolderName(@"D:\"));
    }

    [Fact]
    public void Backup_KeepsGroups_AndShowsThemInPreview()
    {
        var c = new AppConfig
        {
            PinGroups = { new PinGroup { Id = "p", Name = "Pinned" }, new PinGroup { Id = "w", Name = "Work" } },
            Pins = new() { new PinEntry { Name = "Docs", Target = @"C:\Docs", Kind = PinLayout.Folder, Group = "w" } },
        };
        var b = BackupService.Build(c, null, null, null, "1.5.0", DateTime.Now);

        var back = BackupService.Parse(BackupService.Serialize(b));
        var cfg = BackupService.ReadStartConfig(back.EasyStart!);
        Assert.Equal(new[] { "Pinned", "Work" }, cfg.PinGroups.Select(g => g.Name));
        Assert.Equal("w", cfg.Pins!.Single().Group);
        Assert.Equal(PinLayout.Folder, cfg.Pins!.Single().Kind);

        var current = BackupService.Build(new AppConfig { PinGroups = { new PinGroup { Id = "p", Name = "Pinned" } } }, null, null, null, "1.5.0", DateTime.Now);
        Assert.Contains("Pin groups: +1 (Work)", BackupService.Describe(back, current));
    }

    [Fact]
    public void OldBackup_ImportsIntoDefaultGroup()
    {
        // A backup made by v1.4.0: format 1, pins without kind or group.
        string json = "{\"format\":\"nothing-settings-backup\",\"version\":1,\"nothingStart\":{\"theme\":\"dark\",\"pins\":[{\"name\":\"Paint\",\"target\":\"p.lnk\"}]}}";
        var cfg = BackupService.ReadStartConfig(BackupService.Parse(json).EasyStart!);
        ConfigService.Sanitize(cfg); // what ConfigService.Replace does on import

        Assert.Equal(cfg.PinGroups.Single().Id, cfg.Pins!.Single().Group);
    }
}
