using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EasyApp.Common;
using EasyFile.Core.IO;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

public sealed record PaletteEntry(string Title, string Detail, string Glyph, Action Run, string? Gesture = null)
{
    public string GestureText => Gesture ?? "";
    /// <summary>What screen readers read for the row.</summary>
    public override string ToString() => Title;
}

/// <summary>Ctrl+Shift+P (every command and setting) and Ctrl+G (bookmarks, recent folders, drives): one fuzzy list.</summary>
public sealed class PaletteWindow : Window
{
    private readonly List<PaletteEntry> _all;
    private readonly Func<string, List<PaletteEntry>>? _search;
    private readonly TextBox _box = new() { Style = null, FontSize = 15, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(4, 6, 4, 6) };
    private readonly ListBox _list = new() { MaxHeight = 420 };

    /// <param name="search">Optional custom ordering (e.g. recently used first); by default entries are fuzzy-filtered.</param>
    public PaletteWindow(Window owner, string placeholder, List<PaletteEntry> entries, Func<string, List<PaletteEntry>>? search = null)
    {
        FilesHost.UseTheme(this);
        _all = entries;
        _search = search;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = 640;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = owner.Left + (owner.ActualWidth - Width) / 2;
        Top = owner.Top + 90;
        FontFamily = (FontFamily)FindResource("BodyFont");
        _box.SetResourceReference(ForegroundProperty, "FgBrush");
        _box.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");
        System.Windows.Automation.AutomationProperties.SetName(_box, "Type a command");
        System.Windows.Automation.AutomationProperties.SetName(_list, "Commands");

        var hint = new TextBlock { Text = placeholder, IsHitTestVisible = false, FontSize = 15, Margin = new Thickness(6, 6, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        _box.TextChanged += (_, _) => { hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
        var boxGrid = new Grid();
        boxGrid.Children.Add(hint);
        boxGrid.Children.Add(_box);

        _list.ItemTemplate = BuildTemplate();
        _list.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Left) Accept(); };
        var stack = new StackPanel();
        stack.Children.Add(boxGrid);
        // Screen readers: focus stays in the box while arrows move the selection, so speak the selected row.
        var live = new TextBlock { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(live, System.Windows.Automation.AutomationLiveSetting.Polite);
        stack.Children.Add(live);
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is PaletteEntry p) EasyApp.Theme.Announcer.Say(live, $"{p.Title}, {_list.SelectedIndex + 1} of {_list.Items.Count}");
        };
        var line = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        stack.Children.Add(line);
        stack.Children.Add(_list);
        var card = new Border { CornerRadius = EasyApp.Theme.Radius.Large, BorderThickness = new Thickness(1), Padding = new Thickness(12), Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "MenuBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Content = card;

        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        Loaded += (_, _) => { _box.Focus(); Filter(); };
    }

    private DataTemplate BuildTemplate()
    {
        var grid = new FrameworkElementFactory(typeof(DockPanel));
        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Glyph"));
        glyph.SetValue(TextBlock.FontFamilyProperty, FindResource("IconFont"));
        glyph.SetValue(TextBlock.WidthProperty, 26.0);
        glyph.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        grid.AppendChild(glyph);
        var gesture = new FrameworkElementFactory(typeof(TextBlock));
        gesture.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("GestureText"));
        gesture.SetValue(DockPanel.DockProperty, Dock.Right);
        gesture.SetValue(TextBlock.FontSizeProperty, 11.5);
        gesture.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        gesture.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        grid.AppendChild(gesture);
        var texts = new FrameworkElementFactory(typeof(StackPanel));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Title"));
        title.SetValue(TextBlock.FontSizeProperty, 13.5);
        texts.AppendChild(title);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Detail"));
        detail.SetValue(TextBlock.FontSizeProperty, 11.0);
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        detail.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        texts.AppendChild(detail);
        grid.AppendChild(texts);
        return new DataTemplate { VisualTree = grid };
    }

    private void Filter()
    {
        string q = _box.Text.Trim();
        var items = _search != null ? _search(q).Take(60).ToList()
            : q.Length == 0 ? _all.Take(60).ToList()
            : Fuzzy.Filter(_all, q, e => e.Title + " " + e.Detail).OrderByDescending(x => x.Score).Select(x => x.Item).Take(60).ToList();
        _list.ItemsSource = items;
        if (items.Count > 0) _list.SelectedIndex = 0;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Enter: Accept(); e.Handled = true; break;
            case Key.Down: Move(1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.PageDown: Move(8); e.Handled = true; break;
            case Key.PageUp: Move(-8); e.Handled = true; break;
        }
    }

