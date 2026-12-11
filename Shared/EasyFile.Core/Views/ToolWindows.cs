using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using EasyFile.Core.Hashing;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Tools;
using EasyFile.Services;
using EasyFile.ViewModels;
using IOPath = System.IO.Path;

namespace EasyFile.Views;

/// <summary>Shared look for tool windows: Doto title with the red dot, black background, Esc closes.</summary>
public abstract class ToolWindow : Window
{
    protected readonly Grid Root = new() { Margin = new Thickness(22, 16, 22, 16) };
    protected readonly TextBlock Subtitle;

    protected ToolWindow(string title, double w, double h)
    {
        FilesHost.UseTheme(this);
        Title = title;
        Width = w;
        Height = h;
        MinWidth = 420;
        MinHeight = 300;
        Style = (Style)FindResource("NfWindow");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontFamily = (FontFamily)FindResource("DotoFont"), FontSize = 24 });
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 6, 0, 0) };
        dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
        head.Children.Add(dot);
        Subtitle = new TextBlock { Style = (Style)FindResource("Dim"), Margin = new Thickness(16, 0, 0, 0), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        head.Children.Add(Subtitle);
        Root.Children.Add(head);
        Content = Root;
        ThemeService.ApplyTitleBar(this);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        // Keyboard users start on the first control (windows that focus something else do it in their own Loaded).
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    protected void SetBody(UIElement body) { Grid.SetRow(body, 1); Root.Children.Add(body); }

    protected Button Btn(string text, RoutedEventHandler click, bool primary = false)
    {
        var b = new Button { Content = text, Style = (Style)FindResource(primary ? "PrimaryButton" : "OutlineButton"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
        b.Click += click;
        return b;
    }

    protected TextBlock Header(string t, double top = 12) => new() { Text = t, Style = (Style)FindResource("Header"), FontSize = 11, Margin = new Thickness(0, top, 0, 6) };
}

// ---- checksums ------------------------------------------------------------------------------

public sealed class HashWindow : ToolWindow
{
    private readonly string _path;
    private readonly Dictionary<HashAlgo, TextBox> _boxes = new();
    private readonly TextBox _verify = new() { FontFamily = EasyApp.Theme.ThemeFonts.Mono };
    private readonly TextBlock _result = new() { FontSize = 13.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { Maximum = 1, Margin = new Thickness(0, 4, 0, 8) };
    private readonly CancellationTokenSource _cts = new();
    private Dictionary<HashAlgo, string>? _hashes;

    public HashWindow(string path) : base("Checksums", 760, 520)
    {
        _path = path;
        Subtitle.Text = IOPath.GetFileName(path) + " · " + Format.Size(new FileInfo(path).Length);
        var s = new StackPanel();
        s.Children.Add(_bar);
        foreach (HashAlgo a in Enum.GetValues(typeof(HashAlgo)))
        {
            s.Children.Add(Header(a.ToString().Replace("SHA", "SHA-"), 6));
            var row = new DockPanel();
            var copy = Btn("Copy", (_, _) => { if (_boxes[a].Text.Length > 0) FileClipboard.SetText(_boxes[a].Text); });
            copy.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(copy, Dock.Right);
            row.Children.Add(copy);
            var box = new TextBox { IsReadOnly = true, FontFamily = EasyApp.Theme.ThemeFonts.Mono, FontSize = 12, Text = "…" };
            string algo = a.ToString().Replace("SHA", "SHA-");
            System.Windows.Automation.AutomationProperties.SetName(box, algo + " hash");
            System.Windows.Automation.AutomationProperties.SetName(copy, "Copy " + algo);
            _boxes[a] = box;
            row.Children.Add(box);
            s.Children.Add(row);
        }
        s.Children.Add(Header("VERIFY AGAINST A PASTED HASH", 16));
        EasyApp.Theme.AccessibleName.Label(_verify, "Verify against a pasted hash");
        _verify.TextChanged += (_, _) => Verify();
        s.Children.Add(_verify);
        s.Children.Add(_result);
        SetBody(new ScrollViewer { Content = s, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Loaded += async (_, _) => await Compute();
        Closed += (_, _) => _cts.Cancel();
    }

    private async Task Compute()
    {
        var progress = new Progress<double>(p => _bar.Value = p);
        try
        {
            _hashes = await Task.Run(() => HashService.Compute(_path, Enum.GetValues<HashAlgo>(), progress, _cts.Token));
            foreach (var kv in _hashes) _boxes[kv.Key].Text = kv.Value;
            _bar.Visibility = Visibility.Collapsed;
            if (Clipboard.ContainsText() && HashService.Guess(HashService.Normalize(Clipboard.GetText())) != null) _verify.Text = Clipboard.GetText().Trim();
            Verify();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _result.Text = Core.ErrorText.Friendly(ex, _path); }
    }

    private void Verify()
    {
        if (_hashes == null || _verify.Text.Trim().Length == 0) { _result.Text = ""; return; }
        var match = HashService.Verify(_verify.Text, _hashes);
        if (match is HashAlgo a)
        {
            _result.Text = $"✓ MATCHES {a.ToString().Replace("SHA", "SHA-")}";
            _result.Foreground = ThemeService.Brush("OkBrush");
        }
        else
        {
            var guess = HashService.Guess(HashService.Normalize(_verify.Text));
            _result.Text = guess == null ? "✗ That does not look like an MD5 / SHA-1 / SHA-256 / SHA-512 hash." : $"✗ DOES NOT MATCH (looks like {guess.Value.ToString().Replace("SHA", "SHA-")}). The file may be corrupted or different.";
            _result.Foreground = ThemeService.Brush("AccentTextBrush");
        }
    }
}

// ---- checksums for several files ------------------------------------------------------------

public sealed class HashRow : ObservableObject
{
    private string _md5 = "…", _sha1 = "…", _sha256 = "…", _status = "";
    public required string Path { get; init; }
    public string Name => IOPath.GetFileName(Path);
    public Dictionary<HashAlgo, string>? Hashes { get; set; }
    public string Md5 { get => _md5; set => Set(ref _md5, value); }
    public string Sha1 { get => _sha1; set => Set(ref _sha1, value); }
    public string Sha256 { get => _sha256; set => Set(ref _sha256, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
}

/// <summary>MD5 / SHA-1 / SHA-256 of several files, copyable per row or all at once, and a pasted hash checked against every file.</summary>
public sealed class HashListWindow : ToolWindow
{
    private static readonly HashAlgo[] Algos = { HashAlgo.MD5, HashAlgo.SHA1, HashAlgo.SHA256 };
    private readonly List<HashRow> _rows;
    private readonly ListView _list = new();
    private readonly TextBox _verify = new() { FontFamily = EasyApp.Theme.ThemeFonts.Mono };
    private readonly TextBlock _result = new() { FontSize = 13.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { Maximum = 1, Margin = new Thickness(0, 0, 0, 8), Height = 3 };
    private readonly CancellationTokenSource _cts = new();
    private bool _done;

    public HashListWindow(IReadOnlyList<string> paths) : base("Checksums", 1150, 640)
    {
        _rows = paths.Select(p => new HashRow { Path = p }).ToList();
        Subtitle.Text = $"{paths.Count} files";
        var dock = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Top);
        dock.Children.Add(_bar);

        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var copyAll = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var a in Algos) copyAll.Children.Add(Btn($"Copy all {HashService.Label(a)}", (_, _) => CopyAll(a)));
        bottom.Children.Add(copyAll);
        bottom.Children.Add(Header("CHECK A PASTED HASH AGAINST EVERY FILE", 14));
        EasyApp.Theme.AccessibleName.Label(_verify, "Check a pasted hash against every file");
        EasyApp.Theme.AccessibleName.Label(_list, "File hashes");
        _verify.TextChanged += (_, _) => Verify();
        bottom.Children.Add(_verify);
        bottom.Children.Add(_result);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        _list.Style = (Style)FindResource("Table");
        var gv = new GridView();
        var copy = new FrameworkElementFactory(typeof(Button));
        copy.SetValue(ContentProperty, "Copy");
        copy.SetValue(StyleProperty, FindResource("GhostButton"));
        copy.SetValue(PaddingProperty, new Thickness(8, 1, 8, 1));
        copy.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if ((s as FrameworkElement)?.DataContext is HashRow { Hashes: { } h } r)
                FileClipboard.SetText(string.Join(Environment.NewLine, Algos.Select(a => $"{HashService.Label(a)}  {h[a]}  {r.Name}")));
        }));
        gv.Columns.Add(new GridViewColumn { Header = "", Width = 70, CellTemplate = new DataTemplate { VisualTree = copy } });
        gv.Columns.Add(new GridViewColumn { Header = "Name", Width = 200, DisplayMemberBinding = new Binding(nameof(HashRow.Name)) });
        gv.Columns.Add(new GridViewColumn { Header = "Match", Width = 110, DisplayMemberBinding = new Binding(nameof(HashRow.Status)) });
        // Hash columns share the width left over (by hash length), so the table never needs a sideways scroll;
        // a cut-off hash shows in full on hover, and the Copy buttons always copy the full value.
        var hashCols = new (string Header, string Prop, double Share)[] { ("MD5", nameof(HashRow.Md5), 32), ("SHA-1", nameof(HashRow.Sha1), 40), ("SHA-256", nameof(HashRow.Sha256), 64) }
            .Select(c => (Col: new GridViewColumn { Header = c.Header, Width = c.Share * 5, CellTemplate = HashCell(c.Prop) }, c.Share)).ToList();
        foreach (var c in hashCols) gv.Columns.Add(c.Col);
        _list.SizeChanged += (_, _) =>
        {
            double left = _list.ActualWidth - 70 - 200 - 110 - 40; // fixed columns, scrollbar and padding
            double total = hashCols.Sum(c => c.Share);
            foreach (var c in hashCols) c.Col.Width = Math.Max(80, left * c.Share / total);
        };
        _list.View = gv;
        _list.FontFamily = EasyApp.Theme.ThemeFonts.Mono;
        _list.ItemsSource = _rows;
        dock.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(4), Child = _list });
        SetBody(dock);
        Loaded += async (_, _) => await Compute();
        Closed += (_, _) => _cts.Cancel();
    }

    private static DataTemplate HashCell(string prop)
    {
        var t = new FrameworkElementFactory(typeof(TextBlock));
        t.SetBinding(TextBlock.TextProperty, new Binding(prop));
        t.SetBinding(ToolTipProperty, new Binding(prop));
        t.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        return new DataTemplate { VisualTree = t };
    }

    private async Task Compute()
    {
        long total = Math.Max(1, _rows.Sum(r => { try { return new FileInfo(r.Path).Length; } catch { return 0L; } })), before = 0;
        foreach (var row in _rows)
        {
            long size = 0;
            try { size = new FileInfo(row.Path).Length; } catch { }
            long start = before;
            var progress = new Progress<double>(p => _bar.Value = (start + p * size) / total);
            try
            {
                var h = await Task.Run(() => HashService.Compute(row.Path, Algos, progress, _cts.Token));
                row.Hashes = h;
                row.Md5 = h[HashAlgo.MD5];
                row.Sha1 = h[HashAlgo.SHA1];
                row.Sha256 = h[HashAlgo.SHA256];
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { row.Md5 = row.Sha1 = ""; row.Sha256 = Core.ErrorText.Friendly(ex, row.Path); }
            before += size;
        }
        _done = true;
        _bar.Visibility = Visibility.Collapsed;
        if (Clipboard.ContainsText() && HashService.Guess(HashService.Normalize(Clipboard.GetText())) != null) _verify.Text = Clipboard.GetText().Trim();
        Verify();
    }

    private void CopyAll(HashAlgo a)
    {
        if (!_done) { Subtitle.Text = "Still computing…"; return; }
        var lines = _rows.Where(r => r.Hashes != null).Select(r => HashService.SumLine(r.Hashes![a], r.Path));
        FileClipboard.SetText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
        Subtitle.Text = $"Copied {HashService.Label(a)} of {_rows.Count(r => r.Hashes != null)} files";
    }

    private void Verify()
    {
        foreach (var r in _rows) r.Status = "";
        if (!_done || _verify.Text.Trim().Length == 0) { _result.Text = ""; return; }
        var matches = _rows.Where(r => r.Hashes != null).Select(r => (Row: r, Algo: HashService.Verify(_verify.Text, r.Hashes!))).Where(m => m.Algo != null).ToList();
        foreach (var m in matches) m.Row.Status = "✓ " + HashService.Label(m.Algo!.Value);
        if (matches.Count > 0)
        {
            _result.Text = $"✓ MATCHES {string.Join(", ", matches.Select(m => m.Row.Name))}";
            _result.Foreground = ThemeService.Brush("OkBrush");
            _list.ScrollIntoView(matches[0].Row);
        }
        else
        {
            var guess = HashService.Guess(HashService.Normalize(_verify.Text));
            _result.Text = guess == null ? "✗ That does not look like an MD5 / SHA-1 / SHA-256 hash." : $"✗ NO FILE MATCHES (looks like {HashService.Label(guess.Value)}).";
            _result.Foreground = ThemeService.Brush("AccentTextBrush");
        }
    }
}

// ---- duplicates ----------------------------------------------------------------------------

public sealed class DupRow : ObservableObject
{
    private bool _marked;
    public required DuplicateFile File { get; init; }
    public required DuplicateGroup Group { get; init; }
    public required int GroupNo { get; init; }
    public bool Marked { get => _marked; set => Set(ref _marked, value); }
    public string Path => File.Path;
    public string SizeText => Format.Size(File.Size);
    public string Date => Format.Date(File.Modified);
    public string GroupText => $"#{GroupNo}  ·  {Group.Files.Count} copies of {Format.Size(Group.Size)}  ·  {Format.Size(Group.Wasted)} could be freed";
}

public sealed class DuplicatesWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<string> _roots;
    private readonly ListView _list = new();
    private readonly TextBox _min = new() { Text = "1KB", Width = 90 };
    private readonly CheckBox _hidden = new() { Content = "Include hidden", Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ObservableCollection<DupRow> _rows = new();
    private List<DuplicateGroup> _groups = new();
    private CancellationTokenSource? _cts;
    private readonly Button _stop;
    private readonly Button _delete;

    public DuplicatesWindow(MainViewModel vm, IReadOnlyList<string> roots) : base("Duplicates", 1100, 760)
    {
        _vm = vm;
        _roots = roots;
        Subtitle.Text = string.Join("  +  ", roots);
        _stop = Btn("Stop", (_, _) => _cts?.Cancel());
        _stop.IsEnabled = false;
        var dock = new DockPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(new TextBlock { Text = "Min size", Style = (Style)FindResource("Dim"), Margin = new Thickness(0, 0, 8, 0) });
        EasyApp.Theme.AccessibleName.Label(_min, "Minimum size");
        EasyApp.Theme.AccessibleName.Label(_list, "Duplicate files");
        top.Children.Add(_min);
        top.Children.Add(_hidden);
        top.Children.Add(Btn("Scan", async (_, _) => await Scan(), primary: true));
        top.Children.Add(_stop);
        top.Children.Add(Btn("Mark all but newest", (_, _) => Mark(keepNewest: true)));
        top.Children.Add(Btn("Mark all but oldest", (_, _) => Mark(keepNewest: false)));
        top.Children.Add(Btn("Unmark", (_, _) => { foreach (var r in _rows) r.Marked = false; }));
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var del = _delete = Btn("Delete marked to Recycle Bin", async (_, _) => await DeleteMarked());
        del.Style = (Style)FindResource("DangerButton");
        DockPanel.SetDock(del, Dock.Right);
        bottom.Children.Add(del);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        _list.Style = (Style)FindResource("Table");
        var gv = new GridView();
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("Marked") { Mode = BindingMode.TwoWay });
        gv.Columns.Add(new GridViewColumn { Header = "", Width = 40, CellTemplate = new DataTemplate { VisualTree = check } });
        gv.Columns.Add(new GridViewColumn { Header = "Path", Width = 720, DisplayMemberBinding = new Binding("Path") });
        gv.Columns.Add(new GridViewColumn { Header = "Size", Width = 90, DisplayMemberBinding = new Binding("SizeText") });
        gv.Columns.Add(new GridViewColumn { Header = "Modified", Width = 140, DisplayMemberBinding = new Binding("Date") });
        _list.View = gv;
        // One header per group of identical files.
        var view = new ListCollectionView(_rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DupRow.GroupText)));
        _list.ItemsSource = view;
        var head = new FrameworkElementFactory(typeof(TextBlock));
        head.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        head.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        head.SetValue(TextBlock.MarginProperty, new Thickness(6, 12, 0, 4));
        head.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        _list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = head } });
        _list.MouseDoubleClick += (_, _) => { if (_list.SelectedItem is DupRow r) ShellService.RevealInExplorer(r.Path); };
        dock.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(4), Child = _list });
        SetBody(dock);
        Loaded += async (_, _) => await Scan();
        Closed += (_, _) => _cts?.Cancel();
    }

    private async Task Scan()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        long min;
        try { min = SearchDialog.ParseSize(_min.Text) ?? 1; }
        catch (FormatException ex) { Subtitle.Text = ex.Message; return; }
        bool hidden = _hidden.IsChecked == true;
        _rows.Clear();
        var progress = new Progress<string>(s => { if (!cts.IsCancellationRequested) Subtitle.Text = s; });
        _stop.IsEnabled = true;
        try
        {
            Show(await Task.Run(() => DuplicateFinder.Find(_roots, min, hidden, progress, cts.Token)));
        }
        catch (OperationCanceledException) { if (IsLoaded) Subtitle.Text = "Stopped. Press Scan to start again."; }
        catch (Exception ex) { Subtitle.Text = Core.ErrorText.Friendly(ex); }
        finally { if (_cts == cts) _stop.IsEnabled = false; }
    }

    private void Show(List<DuplicateGroup> groups)
    {
        _groups = groups;
        _rows.Clear();
        int n = 0;
        foreach (var g in groups)
        {
            n++;
            foreach (var f in g.Files) _rows.Add(new DupRow { File = f, Group = g, GroupNo = n });
        }
        Subtitle.Text = groups.Count == 0 ? "No duplicates found." : $"{groups.Count:N0} groups · {Format.Size(groups.Sum(g => g.Wasted))} could be freed";
    }

    private void Mark(bool keepNewest)
    {
        var remove = new HashSet<string>(DuplicateFinder.PickForRemoval(_groups, keepNewest), StringComparer.OrdinalIgnoreCase);
        foreach (var r in _rows) r.Marked = remove.Contains(r.Path);
    }

    private async Task DeleteMarked()
    {
        var marked = _rows.Where(r => r.Marked).ToList();
        if (marked.Count == 0) return;
        // Never let a whole group disappear (counting only copies still listed, since earlier deletes remove rows).
        foreach (var g in marked.GroupBy(r => r.Group))
            if (g.Count() >= _rows.Count(r => r.Group == g.Key)) { Dialogs.Info(this, "KEEP ONE", "Every copy in a group is marked. Leave at least one copy unmarked in each group.", error: true); return; }
        if (!Dialogs.Confirm(this, "DELETE DUPLICATES", $"Move {marked.Count} file(s) ({Format.Size(marked.Sum(m => m.File.Size))}) to the Recycle Bin? Ctrl+Z in the main window restores them.", "Move to Recycle Bin"))
            return;
        // The scan may be old: check the kept copies (and the marked files) again before deleting anything.
        var groups = _groups;
        var paths = marked.Select(m => m.Path).ToList();
        _delete.IsEnabled = false;
        Subtitle.Text = "Checking the copies again before deleting…";
        List<string> delete, problems;
        try { (delete, problems) = await Task.Run(() => DuplicateFinder.CheckBeforeDelete(groups, paths)); }
        catch (Exception ex) { Subtitle.Text = Core.ErrorText.Friendly(ex); return; }
        finally { _delete.IsEnabled = true; }
        if (delete.Count > 0) _vm.Enqueue(DeleteJobs.Recycle(delete));
        // Rebuild so headers show the copies left; groups down to one copy drop out.
        Show(DuplicateFinder.Without(_groups, delete));
        if (problems.Count > 0)
            Dialogs.Info(this, "DELETE DUPLICATES", $"{delete.Count} file(s) moved to the Recycle Bin. Some were left alone because the folders changed since the scan:",
                string.Join("\n", problems), error: true);
    }
}
