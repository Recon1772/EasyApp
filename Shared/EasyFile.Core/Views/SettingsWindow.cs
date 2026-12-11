using System.Windows;
using System.Windows.Controls;
using EasyFile.Services;

namespace EasyFile.Views;

/// <summary>Settings, saved to %APPDATA%\EasyFile\config.json: a sidebar of sections, one shown at a time (see <see cref="SettingsPage"/>).</summary>
public sealed class SettingsWindow : ToolWindow
{
    /// <summary>Palette entries "Settings: …".</summary>
    public static readonly (string Key, string Label)[] Sections =
    {
        ("appearance", "Theme, accent, icons, fonts, density"), ("layout", "Panes, start folders, views"),
        ("behaviour", "Confirmations and safety"), ("browsing", "Editor, archives, git, hidden files"), ("terminal", "Terminal"),
        ("editor", "Editor"), ("keys", "Keyboard shortcuts"), ("integration", "Windows integration"),
        ("privacy", "Privacy and network"), ("files", "Export / import settings"),
    };

    private static SettingsWindow? _open;
    private readonly MainWindow _main;
    private readonly SettingsPage _page;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<string, RadioButton> _nav = new();
    private readonly EasyApp.Theme.SettingsSearch _search;
    private string _shown = "";
    private readonly Button _reset;

    public static void Open(MainWindow owner, string? section = null)
    {
        if (_open == null) { _open = new SettingsWindow(owner) { Owner = owner }; _open.Closed += (_, _) => _open = null; _open.Show(); }
        _open.Activate();
        if (section != null) _open.ShowSection(section);
    }

    private SettingsWindow(MainWindow main) : base("Settings", 900, 760)
    {
        _main = main;
        Subtitle.Text = ConfigService.ConfigPath;
        _page = new SettingsPage(this, SettingsPage.FilesLook) { Imported = Close };

        _search = new EasyApp.Theme.SettingsSearch(this,
            () => _page.Sections.Select(s => new EasyApp.Theme.SettingsSearch.Page(s.Key, Pretty(s.Title), s.Panel)),
            Classify, e => ShowSection(e.Page));
        _search.ActiveChanged += on => _scroll.Content = on ? _search.Results : _page.Panel(_shown);
        // Bubbling KeyDown, so a text box that uses the keys itself gets them first.
        KeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.F or System.Windows.Input.Key.E && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            { _search.Focus(); e.Handled = true; }
        };

        var nav = new StackPanel { Width = 200, Margin = new Thickness(0, 0, 18, 0) };
        _search.Box.Margin = new Thickness(0, 0, 0, 12);
        nav.Children.Add(_search.Box);
        foreach (var (key, title, _) in _page.Sections)
        {
            var rb = new RadioButton { Style = (Style)FindResource("NavItem"), Content = Pretty(title), GroupName = "nav" };
            string k = key;
            rb.Checked += (_, _) => { if (_search.Active) _search.Clear(); ShowSection(k); };
            _nav[key] = rb;
            nav.Children.Add(rb);
        }

        var dock = new DockPanel();
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        _reset = Btn("Reset this page", (_, _) => ResetShown());
        _reset.ToolTip = "Puts this page's settings back to their defaults. Nothing is saved until you press Save.";
        DockPanel.SetDock(_reset, Dock.Left);
        bottom.Children.Add(_reset);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Btn("Cancel", (_, _) => Close()));
        buttons.Children.Add(Btn("Save", (_, _) => SaveAndApply(), primary: true));
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        DockPanel.SetDock(nav, Dock.Left);
        dock.Children.Add(nav);
        dock.Children.Add(_scroll);
        SetBody(dock);
        ShowSection(_page.Sections[0].Key);
    }

    /// <summary>"CONFIRMATIONS & SAFETY" → "Confirmations & safety".</summary>
    internal static string Pretty(string title) => title[..1] + title[1..].ToLowerInvariant();

    private void ShowSection(string key)
    {
        if (_page.Panel(key) is not { } panel) return;
        if (!_nav[key].IsChecked.GetValueOrDefault()) _nav[key].IsChecked = true; // fires ShowSection again, which then does the rest
        _shown = key;
        _reset.Visibility = SettingsPage.CanReset(key) ? Visibility.Visible : Visibility.Hidden;
        if (!_search.Active) _scroll.Content = panel;
        _scroll.ScrollToTop();
    }

    private void ResetShown()
    {
        string name = Pretty(SettingsPage.All.First(a => a.Key == _shown).Title);
        if (!Dialogs.Confirm(this, "RESET THIS PAGE", $"Put the settings on \"{name}\" back to their defaults? Nothing is saved until you press Save; Cancel keeps your settings.", "Reset"))
            return;
        _page.ResetSection(_shown);
    }

    private EasyApp.Theme.SettingsSearch.TextKind Classify(TextBlock tb) =>
        tb.Style == null ? EasyApp.Theme.SettingsSearch.TextKind.Label
        : tb.Style == FindResource("Dim") ? EasyApp.Theme.SettingsSearch.TextKind.Hint
        : tb.Style == FindResource("Header") ? EasyApp.Theme.SettingsSearch.TextKind.Header
        : EasyApp.Theme.SettingsSearch.TextKind.Label;

    private void SaveAndApply()
    {
        List<string> problems;
        try { problems = _page.Save(); }
        catch (EasyApp.Common.SettingsSaveException ex)
        {
            Dialogs.Info(this, "SETTINGS NOT SAVED", ex.Message + "\n\nYour changes are still in this window. Fix the problem, then press Save again.", error: true);
            return;
        }
        if (problems.Count > 0) Dialogs.Info(this, "SAVED, WITH PROBLEMS", string.Join("\n", problems), error: true);
        else _main.Vm.Toast("Settings saved");
        Close();
    }
}
