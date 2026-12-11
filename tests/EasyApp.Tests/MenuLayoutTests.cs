using System.Text.Json;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Layout editor rules (MenuLayout): defaults, repair of saved layouts, moving, compact.</summary>
public class MenuLayoutTests
{
    private static AppConfig Load(string json)
    {
        var c = JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        ConfigService.Sanitize(c);
        return c;
    }

    [Fact]
    public void OldConfig_GetsTheDefaultLayout()
    {
        var c = Load("{\"theme\":\"dark\"}");
        Assert.Equal(MenuLayout.Ids, c.Layout.Sections.Select(s => s.Id));
        Assert.All(c.Layout.Sections, s => { Assert.True(s.Visible); Assert.Equal("m", s.Size); });
        Assert.Equal(new[] { MenuLayout.Toggles, MenuLayout.Shortcuts }, MenuLayout.InColumn(c.Layout, MenuLayout.Right).Select(s => s.Id));
        Assert.False(c.Layout.Compact);
    }

    [Fact]
    public void Normalize_DropsUnknownAndRepeats_FixesValues_AddsMissing()
    {
        var layout = new MenuLayoutConfig
        {
            Sections = new()
            {
                new() { Id = MenuLayout.Recent, Size = "xl", Visible = false },
                new() { Id = "nope" },
                new() { Id = MenuLayout.Recent },
                null!,
                new() { Id = MenuLayout.Pins, Column = MenuLayout.Right }, // pins can't go right
                new() { Id = MenuLayout.Toggles, Column = "middle" },
            },
        };
        var n = MenuLayout.Normalize(layout);
        Assert.Equal(MenuLayout.Ids.Length, n.Sections.Count);
        Assert.Equal(MenuLayout.Ids.Length, n.Sections.Select(s => s.Id).Distinct().Count());
        var recent = n.Sections.First(s => s.Id == MenuLayout.Recent);
        Assert.True(n.Sections.IndexOf(recent) < n.Sections.FindIndex(s => s.Id == MenuLayout.Pins)); // saved order kept
        Assert.False(recent.Visible);
        Assert.Equal("m", recent.Size);
        Assert.Equal(MenuLayout.Left, n.Sections.First(s => s.Id == MenuLayout.Pins).Column);
        Assert.Equal(MenuLayout.Left, n.Sections.First(s => s.Id == MenuLayout.Toggles).Column);
        // Missing ones land after their default neighbour (search has none, so it goes first); folders after pins.
        var ids = n.Sections.Select(s => s.Id).ToList();
        Assert.Equal(0, ids.IndexOf(MenuLayout.Search));
        Assert.Equal(ids.IndexOf(MenuLayout.Pins) + 1, ids.IndexOf(MenuLayout.Folders));
    }

    [Fact]
    public void Normalize_Null_IsDefault() =>
        Assert.Equal(MenuLayout.Ids, MenuLayout.Normalize(null).Sections.Select(s => s.Id));

    [Fact]
    public void Move_StaysInRange()
    {
        var l = MenuLayout.Default();
        MenuLayout.Move(l, MenuLayout.Search, -1);
        Assert.Equal(MenuLayout.Search, l.Sections[0].Id);
        MenuLayout.Move(l, MenuLayout.Search, 1);
        Assert.Equal(new[] { MenuLayout.Pins, MenuLayout.Search }, l.Sections.Take(2).Select(s => s.Id));
    }

    [Fact]
    public void Layout_SurvivesSaveAndLoad()
    {
        var c = Load("{}");
        c.Layout.Compact = true;
        c.Layout.Sections.First(s => s.Id == MenuLayout.Shortcuts).Column = MenuLayout.Left;
        c.Layout.Sections.First(s => s.Id == MenuLayout.Widgets).Size = "l";
        MenuLayout.Move(c.Layout, MenuLayout.Recent, -2);

        var back = Load(JsonSerializer.Serialize(c, ConfigService.Json));
        Assert.True(back.Layout.Compact);
        Assert.Equal(c.Layout.Sections.Select(s => s.Id), back.Layout.Sections.Select(s => s.Id));
        Assert.Equal(MenuLayout.Left, back.Layout.Sections.First(s => s.Id == MenuLayout.Shortcuts).Column);
        Assert.Equal("l", back.Layout.Sections.First(s => s.Id == MenuLayout.Widgets).Size);
    }

    [Theory]
    [InlineData(1920, 1040, false)]
    [InlineData(1366, 728, true)]   // 768p laptop: 728 px work area < 728 + 24
    [InlineData(800, 1040, true)]   // narrow
    [InlineData(0, 0, false)]       // unknown monitor
    public void AutoCompact_WhenTheFullMenuDoesNotFit(double w, double h, bool expected) =>
        Assert.Equal(expected, MenuLayout.AutoCompact(w, h, 900, 728));

    [Fact]
    public void Sizes_AreOrdered()
    {
        Assert.True(MenuLayout.Scale("s") < MenuLayout.Scale("m") && MenuLayout.Scale("m") < MenuLayout.Scale("l"));
        Assert.True(MenuLayout.TileSize("s").Tile < MenuLayout.TileSize("l").Tile);
        Assert.Equal(150, MenuLayout.RecentHeight("m")); // medium = the menu as it was
        Assert.Equal((84, 34), MenuLayout.TileSize("m"));
    }
}
