using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using EasyStart.Services;
using EasyApp.Theme;
using FilesPage = EasyFile.Views.SettingsPage;
using StartConfig = EasyStart.Services.AppConfig;

namespace EasyApp.Tests;

/// <summary>Settings search (both windows), "Reset this page", and EasyStart's settings-only export/import.</summary>
public class SettingsSearchAndResetTests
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

    // ---- search ---------------------------------------------------------------------------------

    private static readonly Style HintStyle = new(typeof(TextBlock)), HeaderStyle = new(typeof(TextBlock));

    private static SettingsSearch.TextKind Classify(TextBlock tb) =>
        tb.Style == HintStyle ? SettingsSearch.TextKind.Hint
        : tb.Style == HeaderStyle ? SettingsSearch.TextKind.Header
        : SettingsSearch.TextKind.Label;

    private static CheckBox Toggle(string title, string hint)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title });
        sp.Children.Add(new TextBlock { Text = hint, Style = HintStyle });
        return new CheckBox { Content = sp };
    }

    private static List<SettingsSearch.Page> TwoPages()
    {
        var general = new StackPanel();
        general.Children.Add(new TextBlock { Text = "OPEN THE MENU ON", Style = HeaderStyle });
        general.Children.Add(new WrapPanel());
        general.Children.Add(new TextBlock { Text = "Only matters with more than one monitor.", Style = HintStyle });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = "Focus timer: work" });
        row.Children.Add(new TextBox());
        row.Children.Add(new TextBlock { Text = "min, break" });
        general.Children.Add(row);
        var hidden = Toggle("Secret switch", "Not shown now.");
        hidden.Visibility = Visibility.Collapsed;
        general.Children.Add(hidden);

        var look = new StackPanel();
        look.Children.Add(new TextBlock { Text = "EFFECTS", Style = HeaderStyle });
        look.Children.Add(Toggle("Blur behind the menu", "Adds a blur under the background."));
        look.Children.Add(Toggle("Reduce motion", "No zoom or slide animations; the blur stays."));
        look.Children.Add(new Button { Content = "Export settings…" });
        return new List<SettingsSearch.Page> { new("General", "General", general), new("Appearance", "Appearance", look) };
    }

    [Fact]
    public void Search_finds_switches_headers_and_buttons_on_every_page() => OnSta(() =>
    {
        var index = SettingsSearch.Index(TwoPages(), Classify);

        var blur = SettingsSearch.Find(index, "blur");
        Assert.Equal("Blur behind the menu", blur[0].Title);          // title match first
        Assert.Equal("Appearance", blur[0].Page);
        Assert.Equal("Adds a blur under the background.", blur[0].Description);
        Assert.Contains(blur, e => e.Title == "Reduce motion");         // also found by its description

        var monitor = Assert.Single(SettingsSearch.Find(index, "monitor"));
        Assert.Equal("Open the menu on", monitor.Title);                // header, with the hint after its pills
        Assert.Equal("General", monitor.Page);

        Assert.Single(SettingsSearch.Find(index, "export"));
        Assert.Empty(SettingsSearch.Find(index, "secret"));             // collapsed parts are left out
        Assert.Empty(SettingsSearch.Find(index, "  "));
    });

    [Fact]
    public void Search_names_a_row_by_its_first_label_and_needs_every_word() => OnSta(() =>
    {
        var index = SettingsSearch.Index(TwoPages(), Classify);
        Assert.Equal("Focus timer: work", Assert.Single(SettingsSearch.Find(index, "focus")).Title);
        Assert.Empty(SettingsSearch.Find(index, "break"));              // "min, break" is part of the row, not a setting
        Assert.Single(SettingsSearch.Find(index, "blur menu"));
        Assert.Empty(SettingsSearch.Find(index, "blur keyboard"));
    });

    private static StackPanel FilesHost()
    {
        // Own copy of Files' styles: the shared FilesHost.Resources belongs to whichever test thread loaded it first.
        var host = new StackPanel();
        host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/EasyFile.Core;component/Themes/Styles.xaml", UriKind.Relative) });
        return host;
    }

    [Fact]
    public void Search_finds_Files_settings_by_their_description() => OnSta(() =>
    {
        var host = FilesHost();
        var page = new FilesPage(host, FilesPage.FilesLook);
        var pages = page.Sections.Select(s => new SettingsSearch.Page(s.Key, s.Title, s.Panel));
        SettingsSearch.TextKind Kind(TextBlock tb) =>
            tb.Style == host.FindResource("Dim") ? SettingsSearch.TextKind.Hint
            : tb.Style == host.FindResource("Header") ? SettingsSearch.TextKind.Header
            : SettingsSearch.TextKind.Label;

        var found = SettingsSearch.Find(SettingsSearch.Index(pages, Kind), "hidden");
        var hidden = Assert.Single(found, e => e.Title == "Show hidden files");
        Assert.Equal("browsing", hidden.Page);
        Assert.Equal("Files and folders marked hidden.", hidden.Description);
    });

    // ---- descriptions -------------------------------------------------------------------------

    [Fact]
    public void Every_EasyStart_hint_is_short_and_long_ones_keep_their_text_on_hover()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EasyApp.sln"))) dir = dir.Parent;
        string xaml = File.ReadAllText(Path.Combine(dir!.FullName, "EasyStart", "Views", "SettingsWindow.xaml"));
        var hints = Regex.Matches(xaml, "Style=\"\\{StaticResource Hint\\}\" Text=\"([^\"{]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.True(hints.Count > 30);
        Assert.All(hints, h => Assert.True(h.Length <= 110, $"Hint longer than one line: {h}"));
        Assert.Contains("ToolTip=\"Off by default. Opt-in online features", xaml); // the full text moved to the tooltip
    }

    [Fact]
    public void Files_restart_settings_carry_the_restart_mark() => OnSta(() =>
    {
        var page = new FilesPage(FilesHost(), FilesPage.FilesLook);
        var layout = page.Panel("layout")!;
        var marks = Descendants(layout).OfType<Border>().Where(b => b.ToolTip as string == FilesPage.RestartText).ToList();
        Assert.Equal(3, marks.Count); // restore tabs, left and right start folder
        Assert.Empty(Descendants(page.Panel("behaviour")!).OfType<Border>().Where(b => b.ToolTip as string == FilesPage.RestartText));
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    // ---- reset ----------------------------------------------------------------------------------

    [Fact]
    public void Files_reset_puts_one_section_back_and_rebuilds_it_in_place() => OnSta(() =>
    {
        var page = new FilesPage(FilesHost(), FilesPage.FilesLook);
        var browsing = page.Panel("browsing")!;
        var behaviour = page.Panel("behaviour")!;
        CheckBox Switch(StackPanel panel, string title) =>
            panel.Children.OfType<CheckBox>().First(c => Descendants(c).OfType<TextBlock>().Any(t => t.Text == title));

        Switch(browsing, "Show hidden files").IsChecked = true;
        Switch(behaviour, "Verify copies (SHA-256 after each file)").IsChecked = true;
        var oldBehaviourSwitch = Switch(behaviour, "Verify copies (SHA-256 after each file)");

        page.ResetSection("browsing");

        Assert.Same(browsing, page.Panel("browsing"));                       // same panel: the windows keep showing it
        Assert.False(Switch(browsing, "Show hidden files").IsChecked);       // default
        Assert.Same(oldBehaviourSwitch, Switch(behaviour, "Verify copies (SHA-256 after each file)")); // other sections untouched
        Assert.True(oldBehaviourSwitch.IsChecked);
        Assert.Equal(page.Sections.Count, page.Sections.Select(s => s.Key).Distinct().Count()); // nothing added twice

        Assert.False(FilesPage.CanReset("integration"));
        Assert.False(FilesPage.CanReset("keys"));
    });

    [Fact]
    public void Every_resettable_EasyStart_page_exists()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EasyApp.sln"))) dir = dir.Parent;
        string xaml = File.ReadAllText(Path.Combine(dir!.FullName, "EasyStart", "Views", "SettingsWindow.xaml"));
        Assert.All(EasyStart.ViewModels.SettingsViewModel.ResettablePages, p => Assert.Contains($"x:Name=\"Page{p}\"", xaml));
        Assert.DoesNotContain("Advanced", EasyStart.ViewModels.SettingsViewModel.ResettablePages); // changes Windows: no reset
    }

    // ---- settings-only export / import ----------------------------------------------------------

    private static StartConfig Config(string theme, int columns, string pin)
    {
        var c = new StartConfig { Theme = theme, GridColumns = columns, Pins = new() { new PinEntry { Name = pin, Target = $"C:\\{pin}.lnk" } } };
        ConfigService.Sanitize(c);
        return c;
    }

    [Fact]
    public void Settings_export_leaves_out_data_and_import_changes_only_settings()
    {
        var other = Config("dark", 8, "Firefox");
        other.Macros.Add(new Macro { Id = "m1", Name = "Theirs" });
        var export = SettingsExport.Build(other, "2.15.0", DateTime.Now);
        var settings = export["settings"]!.AsObject();
        Assert.False(settings.ContainsKey("pins"));
        Assert.False(settings.ContainsKey("macros"));
        Assert.False(settings.ContainsKey("startAtLogin"));
        Assert.True(settings.ContainsKey("gridColumns"));

        var mine = Config("light", 6, "Notepad");
        var (result, changes) = SettingsExport.Read(export.ToJsonString(ConfigService.Json), mine);

        Assert.Equal("dark", result.Theme);
        Assert.Equal(8, result.GridColumns);
        Assert.Equal("Notepad", Assert.Single(result.Pins!).Name);     // data stays
        Assert.Empty(result.Macros);
        Assert.Contains("Grid columns", changes);
        Assert.Contains("Theme", changes);
        Assert.DoesNotContain("Pins", changes);
    }

    [Fact]
    public void Settings_import_upgrades_an_old_file_and_refuses_wrong_ones()
    {
        var mine = Config("light", 6, "Notepad");
        string old = """
            { "format": "NothingStart.settings", "version": 1,
              "settings": { "theme": "dark", "searchPlugins": { "colour": { "enabled": false } } } }
            """;
        var (result, _) = SettingsExport.Read(old, mine);
        Assert.False(result.SearchPlugins["plugin.colour"].Enabled);     // the config upgrade steps ran on it

        var wrong = Assert.Throws<InvalidDataException>(() => SettingsExport.Read("""{ "format": "nothing-settings-backup", "version": 1 }""", mine));
        Assert.Contains("nothing was changed", wrong.Message);
        var newer = Assert.Throws<InvalidDataException>(() => SettingsExport.Read("""{ "format": "NothingStart.settings", "version": 9, "settings": { "theme": "dark" } }""", mine));
        Assert.Contains("newer EasyStart", newer.Message);
        Assert.Throws<InvalidDataException>(() => SettingsExport.Read("not json", mine));
        _ = JsonSerializer.Serialize(mine, ConfigService.Json); // the current config is never changed by Read
        Assert.Equal("light", mine.Theme);
    }
}
