using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Nothing OS consistency pass: shared radius tokens, crisp windows, a tooltip on every button.</summary>
public class UiConsistencyTests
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

    private static IEnumerable<(string Path, string Text)> AppXaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EasyApp.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        foreach (var root in new[] { "EasyStart", "Shared", "EasyFile" })
            foreach (var f in Directory.EnumerateFiles(Path.Combine(dir!.FullName, root), "*.xaml", SearchOption.AllDirectories))
                if (!f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    yield return (f, File.ReadAllText(f));
    }

    [Fact]
    public void Corner_radii_come_from_the_shared_scale()
    {
        // Allowed literals are shapes (half the element's height: dots, thumbs, toggle track, pill) and Icon Studio's preview stage.
        var shapes = new HashSet<string> { "1.5", "2", "3", "5", "6", "11", "15", "0,0,2,2" };
        var bad = new List<string>();
        foreach (var (path, text) in AppXaml())
            foreach (Match m in Regex.Matches(text, "CornerRadius=\"([0-9.,]+)\"|Property=\"CornerRadius\" Value=\"([0-9.,]+)\""))
            {
                string v = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!shapes.Contains(v) && !(path.EndsWith("IconStudioWindow.xaml") && v == "12"))
                    bad.Add($"{Path.GetFileName(path)}: {m.Value}");
            }
        Assert.Empty(bad);
    }

    [Fact]
    public void Mono_text_uses_the_shared_font()
    {
        var bad = AppXaml().Where(x => Regex.IsMatch(x.Text, "FontFamily=\"(Consolas|Cascadia[^\"]*)\"")).Select(x => x.Path);
        Assert.Empty(bad);
    }

    [Fact]
    public void Icon_only_buttons_in_xaml_have_a_tooltip_or_name()
    {
        var bad = new List<string>();
        foreach (var (path, text) in AppXaml())
            foreach (Match m in Regex.Matches(text, @"<(Button|ToggleButton)\b([^>]*?)(/>|>(.*?)</\1>)", RegexOptions.Singleline))
            {
                string attrs = m.Groups[2].Value, body = m.Groups[4].Value;
                if (attrs.Contains("TemplatedParent") || attrs.Contains("ToolTip") || attrs.Contains("AutomationProperties.Name") || attrs.Contains("StaticResource Swatch")) continue;
                bool hasText = Regex.IsMatch(attrs, "Content=\"[^&\"]") || Regex.IsMatch(body, "Text=\"([^&\"]|\\{Binding)") || Regex.IsMatch(body, ">\\s*[A-Za-z]");
                if (!hasText) bad.Add($"{Path.GetFileName(path)}:{text[..m.Index].Count(c => c == '\n') + 1}");
            }
        Assert.Empty(bad);
    }

    [Fact]
    public void Windows_round_layout_and_buttons_get_a_tooltip_from_their_text() => OnSta(() =>
    {
        UiDefaults.Init();
        string add = ((char)0xE710).ToString(), close = ((char)0xE711).ToString(); // Segoe Fluent icon glyphs
        var w = new Window { Width = 300, Height = 300, ShowInTaskbar = false, Left = -10000, Top = -10000, ShowActivated = false };
        w.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/EasyApp.Theme;component/Theme.xaml", UriKind.Relative) });
        var ghost = (Style)w.FindResource("GhostButton");
        var text = new Button { Style = ghost, Content = new StackPanel { Children = { new TextBlock { Text = add }, new TextBlock { Text = "_Save" } } } };
        var glyph = new Button { Style = ghost, Content = close };
        var own = new Button { Style = ghost, Content = "Go", ToolTip = "Open the folder" };
        var outline = new Button { Style = (Style)w.FindResource("OutlineButton"), Content = "Cancel" };
        w.Content = new StackPanel { Children = { text, glyph, own, outline } };
        w.Show();
        try
        {
            Assert.True(w.UseLayoutRounding, "window");
            Assert.True(text.UseLayoutRounding, "child"); // inherited
            Assert.Equal(BitmapScalingMode.HighQuality, RenderOptions.GetBitmapScalingMode(w));
            Assert.Equal("Save", text.ToolTip);
            Assert.Null(glyph.ToolTip); // nothing readable: the XAML test makes icon-only buttons set their own
            Assert.Equal("Open the folder", own.ToolTip);
            Assert.Equal("Cancel", outline.ToolTip);
        }
        finally { w.Close(); }
    });
}
