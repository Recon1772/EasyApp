using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Editing;
using EasyFile.Controls;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

public partial class MainWindow : Window
{
    public static readonly IValueConverter NonZeroToVisible = new CountVis(false);
    public static readonly IValueConverter ZeroToVisible = new CountVis(true);

    private static readonly bool DebugKeys = Environment.GetEnvironmentVariable("NF_DEBUG_KEYS") == "1";
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _driveTimer;
    // Drive/media/network-drive changes come in bursts (one per volume, one per message kind): handled once, 300 ms later.
    private readonly DispatcherTimer _drivesChanged;
    private readonly DispatcherTimer _sessionTimer;
    private uint _driveNotify;
    private const int WM_DRIVES_CHANGED = 0x8000 + 0x51; // WM_APP + n, from SHChangeNotifyRegister

    public MainViewModel Vm { get; }

    public MainWindow()
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        Vm = new MainViewModel { Window = this };
        DataContext = Vm;
        Core.Remote.RemoteService.Prompts = RemotePrompts.Instance;
        ThemeService.ApplyTitleBar(this);
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBox.Visibility = Visibility.Collapsed; };
        _driveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        int ticks = 0;
        _driveTimer.Tick += (_, _) =>
        {
            Vm.RefreshDrives();
            Vm.RefreshNetwork(probe: ++ticks % 8 == 0); // shares are checked about once a minute
        };
        _driveTimer.Start();
        Vm.ToastRequested += ShowToast;
        Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.SinglePane)) ApplyLayout(); };
        LeftPane.SelectionSettled += p => OnSelectionSettled(p);
        RightPane.SelectionSettled += p => OnSelectionSettled(p);
        PreviewKeyDown += Window_PreviewKeyDown;
        SourceInitialized += (_, _) =>
        {
            WindowsRecycleBin.OwnerWindow = new WindowInteropHelper(this).Handle;
            Core.Operations.ShellFileOperation.OwnerWindow = WindowsRecycleBin.OwnerWindow;
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
            _driveNotify = Interop.DriveNotifications.Register(new WindowInteropHelper(this).Handle, WM_DRIVES_CHANGED);
        };
        _drivesChanged = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _drivesChanged.Tick += (_, _) => { _drivesChanged.Stop(); Vm.DrivesChanged(); };
        // Open tabs are saved every few seconds (only when they changed), so they survive a crash.
        _sessionTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _sessionTimer.Tick += (_, _) => Vm.SaveSessionIfChanged();
        _sessionTimer.Start();
        Closing += Window_Closing;
        Closed += (_, _) =>
        {
            _sessionTimer.Stop();
            // Stop what would keep this window alive after closing (matters when EasyStart hosts us).
            _driveTimer.Stop();
            _drivesChanged.Stop();
            Interop.DriveNotifications.Unregister(_driveNotify);
            _toastTimer.Stop();
            foreach (var t in Vm.Left.Tabs.Concat(Vm.Right.Tabs)) t.Close();
            Core.Remote.RemoteService.DisconnectAll();
            _terminal?.Shutdown();
            Vm.Queue.Shutdown();
        };
        RestorePlacement();
        RegisterCommands();
        RegisterToolCommands();
        RegisterPluginCommands();
        EasyApp.Plugins.PluginHost.Changed += OnPluginsChanged;
        Closed += (_, _) => EasyApp.Plugins.PluginHost.Changed -= OnPluginsChanged;
        ApplyLayout();
        Loaded += (_, _) => Vm.Active.FocusList?.Invoke();
    }

    // ---- layout -----------------------------------------------------------------------------

    public void ApplyLayout()
    {
        var c = ConfigService.Current;
        SidebarCol.Width = c.SidebarVisible ? new GridLength(c.SidebarWidth) : new GridLength(0);
        SidebarSplitCol.Width = c.SidebarVisible ? new GridLength(8) : new GridLength(0);
        Sidebar.Visibility = SidebarSplit.Visibility = c.SidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        SidebarToggle.IsChecked = c.SidebarVisible;

        bool single = Vm.SinglePane;
        RightPane.Visibility = PaneSplit.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
        PaneSplitCol.Width = single ? new GridLength(0) : new GridLength(8);
        RightCol.Width = single ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        RightCol.MinWidth = single ? 0 : 240;
        SingleToggle.IsChecked = single;

        bool side = c.SidePanelVisible;
        SidePanel.Visibility = SideSplit.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        SideCol.Width = side ? new GridLength(c.SidePanelWidth) : new GridLength(0);
        SideSplitCol.Width = side ? new GridLength(8) : new GridLength(0);
        PreviewToggle.IsChecked = side;
        if (side) EnsureSidePanel();

        TerminalHost.Visibility = c.TerminalVisible ? Visibility.Visible : Visibility.Collapsed;
        TerminalToggle.IsChecked = c.TerminalVisible;
        if (c.TerminalVisible) EnsureTerminal();
    }

    private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (SidebarCol.ActualWidth > 0) ConfigService.Current.SidebarWidth = SidebarCol.ActualWidth;
        if (SideCol.ActualWidth > 0) ConfigService.Current.SidePanelWidth = SideCol.ActualWidth;
    }

    public void ToggleSidebar()
    {
        ConfigService.Current.SidebarVisible = !ConfigService.Current.SidebarVisible;
        ApplyLayout();
    }

    public void ToggleSidePanel(string tab)
    {
        var c = ConfigService.Current;
        if (c.SidePanelVisible && c.SidePanelTab == tab) c.SidePanelVisible = false;
        else { c.SidePanelVisible = true; c.SidePanelTab = tab; }
        ApplyLayout();
        _sidePanel?.ShowTab(c.SidePanelTab);
        UpdateSidePanel();
    }

    public void ToggleTerminal()
    {
        ConfigService.Current.TerminalVisible = !ConfigService.Current.TerminalVisible;
        ApplyLayout();
        if (ConfigService.Current.TerminalVisible) _terminal?.FocusInput();
        else Vm.Active.FocusList?.Invoke();
    }

    private SidePanel? _sidePanel;
    private TerminalBar? _terminal;

    public void TerminalSettingsChanged() => _terminal?.SettingsChanged();

    private void EnsureSidePanel()
    {
        if (_sidePanel != null) return;
        _sidePanel = new SidePanel(Vm);
        SidePanelHost.Content = _sidePanel;
        _sidePanel.ShowTab(ConfigService.Current.SidePanelTab);
        UpdateSidePanel();
    }

    private void EnsureTerminal()
    {
        if (_terminal != null) return;
        _terminal = new TerminalBar(Vm);
        TerminalHost.Content = _terminal;
    }

    private void OnSelectionSettled(PaneView p)
    {
        if (p.Vm == Vm.Active) UpdateSidePanel();
    }

    private void UpdateSidePanel()
    {
        if (!ConfigService.Current.SidePanelVisible || _sidePanel == null) return;
        var tab = Vm.Active.Active;
        var sel = Vm.Active.Targets;
        _sidePanel.Show(sel.Count == 1 ? sel[0] : null, sel.Count, tab);
    }

    // ---- toasts -----------------------------------------------------------------------------

    private void ShowToast(string message, bool error)
    {
        ToastDot.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        ToastBox.Visibility = Visibility.Visible;
        EasyApp.Theme.Announcer.Say(ToastText, message); // sets the text and lets screen readers speak it
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 7 : 3.5);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void Toast_Click(object sender, MouseButtonEventArgs e) => ToastBox.Visibility = Visibility.Collapsed;

    // ---- keyboard ---------------------------------------------------------------------------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused == null || focused == this)
        {
            // The focused row was removed (deleted, list reloaded) or a dialog closed onto it, so focus fell back to
            // the window. Without this, list keys (Del, F2, Enter, Ctrl+C) would do nothing until the list is clicked.
            Vm.Active.FocusList?.Invoke();
            focused = Keyboard.FocusedElement as DependencyObject;
        }
        bool inText = focused is TextBoxBase or PasswordBox or TextArea || focused is ComboBox { IsEditable: true };
        bool inList = PaneView.FindParent<FileListView>(focused) != null;
        // NF_DEBUG_KEYS=1 (troubleshooting only): plain typing in a text box is logged as "(typing)", never the key.
        if (DebugKeys)
        {
            bool typing = inText && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0;
            Log.Info($"key {(typing ? "(typing)" : CommandService.Format(key, Keyboard.Modifiers))} focus={focused?.GetType().Name} inText={inText} inList={inList}");
        }
        if (CommandService.TryHandle(key, Keyboard.Modifiers, inText, inList)) e.Handled = true;
    }

    // ---- window state -------------------------------------------------------------------------

    private void RestorePlacement()
    {
        var c = ConfigService.Current;
        EasyApp.Theme.TextScale.SetKeepSize(this, true); // saved size: text size zooms the content only
        Width = c.WindowWidth;
        Height = c.WindowHeight;
        if (!double.IsNaN(c.WindowLeft) && !double.IsNaN(c.WindowTop) &&
            c.WindowLeft > SystemParameters.VirtualScreenLeft - 50 && c.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            c.WindowTop > SystemParameters.VirtualScreenTop - 50 && c.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = c.WindowLeft;
            Top = c.WindowTop;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (c.WindowMaximized) WindowState = WindowState.Maximized;
        // Same monitor and size as last time; falls back to the values above if that monitor is gone.
        SourceInitialized += (_, _) => EasyApp.Theme.Placement.Restore(this, c.WindowPlacement);
    }

    public void SavePlacement()
    {
        var c = ConfigService.Current;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.Width > 0 && !double.IsInfinity(r.Left))
        {
            c.WindowLeft = r.Left; c.WindowTop = r.Top; c.WindowWidth = r.Width; c.WindowHeight = r.Height;
        }
        c.WindowMaximized = WindowState == WindowState.Maximized;
        c.WindowPlacement = EasyApp.Theme.Placement.Capture(this) ?? c.WindowPlacement;
    }

    public bool ReallyClose { get; set; }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SavePlacement();
        Vm.SaveSession();
        if (!ReallyClose && ConfigService.Current.CloseToTray && FilesHost.HasTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!ReallyClose && Vm.Queue.ActiveCount > 0 &&
            !Dialogs.Confirm(this, "TASKS RUNNING", $"{Vm.Queue.ActiveCount} background task(s) are still running. Quitting cancels them (completed parts stay).", "Quit anyway", destructive: true))
        {
            e.Cancel = true;
            return;
        }
        foreach (var j in Vm.Queue.Jobs.Where(j => j.IsActive)) j.Cancel();
        if (FilesHost.IsStandalone) FilesHost.ExitApp();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        const int WM_DEVICECHANGE = 0x0219;
        if (msg is WM_DEVICECHANGE or WM_DRIVES_CHANGED) { _drivesChanged.Stop(); _drivesChanged.Start(); }
        return IntPtr.Zero;
    }

    public void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Interop.NativeMethods.ForceForeground(new WindowInteropHelper(this).Handle);
    }

    // ---- header / strip buttons -------------------------------------------------------------

    private void Palette_Click(object sender, RoutedEventArgs e) => CommandService.Run("app.palette");
    private void Jump_Click(object sender, RoutedEventArgs e) => CommandService.Run("nav.quickJump");
    private void Search_Click(object sender, RoutedEventArgs e) => CommandService.Run("search.open");
    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void SingleToggle_Click(object sender, RoutedEventArgs e) => Vm.SinglePane = !Vm.SinglePane;
    private void PreviewToggle_Click(object sender, RoutedEventArgs e) => ToggleSidePanel(ConfigService.Current.SidePanelTab);
    private void TerminalToggle_Click(object sender, RoutedEventArgs e) => ToggleTerminal();
    private void Theme_Click(object sender, RoutedEventArgs e) => CommandService.Run("view.theme");
    private void Settings_Click(object sender, RoutedEventArgs e) => CommandService.Run("app.settings");

    private void Strip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) CommandService.Run(id);
    }

    private ContextMenu MenuOf(params (string? Title, string Id)[] items)
    {
        var m = new ContextMenu { Placement = PlacementMode.Top };
        FilesHost.UseTheme(m);
        foreach (var (title, id) in items)
        {
            if (id == "-") { m.Items.Add(new Separator()); continue; }
            var c = CommandService.Get(id);
            if (c == null) continue;
            var mi = new MenuItem { Header = title ?? c.Title, InputGestureText = c.Gesture.Split('|')[0] };
            mi.Click += (_, _) => CommandService.Safe(c);
            m.Items.Add(mi);
        }
        return m;
    }

    private void Open(ContextMenu m, object sender)
    {
        m.PlacementTarget = (UIElement)sender;
        m.IsOpen = true;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var m = MenuOf(("Folder", "file.newFolder"), ("Text file", "file.newFile"), ("Symbolic link / junction…", "file.newLink"));
        foreach (var t in MainViewModel.Templates())
        {
            var mi = new MenuItem { Header = "From template: " + Path.GetFileName(t) };
            mi.Click += (_, _) => Vm.NewFile(t);
            m.Items.Add(mi);
        }
        Open(m, sender);
    }

    private void Select_Click(object sender, RoutedEventArgs e) => Open(MenuOf(
        ("Select all", "select.all"), ("Select none", "select.none"), ("Invert selection", "select.invert"),
        ("Select by pattern…", "select.pattern"), ("Deselect by pattern…", "select.deselectPattern"), ("Select same type", "select.sameType")), sender);

    private void More_Click(object sender, RoutedEventArgs e) => Open(MenuOf(
        (null, "search.open"), (null, "archive.create"), (null, "tool.hash"), (null, "tool.compareFiles"), (null, "tool.compareFolders"),
        (null, "tool.folderSize"), (null, "tool.duplicates"), ("-", "-"),
        (null, "edit.undo"), (null, "edit.copyPath"), (null, "view.bookmark"), (null, "view.toggleHidden"), (null, "view.toggleExtensions"), (null, "tool.folderSizes"), ("-", "-"),
        (null, "terminal.open"), (null, "explorer.reveal"), (null, "shell.properties"), ("-", "-"),
        (null, "app.shortcuts"), (null, "app.settings")), sender);

    // ---- sidebar ------------------------------------------------------------------------------

    private void SideItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarItem { Query: { } q } s }) { Vm.RunQuerySearch(s.Path, q, newTab: false); return; }
        if (sender is FrameworkElement { Tag: SidebarItem it })
        {
            _ = Vm.Active.Active.NavigateAsync(it.Path);
            Vm.Active.FocusList?.Invoke();
        }
    }

    private void SideItem_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { Tag: SidebarItem it }) return;
        if (it.Query != null) Vm.RunQuerySearch(it.Path, it.Query, newTab: true); else Vm.Active.AddTab(it.Path);
    }

    private void SideItem_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SidebarItem it }) return;
        e.Handled = true;
        var m = new ContextMenu();
        FilesHost.UseTheme(m);
        void Add(string t, Action a) { var mi = new MenuItem { Header = t }; mi.Click += (_, _) => a(); m.Items.Add(mi); }
        if (it.Query is { } query)
        {
            Add("Run search", () => Vm.RunQuerySearch(it.Path, query, newTab: false));
            Add("Run in new tab", () => Vm.RunQuerySearch(it.Path, query, newTab: true));
            Add("Open folder", () => _ = Vm.Active.Active.NavigateAsync(it.Path));
            Add("Remove", () => Vm.RemoveSavedSearch(it.Name));
            m.PlacementTarget = (UIElement)sender;
            m.Placement = MenuPlacement();
            m.IsOpen = true;
            return;
        }
        if (it.RemoteId is { } rid)
        {
            Add("Connect", () => _ = Vm.Active.Active.NavigateAsync(it.Path));
            Add("Open in new tab", () => Vm.Active.AddTab(it.Path));
            Add("Edit…", () => Vm.EditRemote(rid));
            Add("Forget trusted key / certificate…", () => Vm.ForgetRemoteTrust(rid));
            Add("Remove…", () => Vm.RemoveRemote(rid));
            m.PlacementTarget = (UIElement)sender;
            m.Placement = MenuPlacement();
            m.IsOpen = true;
            return;
        }
        Add("Open", () => _ = Vm.Active.Active.NavigateAsync(it.Path));
        Add("Open in new tab", () => Vm.Active.AddTab(it.Path));
        Add("Open in other pane", () => { if (Vm.SinglePane) Vm.SinglePane = false; _ = Vm.Other.Active.NavigateAsync(it.Path); });
        if (it.Removable) Add("Remove", () => Vm.RemoveBookmark(it.Path));
        else if (NetworkPaths.ExistsNoWait(it.Path) && !NetworkPaths.IsNetwork(it.Path)) Add("Bookmark", () => Vm.AddBookmark(it.Path));
        if (NetworkPaths.IsNetwork(it.Path)) Add("Check connection", () => Vm.RefreshNetwork());
        if (it.Path == PathParser.RecycleBin) Add("Empty Recycle Bin…", Vm.EmptyRecycleBin);
        m.PlacementTarget = (UIElement)sender;
        m.Placement = MenuPlacement();
        m.IsOpen = true;
    }

    /// <summary>Sidebar items with the keyboard: Enter/Space opens, the Menu key or Shift+F10 shows the right-click menu.</summary>
    private void SideItem_KeyDown(object sender, KeyEventArgs e)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent };
        if (e.Key is (Key.Enter or Key.Space) && Keyboard.Modifiers == ModifierKeys.None) { SideItem_Click(sender, args); e.Handled = true; }
        else if (e.Key == Key.Apps || (e.Key == Key.System && e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
        {
            SideItem_RightClick(sender, args);
            e.Handled = true;
        }
    }

    /// <summary>A menu opened from the keyboard goes under its item, not wherever the mouse is.</summary>
    internal static PlacementMode MenuPlacement() =>
        InputManager.Current.MostRecentInputDevice is KeyboardDevice ? PlacementMode.Bottom : PlacementMode.MousePoint;

    /// <summary>Ctrl+F6: moves focus header → sidebar → left pane → right pane → tool strip, skipping hidden parts.</summary>
    private void FocusNextArea()
    {
        var areas = new FrameworkElement[] { HeaderBar, Sidebar, LeftPane, RightPane, ToolStrip };
        int current = Array.FindIndex(areas, a => a.IsKeyboardFocusWithin);
        for (int step = 1; step <= areas.Length; step++)
        {
            var area = areas[(current + step + areas.Length) % areas.Length];
            if (!area.IsVisible || area.ActualWidth < 1) continue;
            if (area == LeftPane || area == RightPane)
            {
                var pane = area == LeftPane ? Vm.Left : Vm.Right;
                if (pane != Vm.Active) Vm.SwitchPane(); else pane.FocusList?.Invoke();
                return;
            }
            if (FirstFocusable(area) is { } target) { Keyboard.Focus(target); return; }
        }
    }

    private static IInputElement? FirstFocusable(DependencyObject parent)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement { IsVisible: true, IsEnabled: true } ui)
            {
                if (ui.Focusable && (ui is not Control c || c.IsTabStop)) return ui;
                if (FirstFocusable(child) is { } found) return found;
            }
        }
        return null;
    }

    private void SideItem_DragOver(object sender, DragEventArgs e)
    {
        bool ok = sender is FrameworkElement { Tag: SidebarItem { Query: null, IsOffline: false } it } && NetworkPaths.ExistsNoWait(it.Path) && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
        e.Handled = true;
    }

    private void SideItem_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: SidebarItem { Query: null, IsOffline: false } it } && NetworkPaths.ExistsNoWait(it.Path) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            bool sameDrive = string.Equals(Path.GetPathRoot(files[0]), Path.GetPathRoot(it.Path), StringComparison.OrdinalIgnoreCase);
            bool move = e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) || (sameDrive && !e.KeyStates.HasFlag(DragDropKeyStates.ControlKey));
            Vm.StartCopy(files, it.Path, move);
        }
    }

    private void AddNetwork_Click(object sender, RoutedEventArgs e) => Vm.AddNetworkLocation();

    private void AddRemote_Click(object sender, RoutedEventArgs e) => Vm.AddRemote();

    // ---- jobs ---------------------------------------------------------------------------------

    private void Jobs_Click(object sender, RoutedEventArgs e) => JobsPopup.IsOpen = !JobsPopup.IsOpen;
    private void ClearJobs_Click(object sender, RoutedEventArgs e) => Vm.ClearFinishedJobs();

    private void JobPause_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileJob j } b)
        {
            if (j.IsPaused) { j.Resume(); b.Content = ""; b.ToolTip = "Pause"; }
            else { j.Pause(); b.Content = ""; b.ToolTip = "Resume"; }
        }
    }

    private void JobCancel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FileJob j }) j.Cancel();
    }

    private void JobErrors_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: FileJob j }) return;
        JobsPopup.IsOpen = false;
        var lines = j.Errors.Take(60).Select(er => (er.Path.Length > 0 ? er.Path + "\n   " : "") + er.Message);
        Dialogs.Info(this, "PROBLEMS", $"{j.Title}: {j.ErrorCount} item(s) had problems. Everything else completed.", string.Join("\n", lines) + (j.ErrorCount > 60 ? "\n…" : ""), error: true);
    }

    private sealed class CountVis : IValueConverter
    {
        private readonly bool _zero;
        public CountVis(bool zero) { _zero = zero; }
        public object Convert(object value, Type t, object p, CultureInfo c) => ((value is int i && i != 0) ^ _zero) ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
}
