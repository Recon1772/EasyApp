using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EasyApp.Theme;

/// <summary>
/// Search across the pages of a Settings window (Windows 11 style): a box for the sidebar and a list of results shown in
/// place of the page. The settings are found by reading the pages themselves (section headers, switch titles, labels and
/// buttons, with the hint under each), so a new setting is searchable without being listed anywhere.
/// </summary>
public sealed class SettingsSearch
{
    public enum TextKind { Label, Header, Hint, Skip }

    /// <summary>One setting: the page it is on (key and name), its title, its one-line description and the control to jump to.</summary>
    public sealed record Entry(string Page, string PageName, string Title, string Description, FrameworkElement Target);

    /// <summary>A page to search: its key, its name in the sidebar and its root panel.</summary>
    public sealed record Page(string Key, string Name, Panel Root);

    private readonly FrameworkElement _res;
    private readonly Func<IEnumerable<Page>> _pages;
    private readonly Func<TextBlock, TextKind> _classify;
    private readonly Action<Entry> _go;
    private readonly TextBox _box;
    private readonly TextBlock _placeholder;

    /// <summary>The search box, for the top of the sidebar.</summary>
    public FrameworkElement Box { get; }

    /// <summary>The results, for the caller to show in place of the page while <see cref="Active"/> is true.</summary>
    public StackPanel Results { get; } = new() { Margin = new Thickness(0, 0, 0, 12) };

    /// <summary>True while there is a query (the results replace the page).</summary>
    public bool Active => _box.Text.Trim().Length > 0;

    /// <summary>Raised when <see cref="Active"/> may have changed: show <see cref="Results"/> or the page again.</summary>
    public event Action<bool>? ActiveChanged;

    /// <param name="resources">Resolves the window's styles and brushes.</param>
    /// <param name="pages">The pages to search; called on every search, so pages built later are found too.</param>
    /// <param name="classify">What a TextBlock is (the windows use different styles for hints and headers).</param>
    /// <param name="go">Opens a result's page; <see cref="SettingsSearch"/> then scrolls to the setting and outlines it.</param>
    public SettingsSearch(FrameworkElement resources, Func<IEnumerable<Page>> pages, Func<TextBlock, TextKind> classify, Action<Entry> go)
    {
        _res = resources;
        _pages = pages;
        _classify = classify;
        _go = go;
        _box = new TextBox { Style = (Style)resources.FindResource("BareTextBox"), VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_box, "Find a setting");
        _placeholder = new TextBlock { Text = "Find a setting", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        var glyph = new TextBlock { Text = "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        var field = new Grid();
        field.Children.Add(_placeholder);
        field.Children.Add(_box);
        var row = new DockPanel();
        DockPanel.SetDock(glyph, Dock.Left);
        row.Children.Add(glyph);
        row.Children.Add(field);
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = EasyApp.Theme.Radius.Control, Padding = new Thickness(10, 6, 10, 6), Child = row };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Box = frame;
        _box.GotKeyboardFocus += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        _box.LostKeyboardFocus += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        KeyboardNavigation.SetDirectionalNavigation(Results, KeyboardNavigationMode.Contained);
        _box.TextChanged += (_, _) => Refresh();
        _box.PreviewKeyDown += Box_PreviewKeyDown;
        Results.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Clear();
            _box.Focus();
            e.Handled = true;
        };
    }

    /// <summary>Puts the keyboard focus in the search box (Ctrl+F / Ctrl+E).</summary>
    public void Focus() { _box.Focus(); _box.SelectAll(); }

    public void Clear() => _box.Text = "";