    private void Move(int d)
    {
        if (_list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + d, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void Accept()
    {
        if (_list.SelectedItem is not PaletteEntry entry) return;
        Close();
        Owner?.Activate();
        Owner?.Dispatcher.BeginInvoke(() =>
        {
            try { entry.Run(); }
            catch (Exception ex) { Log.Error("Palette action failed", ex); }
        });
    }

    public static void ShowCommands(MainWindow owner)
    {
        var settings = SettingsWindow.Sections
            .Select(s => new PaletteEntry("Settings: " + s.Label, "Open settings at this section", "", () => SettingsWindow.Open(owner, s.Key))).ToList();
        var recent = ConfigService.Current.RecentCommands;
        // Recently used commands first, then the rest; settings sections after the commands.
        List<PaletteEntry> Search(string q)
        {
            var commands = CommandService.Search(q)
                .Select(c => new PaletteEntry(c.Title, q.Length == 0 && recent.Contains(c.Id) ? c.Category + " · recently used" : c.Category, "",
                    () => CommandService.RunFromPalette(c), c.GestureText));
            var sections = q.Length == 0 ? settings
                : Fuzzy.Filter(settings, q, e => e.Title).OrderByDescending(x => x.Score).Select(x => x.Item);
            return commands.Concat(sections).ToList();
        }
        new PaletteWindow(owner, "Type a command or setting…", new List<PaletteEntry>(), Search).Show();
    }

    public static void ShowJump(MainWindow owner)
    {
        var vm = owner.Vm;
        var entries = new List<PaletteEntry>();
        void Add(IEnumerable<SidebarItem> items, string kind)
        {
            foreach (var i in items)
                if (!entries.Any(e => string.Equals(e.Detail, i.Path, StringComparison.OrdinalIgnoreCase)))
                    entries.Add(new PaletteEntry(i.Name, i.Path, i.Glyph, () => { _ = vm.Active.Active.NavigateAsync(i.Path); vm.Active.FocusList?.Invoke(); }, kind));
        }
        Add(vm.Bookmarks, "bookmark");
        Add(vm.QuickAccess, "quick access");
        Add(vm.Drives, "drive");
        Add(vm.Network, "network");
        Add(ConfigService.Current.RecentFolders.Where(NetworkPaths.ExistsNoWait).Select(r => new SidebarItem { Name = Path.GetFileName(r.TrimEnd('\\')) is { Length: > 0 } n ? n : r, Path = r, Glyph = "" }), "recent");
        Add(vm.Places, "place");
        new PaletteWindow(owner, "Jump to a bookmark, recent folder or drive…", entries).Show();
    }
}

/// <summary>F1: every shortcut, searchable, with in-place rebinding (saved to config.json).</summary>
public sealed class ShortcutsWindow : ToolWindow
{
    private readonly TextBox _filter = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly ListView _list = new();

    public sealed class Row
    {
        public required AppCommand Command { get; init; }
        public string Category => Command.Category;
        public string Title => Command.Title;
        public string Gesture => Command.Gesture.Replace("|", "   ·   ");
        public string Changed => ConfigService.Current.KeyBindings.ContainsKey(Command.Id) ? "edited" : "";
    }

    public ShortcutsWindow() : base("Shortcuts", 860, 760)
    {
        Subtitle.Text = "Double-click a row to change its shortcut. Separate alternatives with |.";
        var dock = new DockPanel();
        DockPanel.SetDock(_filter, Dock.Top);
        _filter.TextChanged += (_, _) => Fill();
        dock.Children.Add(_filter);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        bottom.Children.Add(Btn("Reset all to defaults", (_, _) =>
        {
            if (!Dialogs.Confirm(this, "RESET", "Reset every shortcut to its default?", "Reset")) return;
            ConfigService.Current.KeyBindings.Clear();
            ConfigService.Save();
            CommandService.ReloadBindings();
            Fill();
        }));
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        _list.Style = (Style)FindResource("Table");
        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "Area", Width = 110, DisplayMemberBinding = new System.Windows.Data.Binding("Category") });
        gv.Columns.Add(new GridViewColumn { Header = "Command", Width = 360, DisplayMemberBinding = new System.Windows.Data.Binding("Title") });
        gv.Columns.Add(new GridViewColumn { Header = "Shortcut", Width = 240, DisplayMemberBinding = new System.Windows.Data.Binding("Gesture") });
        gv.Columns.Add(new GridViewColumn { Header = "", Width = 70, DisplayMemberBinding = new System.Windows.Data.Binding("Changed") });
        _list.View = gv;
        _list.MouseDoubleClick += (_, _) => Edit();
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Edit(); };
        dock.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(4), Child = _list });
        SetBody(dock);
        Loaded += (_, _) => { Fill(); _filter.Focus(); };
    }

    private void Fill()
    {
        string q = _filter.Text.Trim();
        _list.ItemsSource = CommandService.All
            .Where(c => q.Length == 0 || (c.Title + " " + c.Category + " " + c.Gesture).Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Category).ThenBy(c => c.Title).Select(c => new Row { Command = c }).ToList();
    }

    private void Edit()
    {
        if (_list.SelectedItem is not Row r) return;
        string? g = Dialogs.Input(this, "SHORTCUT", $"{r.Title}\nExamples: Ctrl+Shift+K, F11, Alt+Up. Empty removes the shortcut.", r.Command.Gesture, ok: "Save",
            validate: s => EasyApp.Theme.KeyGestures.IsValid(s) ? null : "That is not a valid key combination.");
        if (g == null) return;
        string norm = EasyApp.Theme.KeyGestures.NormalizeAll(g);
        var clash = CommandService.FindConflict(norm, r.Command);
        if (clash != null && !Dialogs.Confirm(this, "ALREADY USED", $"{norm} is used by \"{clash.Title}\". Use it here anyway? (The first matching command wins.)", "Use anyway")) return;
        if (norm == r.Command.DefaultGesture) ConfigService.Current.KeyBindings.Remove(r.Command.Id);
        else ConfigService.Current.KeyBindings[r.Command.Id] = norm;
        ConfigService.Save();
        CommandService.ReloadBindings();
        Fill();
    }
}
