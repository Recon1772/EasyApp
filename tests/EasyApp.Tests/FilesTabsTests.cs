using System.Text.Json;
using EasyFile.Services;

namespace EasyApp.Tests;

public class FilesTabsTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    [Fact]
    public void Workspaces_RoundTripInConfig()
    {
        var c = new AppConfig();
        c.Workspaces.Add(new Workspace
        {
            Name = "Work",
            ActivePane = 1,
            Panes = { new StateService.PaneState { Tabs = { @"C:\a", @"C:\b" }, Active = 1 }, new StateService.PaneState { Tabs = { @"D:\" } } },
        });
        var back = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(c, Json), Json)!;
        var w = Assert.Single(back.Workspaces);
        Assert.Equal("Work", w.Name);
        Assert.Equal(1, w.ActivePane);
        Assert.Equal(new[] { @"C:\a", @"C:\b" }, w.Panes[0].Tabs);
        Assert.Equal(1, w.Panes[0].Active);
        Assert.Equal(@"D:\", w.Panes[1].Tabs[0]);
    }

    [Fact]
    public void OldConfig_WithoutWorkspaces_LoadsEmptyList()
    {
        var c = JsonSerializer.Deserialize<AppConfig>("""{ "theme": "dark", "bookmarks": ["C:\\x"] }""", Json)!;
        Assert.Empty(c.Workspaces);
        Assert.Empty(c.SavedSearches);
        Assert.Single(c.Bookmarks);
    }
}
