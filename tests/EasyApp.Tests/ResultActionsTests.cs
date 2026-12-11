using EasyStart.Search;
using EasyStart.ViewModels;

namespace EasyApp.Tests;

/// <summary>Which actions each kind of search result offers.</summary>
public class ResultActionsTests
{
    private static PluginResult File(string path, SearchGroup group = SearchGroup.Documents) =>
        new() { Name = Path.GetFileName(path), LocationPath = path, ResultGroup = group };

    [Fact]
    public void Apps_have_a_path_and_admin_unless_packaged()
    {
        var app = new AppEntry { Name = "Code", Target = @"C:\Start\Code.lnk" };
        Assert.Equal(@"C:\Start\Code.lnk", ResultActions.PathOf(app));
        Assert.True(ResultActions.CanRunAsAdmin(app));
        Assert.False(ResultActions.CanOpenWith(app));

        var packaged = new AppEntry { Name = "Calc", Target = @"shell:AppsFolder\Calc!App" };
        Assert.Null(ResultActions.PathOf(packaged));
        Assert.False(ResultActions.CanRunAsAdmin(packaged));
    }

    [Theory]
    [InlineData(@"C:\tools\setup.exe", true)]
    [InlineData(@"C:\tools\fix.CMD", true)]
    [InlineData(@"C:\tools\fix.bat", true)]
    [InlineData(@"C:\Windows\diskmgmt.msc", true)]
    [InlineData(@"C:\docs\report.docx", false)]
    [InlineData(@"C:\docs\notes.txt", false)]
    public void Run_as_administrator_only_for_runnable_files(string path, bool admin)
    {
        Assert.Equal(admin, ResultActions.CanRunAsAdmin(File(path)));
        Assert.True(ResultActions.CanOpenWith(File(path)));
    }

    [Fact]
    public void Folders_have_no_admin_or_open_with_and_their_location_is_the_parent()
    {
        var folder = File(@"D:\Uni\Thesis", SearchGroup.Folders);
        Assert.False(ResultActions.CanRunAsAdmin(folder));
        Assert.False(ResultActions.CanOpenWith(folder));
        Assert.Equal(@"D:\Uni", ResultActions.LocationTarget(@"D:\Uni\Thesis\", folder: true));
        Assert.Equal(@"D:\", ResultActions.LocationTarget(@"D:\", folder: true));
        Assert.Equal(@"D:\Uni\a.txt", ResultActions.LocationTarget(@"D:\Uni\a.txt", folder: false)); // Files selects the file
    }

    [Fact]
    public void Settings_pages_tiles_and_notices_have_no_path()
    {
        Assert.Null(ResultActions.PathOf(new SettingsPageItem { Uri = "ms-settings:display" }));
        Assert.Null(ResultActions.PathOf(new ShortcutItem { Id = "cmd" }));
        Assert.Null(ResultActions.PathOf(PluginResult.MakeNotice("Windows Search is off")));
        Assert.False(ResultActions.CanOpenWith(PluginResult.MakeNotice("x")));
    }
}
