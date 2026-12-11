using System.Text.Json;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Window spots (monitors, missing monitors), snap layout zones and their settings.</summary>
public class WindowLayoutTests
{
    private static readonly MonitorArea Main = new(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1032), true);
    private static readonly MonitorArea Right = new(@"\\.\DISPLAY2", new PixelRect(1920, 0, 2560, 1400), false);

    [Fact]
    public void Spot_RoundTrips_OnItsMonitor()
    {
        var spot = WindowLayoutService.FromPixels(new PixelRect(1920 + 640, 140, 1280, 700), Right, maximized: false);
        Assert.Equal(@"\\.\DISPLAY2", spot.Monitor);
        Assert.Equal(0.25, spot.X);
        Assert.Equal(0.5, spot.W);

        var m = WindowLayoutService.MonitorFor(spot, new[] { Main, Right });
        Assert.Equal(Right, m);
        Assert.Equal(new PixelRect(2560, 140, 1280, 700), WindowLayoutService.ToPixels(spot, m));
    }

    [Fact]
    public void MissingMonitor_UsesTheMainScreen_AtTheSameFractions()
    {
        var spot = new WindowSpot { Monitor = @"\\.\DISPLAY2", X = 0.5, Y = 0, W = 0.5, H = 1 };
        var m = WindowLayoutService.MonitorFor(spot, new[] { Main });
        Assert.Equal(Main, m);
        Assert.Equal(new PixelRect(960, 0, 960, 1032), WindowLayoutService.ToPixels(spot, m));

        // No primary flag at all (odd setups): the first monitor.
        var only = new MonitorArea("X", new PixelRect(0, 0, 800, 600), false);
        Assert.Equal(only, WindowLayoutService.MonitorFor(spot, new[] { only }));
    }

    [Fact]
    public void ToPixels_KeepsWindowsOnScreen_AndBigEnough()
    {
        var off = new WindowSpot { Monitor = Main.Device, X = 0.99, Y = 0.99, W = 0.01, H = 0.01 };
        var r = WindowLayoutService.ToPixels(off, Main);
        Assert.True(r.W >= 120 && r.H >= 120);
        Assert.True(r.X <= Main.Work.Right - 120 && r.Y <= Main.Work.Bottom - 120);
    }

    [Fact]
    public void Maximized_IsSavedAsTheWholeWorkArea()
    {
        var spot = WindowLayoutService.FromPixels(new PixelRect(-8, -8, 1936, 1048), Main, maximized: true);
        Assert.True(spot.Maximized);
        Assert.Equal((0.0, 0.0, 1.0, 1.0), (spot.X, spot.Y, spot.W, spot.H));
    }

    [Fact]
    public void Zones_GoDownEachColumnThenAlong()
    {
        var zones = WindowLayoutService.Zones(new SnapLayout { Columns = { 60, 40 }, Rows = { 1, 2 } });
        Assert.Equal(3, zones.Count);
        Assert.Equal(new Zone(0, 0, 0.6, 1), zones[0]);
        Assert.Equal(0.6, zones[1].X, 6);
        Assert.Equal(0.5, zones[1].H, 6);
        Assert.Equal(0.5, zones[2].Y, 6);

        var three = WindowLayoutService.Zones(new SnapLayout { Columns = { 33, 34, 33 } }); // missing rows mean 1
        Assert.Equal(3, three.Count);
        var px = WindowLayoutService.ZoneToPixels(three[2], Main.Work);
        Assert.Equal(1920, px.Right); // zones meet the edge exactly, no rounding gap
    }

    [Fact]
    public void ParseNumbers_AndLayoutProblem()
    {
        Assert.Equal(new[] { 60, 40 }, WindowLayoutService.ParseNumbers("60/40"));
        Assert.Equal(new[] { 33, 34, 33 }, WindowLayoutService.ParseNumbers(" 33%, 34% 33 "));
        Assert.Null(WindowLayoutService.ParseNumbers("60 abc"));

        Assert.Null(WindowLayoutService.LayoutProblem(new() { 60, 40 }, new() { 1, 2 }));
        Assert.Null(WindowLayoutService.LayoutProblem(new() { 100 }, new()));
        Assert.NotNull(WindowLayoutService.LayoutProblem(new(), new()));
        Assert.NotNull(WindowLayoutService.LayoutProblem(new() { 98, 2 }, new()));
        Assert.NotNull(WindowLayoutService.LayoutProblem(new() { 50, 50 }, new() { 1, 1, 1 }));
        Assert.NotNull(WindowLayoutService.LayoutProblem(new() { 50, 50 }, new() { 5 }));
        Assert.NotNull(WindowLayoutService.LayoutProblem(new() { 50, 50 }, null));
    }

    [Fact]
    public void Sanitize_GivesDefaults_KeepsAnEmptyList_AndCleansLayoutsAndSpots()
    {
        var first = new AppConfig();
        ConfigService.Sanitize(first);
        Assert.Contains(first.SnapLayouts!, l => l.Name == "60 / 40");
        Assert.Equal("60 / 40", WindowLayoutServiceActiveName(first));

        var none = new AppConfig { SnapLayouts = new() };
        ConfigService.Sanitize(none);
        Assert.Empty(none.SnapLayouts!); // the user deleted them all: not refilled

        var c = new AppConfig
        {
            SnapLayouts = new() { null!, new() { Name = " A ", Columns = { 0, 50, 50 }, Rows = { 9 } }, new() { Name = "a" } },
            Workspaces = { new Workspace { Id = "w", Name = "W", Items = { new() { Kind = "app", Target = "x.exe", Window = new WindowSpot { X = double.NaN, W = 7 } } } } },
        };
        ConfigService.Sanitize(c);
        var a = Assert.Single(c.SnapLayouts!);
        Assert.Equal("A", a.Name);
        Assert.Equal(new[] { 50, 50 }, a.Columns);
        Assert.Equal(new[] { 4, 1 }, a.Rows);
        var spot = c.Workspaces[0].Items[0].Window!;
        Assert.Equal(-0.1, spot.X);
        Assert.Equal(1.1, spot.W);
    }

    private static string WindowLayoutServiceActiveName(AppConfig c) =>
        (c.SnapLayouts!.FirstOrDefault(l => l.Name == c.ActiveSnapLayout) ?? c.SnapLayouts![0]).Name;

    [Fact]
    public void LayoutsAndSpots_TravelInConfigAndBackups()
    {
        var c = new AppConfig
        {
            SnapLayouts = new() { new() { Name = "Mine", Columns = { 70, 30 }, Rows = { 1, 3 } } },
            ActiveSnapLayout = "Mine",
            SnapHotkeys = false,
            Workspaces = { new Workspace { Id = "w", Name = "W", Items = { new() { Kind = "app", Target = "x.exe", Window = new WindowSpot { Monitor = "M", X = 0.1, W = 0.5, H = 0.5, Maximized = true } } } } },
        };
        var b = BackupService.Build(c, "", Array.Empty<ClipEntry>(), null, "2.6.0", new DateTime(2026, 12, 4));
        var back = BackupService.ReadStartConfig(BackupService.Parse(BackupService.Serialize(b)).EasyStart!);
        Assert.Equal(new[] { 70, 30 }, Assert.Single(back.SnapLayouts!).Columns);
        Assert.Equal("Mine", back.ActiveSnapLayout);
        Assert.False(back.SnapHotkeys);
        var spot = back.Workspaces[0].Items[0].Window!;
        Assert.Equal(("M", 0.1, true), (spot.Monitor, spot.X, spot.Maximized));

        var old = JsonSerializer.Deserialize<AppConfig>("{\"theme\":\"dark\"}", ConfigService.Json)!;
        Assert.Null(old.SnapLayouts);
        Assert.True(old.SnapHotkeys);
    }
}