    private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var first = Results.Children.OfType<Button>().FirstOrDefault();
        switch (e.Key)
        {
            case Key.Escape when _box.Text.Length > 0: Clear(); e.Handled = true; break;
            case Key.Enter when first != null: Open((Entry)first.Tag); e.Handled = true; break;
            case Key.Down when first != null: first.Focus(); e.Handled = true; break;
        }
    }

    private void Refresh()
    {
        _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Results.Children.Clear();
        if (Active)
        {
            var found = Find(Index(_pages(), _classify), _box.Text);
            var title = new TextBlock { Text = found.Count == 0 ? "NO SETTINGS FOUND" : "RESULTS", Style = (Style)_res.FindResource("Header"), Margin = new Thickness(0, 0, 0, 10) };
            Results.Children.Add(title);
            if (found.Count == 0)
                Results.Children.Add(Dim("Try another word, for example theme, network or shortcut."));
            foreach (var entry in found) Results.Children.Add(ResultButton(entry));
        }
        ActiveChanged?.Invoke(Active);
    }

    private TextBlock Dim(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        return t;
    }

    private Button ResultButton(Entry entry)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap });
        var line = Dim(entry.Description.Length > 0 ? $"{entry.PageName} · {entry.Description}" : entry.PageName);
        line.TextWrapping = TextWrapping.NoWrap;
        content.Children.Add(line);
        var b = new Button
        {
            Style = (Style)_res.FindResource("GhostButton"), Content = content, Tag = entry, Margin = new Thickness(0, 0, 0, 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8),
        };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{entry.Title}, {entry.PageName}");
        b.Click += (_, _) => Open(entry);
        return b;
    }

    /// <summary>Clears the search, shows the page, then scrolls to the setting, focuses it and outlines it for a moment.</summary>
    private void Open(Entry entry)
    {
        Clear();
        _go(entry);
        entry.Target.Dispatcher.BeginInvoke(() =>
        {
            entry.Target.BringIntoView(new Rect(0, -40, Math.Max(10, entry.Target.ActualWidth), entry.Target.ActualHeight + 120));
            if (entry.Target.Focusable) entry.Target.Focus();
            Highlight(entry.Target);
        }, DispatcherPriority.Loaded);
    }

    // ---- finding ----------------------------------------------------------------------------

    /// <summary>Every searchable setting on <paramref name="pages"/>, in page order. Collapsed parts of a page are left out.</summary>
    public static List<Entry> Index(IEnumerable<Page> pages, Func<TextBlock, TextKind> classify)
    {
        var list = new List<Entry>();
        foreach (var page in pages) Walk(page, page.Root, classify, list);
        return list;
    }

    private static void Walk(Page page, Panel panel, Func<TextBlock, TextKind> classify, List<Entry> list)
    {
        var kids = panel.Children.OfType<FrameworkElement>().ToList();
        for (int i = 0; i < kids.Count; i++)
        {
            var el = kids[i];
            if (el.Visibility == Visibility.Collapsed) continue;
            switch (el)
            {
                case CheckBox cb:
                    var (title, desc) = ToggleText(cb, classify);
                    if (title.Length > 0) list.Add(new Entry(page.Key, page.Name, title, desc, cb));
                    break;
                case Button { Content: string text } button:
                    list.Add(new Entry(page.Key, page.Name, text.TrimEnd('…'), "", button));
                    break;
                case TextBlock tb when classify(tb) is TextKind.Header or TextKind.Label && tb.Text.Trim().Length > 0:
                    string name = classify(tb) == TextKind.Header ? Pretty(tb.Text.Trim()) : tb.Text.Trim();
                    list.Add(new Entry(page.Key, page.Name, name, HintAfter(kids, i, classify), tb));
                    break;
                case StackPanel { Orientation: Orientation.Horizontal } row:
                    // A row like "Weather city [box]" or "work [25] min, break [5] min": only its first label names the setting.
                    if (row.Children.OfType<TextBlock>().FirstOrDefault() is { } first && classify(first) == TextKind.Label && first.Text.Trim().Length > 0)
                        list.Add(new Entry(page.Key, page.Name, first.Text.Trim(), HintAfter(kids, i, classify), row));
                    else Walk(page, row, classify, list);
                    break;
                case Panel inner:
                    Walk(page, inner, classify, list);
                    break;
                case Decorator { Child: Panel child }:
                    Walk(page, child, classify, list);
                    break;
            }
        }
    }

    /// <summary>A switch's title (its first line) and description (its first hint).</summary>
    private static (string Title, string Description) ToggleText(CheckBox cb, Func<TextBlock, TextKind> classify)
    {
        if (cb.Content is string s) return (s, "");
        if (cb.Content is not Panel p) return ("", "");
        var lines = p.Children.OfType<TextBlock>().ToList();
        string title = lines.FirstOrDefault(t => classify(t) != TextKind.Hint)?.Text.Trim() ?? "";
        string desc = lines.FirstOrDefault(t => classify(t) == TextKind.Hint)?.Text.Trim() ?? "";
        return (title, desc);
    }

    /// <summary>The hint that follows a label or header (it may come after the label's control, e.g. a row of pills).</summary>
    private static string HintAfter(List<FrameworkElement> kids, int i, Func<TextBlock, TextKind> classify)
    {
        for (int j = i + 1; j < kids.Count && j <= i + 2; j++)
        {
            if (kids[j] is TextBlock t)
                return classify(t) == TextKind.Hint ? t.Text.Trim() : "";
            if (kids[j] is CheckBox) return "";
        }
        return "";
    }

    /// <summary>"OPEN THE MENU ON" → "Open the menu on".</summary>
    private static string Pretty(string header) => header.Length == 0 ? header : header[..1] + header[1..].ToLowerInvariant();

    /// <summary>
    /// The entries containing every word of <paramref name="query"/> (in the title, description or page name), titles that
    /// contain the whole query first, then titles with every word, then the rest; at most <paramref name="max"/>.
    /// </summary>
    public static List<Entry> Find(IEnumerable<Entry> entries, string query, int max = 40)
    {
        string q = query.Trim();
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new List<Entry>();
        static bool Has(string s, string w) => s.Contains(w, StringComparison.CurrentCultureIgnoreCase);
        return entries
            .Where(e => words.All(w => Has(e.Title, w) || Has(e.Description, w) || Has(e.PageName, w)))
            .Select((e, i) => (e, i, rank: Has(e.Title, q) ? 0 : words.All(w => Has(e.Title, w)) ? 1 : 2))
            .OrderBy(x => x.rank).ThenBy(x => x.i)
            .Select(x => x.e)
            .DistinctBy(e => (e.Page, e.Title))
            .Take(max)
            .ToList();
    }

    // ---- highlight --------------------------------------------------------------------------

    /// <summary>Outlines <paramref name="target"/> in the accent colour for about 1.5 s (fades out unless motion is reduced).</summary>
    public static void Highlight(FrameworkElement target)
    {
        if (AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
        var brush = target.TryFindResource("AccentBrush") as Brush ?? Brushes.Red;
        var adorner = new OutlineAdorner(target, brush);
        layer.Add(adorner);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Motion.Reduced ? 1600 : 1100) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Motion.Reduced) { layer.Remove(adorner); return; }
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(500));
            fade.Completed += (_, _) => layer.Remove(adorner);
            adorner.BeginAnimation(UIElement.OpacityProperty, fade);
        };
        timer.Start();
    }

    private sealed class OutlineAdorner : Adorner
    {
        private readonly Pen _pen;
        public OutlineAdorner(UIElement target, Brush brush) : base(target)
        {
            _pen = new Pen(brush, 2);
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var r = new Rect(AdornedElement.RenderSize);
            r.Inflate(6, 4);
            dc.DrawRoundedRectangle(null, _pen, r, 10, 10);
        }
    }
}
