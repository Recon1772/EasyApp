using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using EasyFile.Controls;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

public partial class PaneView : UserControl
{
    public static readonly IMultiValueConverter IsActiveTab = new ActiveTabConverter();

    private PaneViewModel? _vm;
    private TabViewModel? _boundTab;
    private GridView? _grid;
    private readonly Dictionary<TabViewModel, List<string>> _savedSelection = new();
    private readonly DispatcherTimer _selTimer;

    public PaneView()
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        _selTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _selTimer.Tick += (_, _) => { _selTimer.Stop(); _vm?.Main.StatusChanged(); SelectionSettled?.Invoke(this); };
        DataContextChanged += (_, _) => Attach(DataContext as PaneViewModel);
        PreviewMouseDown += (_, e) => Activate();
        PreviewMouseMove += Pane_PreviewMouseMove;
        PreviewMouseWheel += Pane_PreviewMouseWheel;
        GotKeyboardFocus += (_, _) => Activate();
        List.SelectionChanged += (_, _) => { _selTimer.Stop(); _selTimer.Start(); };
        List.MouseDoubleClick += List_DoubleClick;
        List.PreviewMouseRightButtonUp += List_RightClick;
        List.MouseUp += List_MouseUp;
        List.PreviewMouseDown += List_PreviewMouseDown;
        List.DragOutRequested += DragOut;
        List.DragOver += List_DragOver;
        List.Drop += List_Drop;
        List.ContextMenuOpening += (_, e) => e.Handled = true; // we show our own menu
        ThemeService.ThemeChanged += () => List.Items.Refresh();
    }

    /// <summary>Raised when the selection stops changing (preview / properties panel update).</summary>
    public event Action<PaneView>? SelectionSettled;

    public PaneViewModel? Vm => _vm;
    public FileListView FileList => List;

    private void Activate()
    {
        if (_vm != null && !_vm.IsActive) _vm.Main.SetActive(_vm);
    }

    private void Attach(PaneViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= Pane_PropertyChanged;
        _vm = vm;
        if (vm == null) return;
        vm.PropertyChanged += Pane_PropertyChanged;
        UsageView.Main = vm.Main;
        vm.GetSelection = () => List.SelectedFiles;
        vm.GetFocused = () => List.FocusedFile;
        vm.SelectNames = names =>
        {
            var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            RevealIfFiltered(set);
            var items = Visible.Where(i => set.Contains(i.Name)).ToList();
            if (items.Count > 0) { List.SetSelection(items); if (List.IsKeyboardFocusWithin) List.FocusItem(items[0], select: false); }
            else _pendingSelect = set.ToList();
        };
        // Only rows the quick filter shows, so batch rename, delete and copy never act on hidden files.
        vm.SelectWhere = pred => List.SetSelection(Visible.Where(pred).ToList());
        vm.FocusList = () => { List.Focus(); List.FocusList(); };
        vm.EditPath = BeginPathEdit;
        BindTab();
    }

    private List<string>? _pendingSelect;

    private void Pane_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneViewModel.Active)) BindTab();
    }

    private void BindTab()
    {
        if (_boundTab != null)
        {
            _savedSelection[_boundTab] = List.SelectedFiles.Select(f => f.Name).ToList();
            _boundTab.PropertyChanged -= Tab_PropertyChanged;
            _boundTab.ItemsReplaced -= Tab_ItemsReplaced;
            _boundTab.ItemsMerged -= Tab_ItemsMerged;
            _boundTab.CaptureSelection = null;
        }
        foreach (var dead in _savedSelection.Keys.Where(t => !_vm!.Tabs.Contains(t)).ToList()) _savedSelection.Remove(dead);
        _boundTab = _vm?.Active;
        if (_boundTab == null) return;
        _boundTab.PropertyChanged += Tab_PropertyChanged;
        _boundTab.ItemsReplaced += Tab_ItemsReplaced;
        _boundTab.ItemsMerged += Tab_ItemsMerged;
        _boundTab.CaptureSelection = () => List.SelectedFiles.Select(f => f.Name).ToList();
        ApplyView();
        SyncFilterBox();
        if (_savedSelection.TryGetValue(_boundTab, out var names)) Restore(names, null);
        ScrollTabIntoView();
    }

    private void ScrollTabIntoView()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_boundTab != null && TabStrip.ItemContainerGenerator.ContainerFromItem(_boundTab) is FrameworkElement fe) fe.BringIntoView();
            CrumbScroll.ScrollToRightEnd();
        }, DispatcherPriority.Loaded);
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.View): ApplyView(); break;
            case nameof(TabViewModel.SortColumn):
            case nameof(TabViewModel.SortDescending): UpdateHeaders(); break;
            case nameof(TabViewModel.FilterText): if (FilterBox.Text != _boundTab?.FilterText) SyncFilterBox(); break;
            case nameof(TabViewModel.Path): Dispatcher.BeginInvoke(() => CrumbScroll.ScrollToRightEnd(), DispatcherPriority.Loaded); ApplyView(); break;
        }
    }

    private void Tab_ItemsReplaced(TabViewModel tab, IReadOnlyList<string>? select, string? focus)
    {
        if (tab != _boundTab) return;
        bool reveal = _pendingSelect != null;
        if (_pendingSelect != null) { select = _pendingSelect; _pendingSelect = null; }
        ApplyFilter();
        // Items asked for after a copy/move/extract must be visible to be selected.
        if (reveal && select != null) RevealIfFiltered(new HashSet<string>(select, StringComparer.OrdinalIgnoreCase));
        Restore(select, focus);
    }

    /// <summary>A refresh edited the rows in place: selection, scroll and focus are still right; only select new names asked for.</summary>
    private void Tab_ItemsMerged(TabViewModel tab, IReadOnlyList<string>? select)
    {
        if (tab != _boundTab) return;
        bool reveal = _pendingSelect != null;
        if (_pendingSelect != null) { select = _pendingSelect; _pendingSelect = null; }
        UpdateFilterInfo();
        if (select == null) return;
        if (reveal) RevealIfFiltered(new HashSet<string>(select, StringComparer.OrdinalIgnoreCase));
        Restore(select, select.Count > 0 ? select[0] : null);
    }

    private void Restore(IReadOnlyList<string>? names, string? focus)
    {
        if (_boundTab == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (names == null || names.Count == 0)
            {
                if (List.Items.Count > 0) List.ScrollIntoView(List.Items[0]);
                return;
            }
            var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            var items = Visible.Where(i => set.Contains(i.Name)).ToList();
            if (items.Count == 0) return;
            List.SetSelection(items);
            var f = focus != null ? items.FirstOrDefault(i => string.Equals(i.Name, focus, StringComparison.OrdinalIgnoreCase)) ?? items[0] : items[0];
            List.ScrollIntoView(f);
            if (List.IsKeyboardFocusWithin) List.FocusItem(f, select: false);
        }, DispatcherPriority.Loaded);
    }

    // ---- quick filter -----------------------------------------------------------------------

    /// <summary>Rows the list shows right now (after the quick filter).</summary>
    private IEnumerable<FileItem> Visible => List.Items.Cast<FileItem>();

    private DispatcherTimer? _filterTimer;
    private bool _syncingFilter;

    public void FocusFilter() { FilterBox.Focus(); FilterBox.SelectAll(); }

    private void FilterFrame_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FilterBox.IsKeyboardFocusWithin) return;
        FilterBox.Focus();
        FilterBox.CaretIndex = FilterBox.Text.Length;
        e.Handled = true;
    }

    private void SyncFilterBox()
    {
        _syncingFilter = true;
        FilterBox.Text = _boundTab?.FilterText ?? "";
        _syncingFilter = false;
        ApplyFilter();
    }

    /// <summary>Clears the quick filter when it hides any of these items (e.g. files just copied here), so they can be selected.</summary>
    private void RevealIfFiltered(HashSet<string> names)
    {
        if (_boundTab == null || _boundTab.FilterText.Trim().Length == 0) return;
        var visible = Visible.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!_boundTab.Items.Any(i => names.Contains(i.Name) && !visible.Contains(i.Name))) return;
        _boundTab.FilterText = "";
        _vm?.Main.Toast("Filter cleared to show the new items.");
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_syncingFilter || _boundTab == null) return;
        _boundTab.FilterText = FilterBox.Text;
        if (_filterTimer == null)
        {
            _filterTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
            _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); ApplyFilter(); };
        }
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void ApplyFilter()
    {
        _filterTimer?.Stop();
        if (_boundTab == null) return;
        var view = CollectionViewSource.GetDefaultView(_boundTab.Items);
        string text = _boundTab.FilterText.Trim();
        if (text.Length == 0)
        {
            if (view.Filter != null) view.Filter = null;
            FilterInfo.Visibility = Visibility.Collapsed;
            NoMatches.Visibility = Visibility.Collapsed;
            return;
        }
        var q = Core.Search.FileQuery.Parse(text);
        view.Filter = q.IsEmpty ? null : o => o is FileItem f && q.Matches(f.Name, f.IsContainer, f.IsDirectory ? -1 : f.Size, f.Modified);
        UpdateFilterInfo(q);
    }

    /// <summary>The "Showing x of y" line under the filter box (rows can change without the filter changing).</summary>
    private void UpdateFilterInfo(Core.Search.FileQuery? q = null)
    {
        if (_boundTab == null) return;
        string text = _boundTab.FilterText.Trim();
        if (text.Length == 0) { _vm?.Main.StatusChanged(); return; }
        q ??= Core.Search.FileQuery.Parse(text);
        int shown = List.Items.Count, total = _boundTab.Items.Count;
        FilterText.Text = $"Showing {shown:N0} of {total:N0} · {q.Describe()}";
        FilterText.ToolTip = FilterText.Text;
        FilterInfo.Visibility = Visibility.Visible;
        NoMatches.Visibility = shown == 0 && total > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool canSearch = _boundTab.IsFileSystem && !q.IsEmpty;
        foreach (var b in FilterInfo.Children.OfType<Button>()) b.Visibility = canSearch ? Visibility.Visible : Visibility.Collapsed;
        _vm?.Main.StatusChanged();
    }

    private void FilterBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (FilterBox.Text.Length > 0) FilterBox.Clear(); else _vm?.FocusList?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter) { SearchSubfolders(); e.Handled = true; }
        else if (e.Key == Key.Down) { _vm?.FocusList?.Invoke(); e.Handled = true; }
    }

    private void SearchSubfolders_Click(object sender, RoutedEventArgs e) => SearchSubfolders();

    private void SearchSubfolders()
    {
        if (_vm == null || _boundTab == null) return;
        if (!_boundTab.IsFileSystem) { _vm.Main.Toast("Searching subfolders works in a folder on disk."); return; }
        _vm.Main.RunQuerySearch(_boundTab.Path, FilterBox.Text, newTab: true);
    }

    private void SaveSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_boundTab is { IsFileSystem: true } t) PromptSaveSearch(_vm!.Main, t.Path, t.FilterText);
    }

    private void SaveQuerySearch_Click(object sender, RoutedEventArgs e)
    {
        if (_boundTab is { QueryRoot: { } root, QueryText: { } q }) PromptSaveSearch(_vm!.Main, root, q);
    }

    /// <summary>Asks for a name and saves the query as a search of <paramref name="root"/> and its subfolders.</summary>
    public static void PromptSaveSearch(MainViewModel main, string root, string query)
    {
        query = query.Trim();
        if (query.Length == 0) { main.Toast("Type a filter first, e.g. type:video size:>1GB."); return; }
        string? name = Dialogs.Input(main.Window, "SAVE SEARCH", $"Name for \"{query}\" in {root} and its subfolders. It shows in the sidebar.", query, ok: "Save",
            validate: s => s.Trim().Length == 0 ? "Type a name." : null);
        if (name != null) main.SaveSearch(name.Trim(), root, query);
    }

    // ---- view modes -------------------------------------------------------------------------

    private int _wheel;

    /// <summary>Ctrl + wheel: one step per notch through details, list, grid (up = bigger). Touchpads add up small steps.</summary>
    private void Pane_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _boundTab == null) return;
        e.Handled = true;
        _wheel += e.Delta;
        if (Math.Abs(_wheel) < 120) return;
        int step = _wheel > 0 ? 1 : -1;
        _wheel = 0;
        _boundTab.View = TabViewModel.StepView(_boundTab.View, step);
    }

    private void ApplyView()
    {
        if (_boundTab == null) return;
        string mode = _boundTab.View;
        ViewDetails.IsChecked = mode == "details";
        ViewList.IsChecked = mode == "list";
        ViewGrid.IsChecked = mode == "grid";
        EmptyTitle.Text = _boundTab.IsSearch ? "NO RESULTS" : _boundTab.IsRecycleBin ? "BIN IS EMPTY" : "EMPTY";
        if (mode == "details")
        {
            List.ItemsPanel = (ItemsPanelTemplate)FindResource("StackPanelTemplate");
            List.ItemTemplate = null;
            List.ItemContainerStyle = (Style)FindResource("DetailsRow");
            List.View = BuildGrid();
        }
        else
        {
            List.View = null;
            List.ItemContainerStyle = (Style)FindResource("ContentRow");
            List.ItemTemplate = (DataTemplate)FindResource(mode == "grid" ? "TileTemplate" : "ListTemplate");
            List.ItemsPanel = (ItemsPanelTemplate)FindResource(mode == "grid" ? "WrapPanelTemplate" : "StackPanelTemplate");
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        }
    }

    private static readonly string[] Columns = { "Name", "Size", "Modified", "Type", "Detail" };

    private GridView BuildGrid()
    {
        var tab = _boundTab!;
        string detailHeader = tab.IsRecycleBin ? "Original location" : tab.IsSearch ? "Folder / match" : tab.IsArchive ? "Packed" : tab.Location?.Kind == LocationKind.ThisPC ? "Space" : "";
        double[] defaults = { 280, 80, 130, 80, string.IsNullOrEmpty(detailHeader) ? 0 : 240 };
        double[] widths = tab.ColumnWidths is { Length: 5 } w ? w : defaults;
        if (string.IsNullOrEmpty(detailHeader)) widths[4] = 0;
        else if (widths[4] < 40) widths[4] = defaults[4];
        if (tab.Location?.Kind == LocationKind.RecycleBin && tab.ColumnWidths == null) widths[2] = 150;

        var g = new GridView { AllowsColumnReorder = false };
        for (int i = 0; i < Columns.Length; i++)
        {
            string col = Columns[i];
            var c = new GridViewColumn { Width = widths[i] };
            var header = new GridViewColumnHeader { Tag = col, Content = HeaderText(col, detailHeader) };
            header.Click += Header_Click;
            c.Header = header;
            switch (col)
            {
                case "Name": c.CellTemplate = (DataTemplate)FindResource("NameCell"); break;
                case "Size": c.CellTemplate = TextCell("SizeText", right: true); break;
                case "Modified": c.CellTemplate = TextCell("ModifiedText"); break;
                case "Type": c.CellTemplate = TextCell("TypeText"); break;
                default: c.CellTemplate = TextCell("Detail"); break;
            }
            ((INotifyPropertyChanged)c).PropertyChanged += (_, e) => { if (e.PropertyName == "ActualWidth") SaveWidthsSoon(); };
            g.Columns.Add(c);
        }
        _grid = g;
        UpdateHeaders();
        return g;
    }

    private static string HeaderText(string col, string detail) => col switch
    {
        "Modified" => "Modified",
        "Detail" => detail,
        _ => col,
    };

    private DataTemplate TextCell(string path, bool right = false)
    {
        var f = new FrameworkElementFactory(typeof(TextBlock));
        f.SetBinding(TextBlock.TextProperty, new Binding(path));
        f.SetValue(TextBlock.ForegroundProperty, FindResource("SubBrush"));
        f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        f.SetValue(TextBlock.FontSizeProperty, FindResource("SmallFontSize"));
        if (right) { f.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right); f.SetValue(TextBlock.MarginProperty, new Thickness(0, 0, 10, 0)); }
        return new DataTemplate { VisualTree = f };
    }

    private DispatcherTimer? _widthTimer;
    private void SaveWidthsSoon()
    {
        _widthTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) =>
        {
            _widthTimer!.Stop();
            if (_grid != null && _boundTab != null && _grid.Columns.Count == 5 && List.IsLoaded)
                _boundTab.ColumnWidths = _grid.Columns.Select(c => Math.Round(c.ActualWidth)).ToArray();
        }, Dispatcher);
        _widthTimer.Stop();
        _widthTimer.Start();
    }

    private void UpdateHeaders()
    {
        if (_grid == null || _boundTab == null) return;
        foreach (var c in _grid.Columns)
        {
            if (c.Header is not GridViewColumnHeader h || h.Tag is not string col) continue;
            string baseText = HeaderText(col, (h.Content as string ?? "").TrimEnd(' ', '↑', '↓'));
            h.Content = col == _boundTab.SortColumn ? baseText + (_boundTab.SortDescending ? "  ↓" : "  ↑") : baseText;
        }
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (sender is GridViewColumnHeader { Tag: string col } && _boundTab != null) _boundTab.SortBy(col);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string mode } && _boundTab != null) _boundTab.View = mode;
        ApplyView();
    }

    // ---- tabs -------------------------------------------------------------------------------

    private void NewTab_Click(object sender, RoutedEventArgs e) => _vm?.AddTab(_vm.Active.Path);

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TabViewModel t } && _vm != null) { _vm.Active = t; Activate(); }
    }

    private void Tab_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TabViewModel t } || _vm == null) return;
        if (e.ChangedButton == MouseButton.Middle) _vm.CloseTab(t);
        else if (e.ChangedButton == MouseButton.Right) { ShowTabMenu(t); e.Handled = true; }
    }

    /// <summary>Tab headers with the keyboard: Enter/Space shows the tab and focuses its list, the Menu key or Shift+F10 opens its menu.</summary>
    private void Tab_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TabViewModel t } el || _vm == null) return;
        if (e.Key is (Key.Enter or Key.Space) && Keyboard.Modifiers == ModifierKeys.None)
        {
            _vm.Active = t;
            Activate();
            _vm.FocusList?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Apps || (e.Key == Key.System && e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
        {
            ShowTabMenu(t, el);
            e.Handled = true;
        }
    }

    private void ShowTabMenu(TabViewModel t, UIElement? target = null)
    {
        var vm = _vm!;
        vm.Active = t;
        Activate();
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        if (target != null) { menu.PlacementTarget = target; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; }
        FilesHost.UseTheme(menu);
        void Add(string title, string id, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = title, IsEnabled = enabled, InputGestureText = CommandService.Get(id)?.Gesture.Split('|')[0] ?? "" };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        Add("New tab", "tab.new", () => vm.AddTab(t.IsSearch ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : t.Usage?.Root ?? t.Path, at: vm.Tabs.IndexOf(t) + 1));
        Add("Duplicate tab", "tab.duplicate", () => vm.DuplicateTab(t), !t.IsSearch);
        Add("Move to other pane", "tab.moveToOther", () => vm.Main.MoveTabToOther(t));
        menu.Items.Add(new Separator());
        Add("Close tab", "tab.close", () => vm.CloseTab(t), vm.Tabs.Count > 1);
        Add("Close other tabs", "tab.closeOthers", () => vm.CloseOthers(t), vm.Tabs.Count > 1);
        Add("Reopen closed tab", "tab.reopen", vm.ReopenClosed);
        menu.IsOpen = true;
    }

    // ---- tab drag: reorder within the strip, or drop on the other pane's strip to move it ----

    private const string TabFormat = "EasyFile.Tab";
    private Point? _tabDragStart;
    private FrameworkElement? _tabDragSource;

    private void Tab_PreviewDown(object sender, MouseButtonEventArgs e)
    {
        // Not from the close button.
        bool onClose = e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null;
        _tabDragSource = onClose ? null : sender as FrameworkElement;
        _tabDragStart = onClose ? null : e.GetPosition(this);
    }

    /// <summary>Starts dragging the tab that was pressed once the mouse moves far enough (on the whole pane, not just the tab).</summary>
    private void Pane_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_tabDragStart is not Point start) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _tabDragStart = null; return; }
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _tabDragStart = null;
        if (_tabDragSource is { Tag: TabViewModel t } fe)
            DragDrop.DoDragDrop(fe, new DataObject(TabFormat, t), DragDropEffects.Move);
        _tabDragSource = null;
    }

    private static TabViewModel? DraggedTab(DragEventArgs e) => e.Data.GetDataPresent(TabFormat) ? e.Data.GetData(TabFormat) as TabViewModel : null;

    private void Tab_DragOver(object sender, DragEventArgs e)
    {
        if (DraggedTab(e) != null) { e.Effects = DragDropEffects.Move; e.Handled = true; return; }
        // Hovering a dragged item over a tab switches to it (drop then lands in that folder).
        if (sender is FrameworkElement { Tag: TabViewModel t } && _vm != null && _vm.Active != t) _vm.Active = t;
    }

    private void Tab_Drop(object sender, DragEventArgs e)
    {
        if (DraggedTab(e) is not { } dragged || _vm == null || sender is not FrameworkElement { Tag: TabViewModel target }) return;
        e.Handled = true;
        DropTab(dragged, _vm.Tabs.IndexOf(target));
    }

    private void Strip_DragOver(object sender, DragEventArgs e)
    {
        if (DraggedTab(e) == null) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void Strip_Drop(object sender, DragEventArgs e)
    {
        if (DraggedTab(e) is not { } dragged || _vm == null) return;
        e.Handled = true;
        DropTab(dragged, _vm.Tabs.Count);
    }

    private void DropTab(TabViewModel dragged, int index)
    {
        if (_vm == null) return;
        if (dragged.Pane == _vm) _vm.MoveTab(dragged, index);
        else { _vm.TakeTab(dragged, index); _vm.Main.SetActive(_vm); }
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TabViewModel t }) _vm?.CloseTab(t);
        e.Handled = true;
    }

    // ---- navigation -------------------------------------------------------------------------

    private void Back_Click(object sender, RoutedEventArgs e) => _ = _vm?.Active.GoBackAsync();
    private void Forward_Click(object sender, RoutedEventArgs e) => _ = _vm?.Active.GoForwardAsync();
    private void Up_Click(object sender, RoutedEventArgs e) => _ = _vm?.Active.GoUpAsync();
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = _vm?.Active.RefreshAsync();
    private void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string p } && _vm != null && !p.StartsWith("search:")) _ = _vm.Active.NavigateAsync(p);
    }

    private void PathBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;
        BeginPathEdit();
        e.Handled = true;
    }

    public void BeginPathEdit()
    {
        if (_vm == null) return;
        CrumbPanel.Visibility = Visibility.Hidden;
        PathEdit.Visibility = Visibility.Visible;
        PathEdit.Text = _vm.Active.IsSearch ? "" : _vm.Active.Path;
        PathEdit.Focus();
        PathEdit.SelectAll();
    }

    private void EndPathEdit()
    {
        PathEdit.Visibility = Visibility.Collapsed;
        CrumbPanel.Visibility = Visibility.Visible;
    }

    private async void PathEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { EndPathEdit(); List.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && _vm != null)
        {
            e.Handled = true;
            string text = PathEdit.Text;
            try
            {
                if (await _vm.Active.NavigateAsync(text)) { EndPathEdit(); _vm.FocusList?.Invoke(); }
            }
            catch (Exception ex)
            {
                Log.Error($"Path box: going to a typed path ({text.Length} characters) failed", ex); // the text may hold a password (sftp://user:pass@…)
                _vm.Main.Toast(Core.ErrorText.Friendly(ex, text), error: true);
            }
        }
    }

    private void PathEdit_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndPathEdit();

    private void StopSearch_Click(object sender, RoutedEventArgs e) => _vm?.Active.SearchCts?.Cancel();
    private void Restore_Click(object sender, RoutedEventArgs e) => _vm?.Main.RestoreFromBin();
    private void EmptyBin_Click(object sender, RoutedEventArgs e) => _vm?.Main.EmptyRecycleBin();

    // ---- mouse ------------------------------------------------------------------------------

    private void List_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { _ = _vm?.Active.GoBackAsync(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { _ = _vm?.Active.GoForwardAsync(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Left && List.ItemAt(e.GetPosition(List)) == null && e.OriginalSource is not System.Windows.Controls.Primitives.Thumb
                 && FindParent<GridViewColumnHeader>((DependencyObject)e.OriginalSource) == null
                 && FindParent<System.Windows.Controls.Primitives.ScrollBar>((DependencyObject)e.OriginalSource) == null)
        {
            List.SelectedItems.Clear(); // click on empty space clears the selection
            List.Focus();
        }
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _vm == null) return;
        var item = List.ItemAt(e.GetPosition(List));
        if (item != null) _vm.Main.OpenItem(item, _vm);
        else if (FindParent<GridViewColumnHeader>((DependencyObject)e.OriginalSource) == null) _ = _vm.Active.GoUpAsync(); // double-click empty space goes up
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && _vm != null && List.ItemAt(e.GetPosition(List)) is { IsContainer: true } item)
            _vm.AddTab(item.FullPath, activate: false);
    }

    private void List_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        Activate();
        var item = List.ItemAt(e.GetPosition(List));
        if (item != null && !List.SelectedItems.Contains(item)) List.FocusItem(item);
        if (item == null) List.SelectedItems.Clear();
        e.Handled = true;
        if (_vm.Main.WindowsMenu(List.PointToScreen(e.GetPosition(List)), item != null)) return;
        var menu = ContextMenus.Build(_vm.Main, item != null);
        menu.PlacementTarget = List;
        menu.IsOpen = true;
    }

    // ---- drag and drop --------------------------------------------------------------------

    /// <summary>Drags files out as Explorer does (other programs get its drag picture and formats); plain WPF drag as fallback.</summary>
    private void DragOut(IReadOnlyList<FileItem> items)
    {
        var paths = items.Where(i => i.Source == ItemSource.FileSystem).Select(i => i.FullPath).ToArray();
        if (paths.Length == 0) return;
        const DragDropEffects all = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
        if (Window.GetWindow(this) is { } owner && Interop.ShellContextMenu.DoDragDrop(owner, paths, all) != null) return;
        DragDrop.DoDragDrop(List, new DataObject(DataFormats.FileDrop, paths), all);
    }

    private (string? Folder, string? Zip, string Inner) DropTarget(DragEventArgs e)
    {
        var tab = _vm?.Active;
        if (tab == null) return (null, null, "");
        var over = List.ItemAt(e.GetPosition(List));
        if (over is { IsDirectory: true, Source: ItemSource.FileSystem }) return (over.FullPath, null, "");
        if (over is { IsDrive: true }) return (over.FullPath, null, "");
        if (tab.IsFileSystem) return (tab.Path, null, "");
        if (tab.IsArchive && ArchiveService.CanAddTo(tab.Location!.ArchiveFile!)) return (null, tab.Location.ArchiveFile, tab.Location.ArchiveInner);
        return (null, null, "");
    }

    private static DragDropEffects DropEffectFor(DragEventArgs e, string[] sources, string target)
    {
        var ks = e.KeyStates;
        if ((ks & DragDropKeyStates.ControlKey) != 0) return DragDropEffects.Copy;
        if ((ks & DragDropKeyStates.ShiftKey) != 0) return DragDropEffects.Move;
        bool same = sources.Length > 0 && string.Equals(Path.GetPathRoot(sources[0]), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
        return same ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    private void List_DragOver(object sender, DragEventArgs e)
    {
        var (folder, zip, _) = DropTarget(e);
        e.Handled = true;
        if (folder == null && zip == null) { e.Effects = DragDropEffects.None; return; }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (folder != null && files.Any(f => PathParser.PathEquals(Path.GetDirectoryName(f) ?? "", folder) || PathParser.PathEquals(f, folder)))
            { e.Effects = DragDropEffects.None; return; }
            e.Effects = zip != null ? DragDropEffects.Copy : DropEffectFor(e, files, folder!) & e.AllowedEffects;
            if (e.Effects == DragDropEffects.None) e.Effects = DragDropEffects.Copy & e.AllowedEffects;
        }
        else if (folder != null && (e.Data.GetDataPresent("FileGroupDescriptorW") || e.Data.GetDataPresent("UniformResourceLocatorW") || e.Data.GetDataPresent(DataFormats.UnicodeText)))
            e.Effects = DragDropEffects.Copy;
        else e.Effects = DragDropEffects.None;
    }

    private void List_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_vm == null) return;
        var (folder, zip, inner) = DropTarget(e);
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                if (zip != null) { _vm.Main.Enqueue(ArchiveService.AddToZipJob(zip, files, inner, UiConflictResolver.Instance)); return; }
                if (folder == null) return;
                bool move = DropEffectFor(e, files, folder) == DragDropEffects.Move && (e.AllowedEffects & DragDropEffects.Move) != 0;
                _vm.Main.StartCopy(files, folder, move);
                e.Effects = move ? DragDropEffects.Move : DragDropEffects.Copy;
                return;
            }
            if (folder != null) DropVirtual(e.Data, folder);
        }
        catch (Exception ex)
        {
            Log.Error("Drop failed", ex);
            _vm.Main.Toast("Could not take that drop: " + ex.Message, error: true);
        }
    }

    /// <summary>Virtual files (Outlook attachments, a zip opened in Explorer, browsers) or a link saved as a .url shortcut.</summary>
    private void DropVirtual(IDataObject data, string folder)
    {
        if (VirtualFiles.IsPresent(data) && VirtualFiles.FromDrop(data) is { } com)
        {
            _vm!.Main.WriteVirtualFiles(com, folder);
            return;
        }
        string? url = data.GetData("UniformResourceLocatorW") as string ?? (data.GetData(DataFormats.UnicodeText) as string);
        if (url != null && Uri.TryCreate(url.Trim().Split('\n')[0].Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            string name = string.Concat((uri.Host + uri.AbsolutePath.Replace('/', ' ')).Trim().Split(Path.GetInvalidFileNameChars()));
            if (name.Length > 80) name = name[..80];
            string target = PathParser.MakeUnique(folder, name + ".url");
            File.WriteAllText(target, $"[InternetShortcut]\r\nURL={uri.AbsoluteUri}\r\n");
            _vm!.Main.RefreshFolders(new[] { folder }, new[] { Path.GetFileName(target) });
        }
    }

    private void Crumb_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy | DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Crumb_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: string p } && Directory.Exists(p) && e.Data.GetData(DataFormats.FileDrop) is string[] files && _vm != null)
            _vm.Main.StartCopy(files, p, DropEffectFor(e, files, p) == DragDropEffects.Move);
    }

    public static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private sealed class ActiveTabConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values.Length == 2 && ReferenceEquals(values[0], values[1]);
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}

