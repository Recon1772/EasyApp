using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Icon packs from Icon Studio: matching items to pack icons, per-item choices, finding files, fallback.</summary>
public class IconPackTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    [Theory]
    [InlineData("Google Chrome", "C:\\x\\Google Chrome.lnk", "app_browser")]
    [InlineData("Microsoft Edge", "shell:AppsFolder\\Microsoft.MicrosoftEdge", "app_browser")]
    [InlineData("Visual Studio Code", "C:\\x\\Code.lnk", "app_editor")]
    [InlineData("Notepad++", "C:\\x\\notepad++.lnk", "app_editor")]
    [InlineData("Notepad", "C:\\x\\Notepad.lnk", "app_notes")]
    [InlineData("Steam", "C:\\x\\Steam.lnk", "app_launcher")]
    [InlineData("Calculator", "shell:AppsFolder\\Microsoft.WindowsCalculator", "app_calculator")]
    [InlineData("Windows PowerShell", "C:\\x\\PowerShell.lnk", "app_terminal")]
    [InlineData("ChatGPT", "C:\\x\\ChatGPT.lnk", "app_ai")]
    [InlineData("1Password", "C:\\x\\1Password.lnk", null)]   // "word" must not match inside a word
    [InlineData("Paint", "C:\\x\\Paint.lnk", null)]           // nor "ai"
    [InlineData("Some Tool", "C:\\x\\tool.lnk", null)]         // no match: keeps its own icon
    public void MatchApp(string name, string target, string? expected) =>
        Assert.Equal(expected, IconPackService.MatchApp(name, target));

    [Theory]
    [InlineData("C:\\", "desktop_drive")]
    [InlineData("E:", "desktop_drive")]
    [InlineData("D:\\Projects", "folder_code")]
    [InlineData("D:\\My Games", "folder_games")]
    [InlineData("D:\\OneDrive", "folder_cloud")]
    [InlineData("D:\\Stuff", "folder_default")]
    public void MatchFolder(string path, string expected) =>
        Assert.Equal(expected, IconPackService.MatchFolder(path));

    [Fact]
    public void MatchFolder_KnowsWindowsFolders()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (docs.Length > 0) Assert.Equal("folder_documents", IconPackService.MatchFolder(docs + "\\"));
    }

    [Theory]
    [InlineData("Games", "folder_games")]
    [InlineData("Study", "folder_work")]
    [InlineData("Main", null)]
    [InlineData("", null)]
    public void MatchGroup(string name, string? expected) =>
        Assert.Equal(expected, IconPackService.MatchGroup(name));

    [Fact]
    public void Resolve_ItemChoiceBeatsAutomatic_AndOriginalMeansNone()
    {
        var o = new Dictionary<string, string> { ["pin:a"] = "app_music", ["pin:b"] = IconPackService.Original };
        Assert.Equal("app_music", IconPackService.Resolve(o, all: true, "pin:a", () => "app_browser"));
        Assert.Null(IconPackService.Resolve(o, all: true, "pin:b", () => "app_browser"));
        Assert.Equal("app_browser", IconPackService.Resolve(o, all: true, "pin:c", () => "app_browser"));
        Assert.Null(IconPackService.Resolve(o, all: false, "pin:c", () => "app_browser")); // whole-profile off
        Assert.Equal("app_music", IconPackService.Resolve(o, all: false, "pin:a", () => null)); // picked items still work
    }

    [Fact]
    public void IconFile_FindsPngThenIco_AndNullWhenThePackLacksIt()
    {
        string pack = Path.Combine(_t.Path, "IconStudio_NothingOS_20261205_1000");
        _t.File("IconStudio_NothingOS_20261205_1000\\PNG_512\\app_browser.png");
        _t.File("IconStudio_NothingOS_20261205_1000\\ICO\\app_browser.ico");
        _t.File("IconStudio_NothingOS_20261205_1000\\ICO\\folder_games.ico");

        Assert.EndsWith("PNG_512\\app_browser.png", IconPackService.IconFile(pack, "app_browser"));
        Assert.EndsWith("ICO\\folder_games.ico", IconPackService.IconFile(pack, "folder_games"));
        Assert.Null(IconPackService.IconFile(pack, "app_music"));                 // missing: original icon stays
        Assert.Null(IconPackService.IconFile(Path.Combine(_t.Path, "gone"), "app_browser")); // whole pack missing
        Assert.Null(IconPackService.IconFile("", "app_browser"));
        Assert.True(IconPackService.LooksLikePack(pack));
        Assert.False(IconPackService.LooksLikePack(_t.Path));
    }

    [Fact]
    public void EveryIconId_IsInIconStudiosCatalog()
    {
        var catalog = EasyStart.IconStudio.Rendering.IconCatalog.All.Select(i => i.Id).ToHashSet();
        Assert.All(IconPackService.Icons, i => Assert.Contains(i.Id, catalog));
    }

    [Fact]
    public void IconPack_IsPerProfile()
    {
        var c = new AppConfig();
        ConfigService.Sanitize(c);
        c.IconPack = "D:\\Packs\\A";
        c.IconOverrides["pin:x"] = "app_music";
        var work = ProfileService.Create(c, "Work");
        ProfileService.Switch(c, work.Id);
        c.IconPack = "D:\\Packs\\B";
        c.IconOverrides.Clear();

        ProfileService.Switch(c, c.Profiles[0].Id);
        Assert.Equal("D:\\Packs\\A", c.IconPack);
        Assert.Equal("app_music", c.IconOverrides["pin:x"]);
        ProfileService.Switch(c, work.Id);
        Assert.Equal("D:\\Packs\\B", c.IconPack);
        Assert.Empty(c.IconOverrides);
    }
}
