using System.Text.Json;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Workspaces: saved shape, clean-up, window matching and settings export.</summary>
public class WorkspaceTests
{
    private const string Code = @"C:\Program Files\Code\Code.exe";

    private static Workspace Sample() => new()
    {
        Id = "w1",
        Name = "Writing",
        Focus = true,
        Volume = 30,
        Items =
        {
            new WorkspaceItem { Kind = WorkspaceService.KindApp, Target = Code, Exe = Code },
            new WorkspaceItem { Kind = WorkspaceService.KindFolder, Target = @"C:\Notes" },
            new WorkspaceItem { Kind = WorkspaceService.KindFile, Target = @"C:\Notes\todo.txt" },
            new WorkspaceItem { Kind = WorkspaceService.KindUrl, Target = "https://example.org/" },
        },
    };

    [Fact]
    public void Config_RoundTrip_KeepsWorkspaces_AndOldConfigsLoadEmpty()
    {
        var c = new AppConfig { Workspaces = { Sample() } };
        var json = JsonSerializer.Serialize(c, ConfigService.Json);
        Assert.Contains("\"workspaces\"", json);
        var back = JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        var w = Assert.Single(back.Workspaces);
        Assert.Equal("Writing", w.Name);
        Assert.True(w.Focus);
        Assert.Equal(30, w.Volume);
        Assert.Equal(4, w.Items.Count);
        Assert.Equal(Code, w.Items[0].Exe);

        var old = JsonSerializer.Deserialize<AppConfig>("{\"theme\":\"dark\"}", ConfigService.Json)!;
        ConfigService.Sanitize(old);
        Assert.Empty(old.Workspaces);
    }

    [Fact]
    public void Sanitize_CleansWorkspaces_AndDropsPinsOfMissingOnes()
    {
        var c = new AppConfig
        {
            Workspaces = new()
            {
                null!,
                new Workspace { Name = "  " },
                new Workspace { Id = "a", Name = " One ", Volume = 250, Items = new() { null!, new() { Kind = "app", Target = "" }, new() { Kind = "odd", Target = "x" },
                    new() { Kind = "url", Target = "javascript:alert(1)" }, new() { Kind = "url", Target = "github.com" } } },
                new Workspace { Id = "a", Name = "Two" }, // duplicate id gets a new one
            },
            Pins = new()
            {
                new PinEntry { Name = "One", Target = "a", Kind = PinLayout.Workspace },
                new PinEntry { Name = "Gone", Target = "deleted", Kind = PinLayout.Workspace },
            },
        };
        ConfigService.Sanitize(c);

        Assert.Equal(new[] { "One", "Two" }, c.Workspaces.Select(w => w.Name));
        Assert.NotEqual(c.Workspaces[0].Id, c.Workspaces[1].Id);
        Assert.Equal(100, c.Workspaces[0].Volume);
        Assert.Equal("https://github.com/", Assert.Single(c.Workspaces[0].Items).Target);
        var pin = Assert.Single(c.Pins!);
        Assert.Equal(PinLayout.Workspace, pin.Kind); // a known kind now, not turned into an app pin
    }

    [Fact]
    public void Matches_ByExe_ByExeTarget_AndByAppId()
    {
        var byExe = new WorkspaceItem { Kind = "app", Target = @"C:\Start\Code.lnk", Exe = Code };
        Assert.True(WorkspaceService.Matches(byExe, Code.ToUpperInvariant(), null));
        Assert.False(WorkspaceService.Matches(byExe, @"C:\Other.exe", null));

        var exeTarget = new WorkspaceItem { Kind = "app", Target = Code };
        Assert.True(WorkspaceService.Matches(exeTarget, Code, null));

        var store = new WorkspaceItem { Kind = "app", Target = @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" };
        Assert.Equal("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", WorkspaceService.AppIdOfTarget(store.Target));
        Assert.True(WorkspaceService.Matches(store, null, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
        Assert.False(WorkspaceService.Matches(store, null, "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"));

        // A shortcut whose program isn't known yet matches nothing (it is started instead).
        Assert.False(WorkspaceService.Matches(new WorkspaceItem { Kind = "app", Target = @"C:\x.lnk" }, Code, null));
        Assert.False(WorkspaceService.Matches(new WorkspaceItem { Kind = "folder", Target = Code }, Code, null));
    }

    [Fact]
    public void AssignWindows_UsesEachWindowOnce_TopFirst()
    {
        var a = new WorkspaceItem { Kind = "app", Target = Code };
        var b = new WorkspaceItem { Kind = "app", Target = Code };
        var c = new WorkspaceItem { Kind = "app", Target = Code };
        var top = new WorkspaceWindow(1, Code, null, 10);
        var lower = new WorkspaceWindow(2, Code, null, 10);
        var other = new WorkspaceWindow(3, @"C:\Other.exe", null, 11);

        var map = WorkspaceService.AssignWindows(new[] { a, b, c }, new[] { other, top, lower });

        Assert.Equal(top, map[a]);
        Assert.Equal(lower, map[b]);
        Assert.False(map.ContainsKey(c)); // a third window of the app is started
    }

    [Fact]
    public void AppItemFor_PrefersTheAppId_AndSkipsUnknownWindows()
    {
        var store = WorkspaceService.AppItemFor(new WorkspaceWindow(1, null, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", 5))!;
        Assert.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", store.Target);
        var desktop = WorkspaceService.AppItemFor(new WorkspaceWindow(2, Code, null, 6))!;
        Assert.Equal(Code, desktop.Target);
        Assert.Equal(Code, desktop.Exe);
        Assert.Null(WorkspaceService.AppItemFor(new WorkspaceWindow(3, null, null, 7)));
    }

    [Fact]
    public void Backup_CarriesWorkspaces()
    {
        var c = new AppConfig { Workspaces = { Sample() } };
        var b = BackupService.Build(c, "", Array.Empty<ClipEntry>(), null, "2.6.0", new DateTime(2026, 12, 4));
        var back = BackupService.Parse(BackupService.Serialize(b));
        var cfg = BackupService.ReadStartConfig(back.EasyStart!);
        Assert.Equal("Writing", Assert.Single(cfg.Workspaces).Name);

        var empty = BackupService.Build(new AppConfig(), "", Array.Empty<ClipEntry>(), null, "2.6.0", new DateTime(2026, 12, 4));
        Assert.Contains("Workspaces: +1 (Writing)", BackupService.Describe(back, empty));
    }
}
