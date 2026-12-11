using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using EasyFile.Views;

namespace EasyApp.Tests;

/// <summary>The sidebar Settings: EasyStart's pages (checked in its XAML) and Files' SettingsPage sections.</summary>
public class SettingsLayoutTests
{
    private static void OnSta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw error;
    }

    private static string SettingsXaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EasyApp.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "EasyStart", "Views", "SettingsWindow.xaml"));
    }

    [Fact]
    public void Every_sidebar_entry_has_one_page_and_only_the_first_starts_visible()
    {
        string xaml = SettingsXaml();
        var tags = Regex.Matches(xaml, "Style=\"\\{StaticResource NavItem\\}\"[^>]*Tag=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "General", "Appearance", "StartMenu", "Search", "Productivity", "FileManager", "Keyboard", "Icons", "Privacy", "Advanced", "About" }, tags);
        var pages = Regex.Matches(xaml, "<StackPanel x:Name=\"Page(\\w+)\"([^>]*)>").ToList();
        Assert.Equal(tags, pages.Select(p => p.Groups[1].Value));
        Assert.DoesNotContain("Collapsed", pages[0].Groups[2].Value);
        Assert.All(pages.Skip(1), p => Assert.Contains("Visibility=\"Collapsed\"", p.Groups[2].Value));
    }

    [Theory]
    [InlineData("keys")]
    [InlineData("search")]
    [InlineData("aliases")]
    [InlineData("macros")]
    [InlineData("widgets")]
    [InlineData("profiles")]
    [InlineData("plugins")]
    public void Old_section_names_open_a_page_that_holds_their_header(string section)
    {
        string xaml = SettingsXaml();
        Assert.True(EasyStart.Views.SettingsWindow.Jumps.TryGetValue(section, out var j));
        int page = xaml.IndexOf($"x:Name=\"Page{j.Page}\"", StringComparison.Ordinal);
        int header = xaml.IndexOf($"x:Name=\"{j.Header}\"", StringComparison.Ordinal);
        Assert.True(page > 0 && header > page, $"{j.Header} should be inside Page{j.Page}");
        int nextPage = xaml.IndexOf("<StackPanel x:Name=\"Page", page + 1, StringComparison.Ordinal);
        Assert.True(nextPage < 0 || header < nextPage, $"{j.Header} should be inside Page{j.Page}");
    }

    [Fact]
    public void Risky_switches_live_under_Advanced()
    {
        string xaml = SettingsXaml();
        string advanced = xaml[xaml.IndexOf("x:Name=\"PageAdvanced\"", StringComparison.Ordinal)..xaml.IndexOf("x:Name=\"PageAbout\"", StringComparison.Ordinal)];
        Assert.Contains("PluginList", advanced);
        Assert.Contains("{Binding LinkScheme}", advanced);
        Assert.Contains("FilesIntegrationPanel", advanced);
        Assert.Contains("Only change them if you know why", advanced);
    }

    [Fact]
    public void Files_page_builds_one_panel_per_section_with_its_header() => OnSta(() =>
    {
        // Own copy of Files' styles: the shared FilesHost.Resources belongs to whichever test thread loaded it first.
        var host = new StackPanel();
        host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/EasyFile.Core;component/Themes/Styles.xaml", UriKind.Relative) });
        var page = new SettingsPage(host, SettingsPage.FilesLook);

        var keys = page.Sections.Select(s => s.Key).ToList();
        foreach (var k in new[] { "appearance", "layout", "behaviour", "browsing", "terminal", "editor", "keys", "privacy", "files" })
            Assert.Contains(k, keys);
        Assert.Equal(keys.Distinct().Count(), keys.Count);
        Assert.Equal(SettingsPage.All.Select(a => a.Key).Where(keys.Contains), keys); // fixed order
        foreach (var (key, title, panel) in page.Sections)
        {
            Assert.Equal(title, ((TextBlock)panel.Children[0]).Text);
            Assert.True(panel.Children.Count > 1, key + " is empty");
        }
        // Behaviour was split: safety switches stay, browsing and terminal moved out.
        Assert.Contains(Texts(page.Panel("behaviour")!), t => t.StartsWith("Verify copies", StringComparison.Ordinal));
        Assert.Contains(Texts(page.Panel("browsing")!), t => t == "Show hidden files");
        Assert.Contains(Texts(page.Panel("terminal")!), t => t == "Terminal shell");
    });

    [Fact]
    public void Files_window_palette_entries_match_the_page_sections()
    {
        var pageKeys = SettingsPage.All.Select(a => a.Key).ToList();
        Assert.Equal(pageKeys, EasyFile.Views.SettingsWindow.Sections.Select(s => s.Key));
        Assert.Equal("Confirmations & safety", EasyFile.Views.SettingsWindow.Pretty("CONFIRMATIONS & SAFETY"));
    }

    private static List<string> Texts(DependencyObject root)
    {
        var list = new List<string>();
        void Walk(object o)
        {
            if (o is TextBlock tb) list.Add(tb.Text);
            if (o is DependencyObject d)
                foreach (var c in LogicalTreeHelper.GetChildren(d)) Walk(c);
        }
        Walk(root);
        return list;
    }
}
