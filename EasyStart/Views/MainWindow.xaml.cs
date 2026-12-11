using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using EasyStart.Interop;
using EasyStart.Search;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private IntPtr _hwnd;
    private bool _hiding;
    private int _suppressHide;   // > 0 while one of our own dialogs/menus/drags is in front
    private int _openCount;

    // Drag-to-reorder state for pinned tiles.
    private Point _dragStart;
    private PinTile? _dragItem;
    private bool _dragging;

    public MainWindow()
    {
        InitializeComponent();
        EasyApp.Theme.TextScale.SetSkip(this, true); // zooms itself to fit its monitor (ApplyZoom)
        DataContext = _vm;
        // Results arrive already sorted by group, so grouping only adds the headers (APPS, SETTINGS...).
        System.Windows.Data.CollectionViewSource.GetDefaultView(_vm.Results).GroupDescriptions
            .Add(new System.Windows.Data.PropertyGroupDescription(nameof(LaunchItem.GroupTitle)));
        SourceInitialized += (_, _) => OnSourceInitialized();
        DpiChanged += (_, _) => UpdateRegion();
        SizeChanged += (_, _) => UpdateRegion();
        ThemeService.ThemeChanged += () => { if (IsVisible) ApplyBackdrop(); else UpdateRegion(); };
        // A monitor was plugged in or out (or its resolution changed) while the menu is open: move it onto a live one.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (IsVisible) PositionOnActiveMonitor(); });
        RegisterCommands();
        _compactNow = ConfigService.Current.Layout.Compact;
        ApplyLayout(); // also sets the height
        _vm.Widgets.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(WidgetsViewModel.RowEnabled)) ApplyLayout(); };
        SetUpAnnouncements();
        // The preview follows the selected result and closes when search is left.
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.HasQuery) or nameof(MainViewModel.Mode)) UpdateSearchVisibility();
            if (!PreviewPane.IsOpen) return;
            if (!_vm.IsSearch) PreviewPane.Close();
            else if (e.PropertyName == nameof(MainViewModel.SelectedIndex)) PreviewPane.Follow(_vm.SelectedResult);
        };
    }

    // ---- Screen readers ------------------------------------------------------------------------
    // Keyboard focus stays in the search box while arrows move the selection, so the result count
    // and the selected item are spoken through a polite live region, shortly after typing stops.

    private DispatcherTimer? _announceTimer;
    private int _announcedCount = -1;

    private void SetUpAnnouncements()
    {
        _announceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        _announceTimer.Tick += (_, _) => { _announceTimer.Stop(); Announce(); };
        void Later() { _announceTimer.Stop(); _announceTimer.Start(); }
        _vm.Results.CollectionChanged += (_, _) => Later();
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.SelectedIndex) or nameof(MainViewModel.ClipIndex) or nameof(MainViewModel.Mode)) Later();
        };
    }

    private void Announce()
    {
        if (!IsVisible) { _announcedCount = -1; return; }
        System.Collections.Generic.IList<LaunchItem>? list = _vm.ShowResults ? _vm.Results : _vm.Mode == ViewMode.Clipboard ? _vm.Clips.Cast<LaunchItem>().ToList() : null;
        if (list == null) { _announcedCount = -1; return; }
        int count = list.Count(i => !i.IsNotice), index = _vm.ShowResults ? _vm.SelectedIndex : _vm.ClipIndex;
        string text = "";
        if (count != _announcedCount) text = count == 0 ? "No results" : count == 1 ? "1 result" : $"{count} results";
        _announcedCount = count;
        if (index >= 0 && index < list.Count && !list[index].IsNotice)
        {
            var item = list[index];
            string group = _vm.ShowResults ? System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(item.GroupTitle.ToLowerInvariant()) : "";
            text += (text.Length > 0 ? ". " : "") + item.Name + (group.Length > 0 ? ", " + group : "") + $", {index + 1} of {list.Count}";
        }
        if (text.Length > 0) EasyApp.Theme.Announcer.Say(LiveText, text);
    }

    private void OnSourceInitialized()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        // Tool window: never shows in Alt+Tab or the taskbar.
        long ex = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex = (ex | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));
        ApplyBackdrop();
    }

    /// <summary>Builds the visual tree once off-screen so the first real open is fast.</summary>
    public void Prewarm()
    {
        if (IsVisible) return; // opened by the user (or --show) before the pre-warm got its turn
        var sw = Stopwatch.StartNew();
        ShowActivated = false;
        Left = -20000; Top = -20000;
        Opacity = 0;
        Show();
        UpdateLayout();
        // One search too, so the first real key press doesn't pay for building the results view.
        _vm.Query = "a";
        _vm.FlushSearch();
        UpdateLayout();
        _vm.Query = "";
        UpdateLayout();
        Hide();
        ShowActivated = true;
        Log.Info($"Menu pre-warmed in {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// Once the app index has loaded (the pins are rebuilt then), one hidden open and close; see WarmUpOpen.
    /// Called before AppIndexService.Start so the first "loaded" event can't be missed.
    /// </summary>
    public void WarmUpAfterIndex()
    {
        void Once() { AppIndexService.IndexChanged -= Once; Dispatcher.BeginInvoke(WarmUpOpen, DispatcherPriority.ApplicationIdle); }
        AppIndexService.IndexChanged += Once;
    }

    /// <summary>
    /// One real open and close off-screen, without taking focus, so WPF has drawn every part of the menu (widgets,
    /// toggles, recent files, animations) before the user's first open: ~47 ms instead of 200-300 ms. It does
    /// what an open does, once (widgets read their data, plugin widgets run once). If the user opens the menu
    /// meanwhile, it is left to them.
    /// </summary>
    private async void WarmUpOpen()
    {
        try
        {
            if (IsVisible) return;
            var sw = Stopwatch.StartNew();
            int gen = ++_animGen;
            _vm.OnOpening();
            ShowActivated = false;
            Left = -20000; Top = -20000;
            Opacity = 0;
            Zoom.ScaleX = Zoom.ScaleY = ClosedScale;
            Show();
            ShowActivated = true;
            AnimateZoom(1, 1, OpenMs, OpenFadeMs, () => { if (gen == _animGen) ApplyBackdrop(); });
            PlayOpenGlyphs();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); // drawn, and refreshed after the first frame
            await Task.Delay(Math.Max(OpenMs, RippleMs) + 100);                    // the animations run to their end
            if (gen != _animGen) return; // opened or closed by the user meanwhile
            HideMenu(animate: false);
            Log.Info($"Menu warmed up (hidden open) in {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { Log.Error("Warming up the menu failed", ex); }
    }

    // ---- Open / close -------------------------------------------------------------------

    public void Toggle()
    {
        if (IsVisible && !_hiding) HideMenu();
        else ShowMenu();
    }

    public void ShowMenu()
    {
        try
        {
            var sw = Stopwatch.StartNew();
            int gen = ++_animGen;
            _hiding = false;
            CheckProfileSchedule();
            _vm.OnOpening();
            PositionOnActiveMonitor();

            // Re-opened while still closing: grow back from the current size instead of jumping.
            if (!IsVisible)
            {
                StopAnimations();
                Opacity = 0;
                Zoom.ScaleX = Zoom.ScaleY = ClosedScale;
            }
            Show();
            UpdateRegion();
            Activate();
            if (!NativeMethods.ForceForeground(_hwnd)) RetryFocus(gen);
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);

            AnimateZoom(1, 1, OpenMs, OpenFadeMs, () => { if (gen == _animGen) ApplyBackdrop(); });
            PlayOpenGlyphs();

            int n = ++_openCount;
            long key = HotkeyService.LastKeyTimestamp;
            Dispatcher.BeginInvoke(() =>
            {
                // Loaded priority runs right after the layout-and-render pass of the first frame.
                long ms = sw.ElapsedMilliseconds;
                var sinceKey = Stopwatch.GetElapsedTime(key);
                string fromKey = key != 0 && sinceKey.TotalSeconds < 2 ? $", {sinceKey.TotalMilliseconds:N0} ms after the key" : "";
                if (n <= 3 || ms > 100 || Log.Verbose) Log.Info($"Menu open #{n}: drawn in {ms} ms{fromKey}");
            }, DispatcherPriority.Loaded);
        }
        catch (Exception ex)
        {
            Log.Error("Showing the menu failed", ex);
        }
    }

    /// <summary>
    /// Windows refused the focus (another app holds the foreground lock, e.g. a full-screen game). Without it typing goes
    /// to that app and the menu never closes on a click outside, so try again a few times while this open lasts.
    /// </summary>
    private void RetryFocus(int gen)
    {
        int tries = 0;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        t.Tick += (_, _) =>
        {
            if (gen != _animGen || !IsVisible) { t.Stop(); return; }
            if (NativeMethods.ForceForeground(_hwnd))
            {
                t.Stop();
                Activate();
                Keyboard.Focus(SearchBox);
                Log.Info($"Menu got the keyboard focus on retry {tries + 1}");
                return;
            }
            if (++tries < 10) return;
            t.Stop();
            Log.Warn($"Menu opened without keyboard focus: Windows refused it (foreground window 0x{NativeMethods.GetForegroundWindow():X})");
        };
        t.Start();
    }

    public void HideMenu(bool animate = true)
    {
        if (!IsVisible || _hiding) return;
        PreviewPane.Close(); // its handler popup is a separate window
        HideToast();
        _vm.OnClosing();
        int gen = ++_animGen;
        if (!animate)
        {
            StopAnimations();
            Hide();
            return;
        }
        _hiding = true;
        AnimateZoom(ClosedScale, 0, CloseMs, CloseFadeMs, () =>
        {
            if (gen != _animGen) return; // re-opened (or closed again) since this close started
            _hiding = false;
            Hide();
        });
    }

    // ---- Zoom animation ------------------------------------------------------------------------
    // Like an app opening on macOS/iOS: the card grows out of the Start-button corner with a
    // fast start and a long soft settle, and shrinks back into that corner when it closes.

    private const double ClosedScale = 0.3;
    private const int OpenMs = 210, OpenFadeMs = 90, CloseMs = 150, CloseFadeMs = 110;
    private static readonly IEasingFunction ZoomEase = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 };
    private int _animGen;          // bumped on every open/close so stale completions are ignored

    private void AnimateZoom(double scale, double opacity, int scaleMs, int fadeMs, Action completed)
    {
        // The blur covers the whole window rectangle, not the shrinking card, so it would show
        // as a dark box around it. Blur is off while zooming and comes back once the menu is open.
        SetAccent(false);
        if (EasyApp.Theme.Motion.Reduced)
        {
            // Reduce motion: jump straight to the end state.
            StopAnimations();
            Zoom.ScaleX = Zoom.ScaleY = scale;
            Opacity = opacity;
            completed();
            return;
        }
        var dur = TimeSpan.FromMilliseconds(scaleMs);
        var zx = new DoubleAnimation(scale, dur) { EasingFunction = ZoomEase };
        zx.Completed += (_, _) => completed();
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, zx);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, dur) { EasingFunction = ZoomEase });
        BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(fadeMs)));
    }

    private void StopAnimations()
    {
        BeginAnimation(OpacityProperty, null);
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private double _designHeight = BaseHeight;
    private double _zoom = 1;

    /// <summary>
    /// Zooms the whole menu with Windows Text size, but never bigger than the monitor's work area
    /// (in DIPs, so 200 % display scaling on a small screen shrinks it to fit instead of clipping).
    /// </summary>
    private void ApplyZoom(double workWidthDip, double workHeightDip)
    {
        const double margin = 24; // 12 px each side
        double z = Math.Min(EasyApp.Theme.TextScale.Factor,
                   Math.Min((workWidthDip - margin) / DesignWidth, (workHeightDip - margin) / _designHeight));
        z = Math.Max(0.5, z);
        if (z == _zoom && Width == DesignWidth * z) return;
        _zoom = z;
        RootBorder.LayoutTransform = z == 1 ? Transform.Identity : new ScaleTransform(z, z);
        Width = DesignWidth * z;
        Height = _designHeight * z;
    }

    /// <summary>The monitor the menu opens on, per Settings > Open the menu on.</summary>
    private IntPtr MenuMonitor()
    {
        const uint Nearest = 2, Primary = 1;
        NativeMethods.GetCursorPos(out var pt);
        switch (ConfigService.Current.MenuMonitor)
        {
            case "primary":
                return NativeMethods.MonitorFromPoint(default, Primary); // (0,0) is always on the main monitor
            case "active":
                // The window or taskbar used last (clicking a taskbar makes it the foreground window).
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != _hwnd) return NativeMethods.MonitorFromWindow(fg, Nearest);
                break;
        }
        return NativeMethods.MonitorFromPoint(pt, Nearest);
    }

    /// <summary>Places the menu bottom-left, above the taskbar, on the chosen monitor (see <see cref="MenuMonitor"/>).</summary>
    private void PositionOnActiveMonitor()
    {
        IntPtr mon = MenuMonitor();
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return;
        uint dpi = 96;
        try { NativeMethods.GetDpiForMonitor(mon, 0, out dpi, out _); } catch { }
        double s = dpi / 96.0;
        var wa = mi.rcWork;
        UpdateCompact((wa.Right - wa.Left) / s, (wa.Bottom - wa.Top) / s);
        ApplyZoom((wa.Right - wa.Left) / s, (wa.Bottom - wa.Top) / s);
        int h = (int)Math.Round(Height * s);
        int margin = (int)Math.Round(12 * s);
        int x = wa.Left + margin;
        int y = Math.Max(wa.Top, wa.Bottom - h - margin);
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_suppressHide > 0) return;
        HideMenu();
    }

    // ---- Backdrop (blur) --------------------------------------------------------------------

    /// <summary>
    /// Optional blur behind the 96 % black background, via SetWindowCompositionAttribute
    /// (blur-behind accent). The blur covers the whole window rectangle, so a rounded window
    /// region clips it to the 20 px card shape.
    /// </summary>
    private void ApplyBackdrop()
    {
        SetAccent(BlurOn);
        UpdateRegion();
    }

    // No blur in high contrast: the window gets the solid high contrast background.
    private static bool BlurOn => ConfigService.Current.BlurBehind && !EasyApp.Theme.Palette.HighContrast;

    private void SetAccent(bool blur)
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var accent = new NativeMethods.AccentPolicy { AccentState = blur ? 3 /* ACCENT_ENABLE_BLURBEHIND */ : 0 };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new NativeMethods.WindowCompositionAttributeData { Attribute = 19 /* WCA_ACCENT_POLICY */, Data = ptr, SizeOfData = size };
                NativeMethods.SetWindowCompositionAttribute(_hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch (Exception ex)
        {
            Log.Warn($"Blur not available: {ex.Message}");
        }
    }

    private void UpdateRegion()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!BlurOn)
        {
            NativeMethods.SetWindowRgn(_hwnd, IntPtr.Zero, true);
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) { w = (int)(Width * dpi.DpiScaleX); h = (int)(Height * dpi.DpiScaleY); }
        int r = (int)Math.Round(40 * _zoom * dpi.DpiScaleX); // ellipse diameter = 2 x 20 px radius, zoomed with the menu
        IntPtr rgn = NativeMethods.CreateRoundRectRgn(0, 0, w + 1, h + 1, r, r);
        // The system owns the region after SetWindowRgn succeeds; do not delete it.
        if (NativeMethods.SetWindowRgn(_hwnd, rgn, true) == 0) NativeMethods.DeleteObject(rgn);
    }

    // ---- Settings hooks -------------------------------------------------------------------

    public void ApplySettings()
    {
        _vm.ApplySettings();
        RegisterWorkspaceOpenCommands(); // an import may bring other workspaces and macros
        RegisterMacroCommands();
        RegisterProfileCommands();
        _compactNow = ConfigService.Current.Layout.Compact;
        ApplyLayout();
        if (IsVisible) PositionOnActiveMonitor();
        ApplyBackdrop();
    }

    public void SaveState() => _vm.SaveNotes();

    /// <summary>Settings import: replaces the notes and saves them.</summary>
    public void ReplaceNotes(string text)
    {
        _vm.Notes = text;
        _vm.SaveNotes();
    }

    public void SetQuery(string text)
    {
        _vm.Query = text;
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    // ---- Keyboard -------------------------------------------------------------------------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Keys that act on the results (Enter, arrows, shortcuts) see the results for what is in the box now;
        // plain typing doesn't wait, so fast typing still shares one search.
        bool typing = Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift
            && e.Key is not (Key.Enter or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Escape or Key.Tab or Key.System)
            && e.Key is not (>= Key.F1 and <= Key.F24);
        if (!typing) _vm.FlushSearch();
        if (e.Key == Key.Escape)
        {
            if (PreviewPane.IsOpen) { ClosePreview(); e.Handled = true; return; }
            // Notes types Tab as text, so Esc is the keyboard way out of it: first back to search, then close as usual.
            if (Keyboard.FocusedElement == NotesBox) { SearchBox.Focus(); e.Handled = true; return; }
            if (_vm.HasQuery) _vm.Query = "";
            else if (_vm.IsAllApps || _vm.IsClipboard || _vm.IsCommands) _vm.Mode = ViewMode.Home;
            else HideMenu();
            SearchBox.Focus();
            e.Handled = true;
            return;
        }

        // Custom and built-in shortcuts (Ctrl+Shift+P and friends). Only Ctrl/Alt/Win combos and F-keys reach here.
        // In another text box (Notes) the keys belong to the text, except the few that work everywhere.
        bool inTextBox = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase box && box != SearchBox;
        if (CommandService.TryHandle(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, inTextBox))
        {
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement == NotesBox) return;

        if (_vm.IsClipboard)
        {
            switch (e.Key)
            {
                case Key.Down: _vm.MoveClip(1); ScrollClip(); e.Handled = true; break;
                case Key.Up: _vm.MoveClip(-1); ScrollClip(); e.Handled = true; break;
                case Key.PageDown: _vm.MoveClip(6); ScrollClip(); e.Handled = true; break;
                case Key.PageUp: _vm.MoveClip(-6); ScrollClip(); e.Handled = true; break;
                case Key.Enter:
                    if (_vm.SelectedClip is { } clip) UseClip(clip, copyOnly: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                    e.Handled = true;
                    break;
                case var _ when IsMenuKey(e) && _vm.SelectedClip is { } menuClip:
                    ShowClipMenu(menuClip, ClipsList.ItemContainerGenerator.ContainerFromItem(menuClip) as UIElement ?? ClipsList);
                    e.Handled = true;
                    break;
            }
            return;
        }

        if (_vm.IsHome && Keyboard.Modifiers == ModifierKeys.None && MovePinFocus(e.Key))
        {
            e.Handled = true;
            return;
        }

        if (_vm.ShowResults)
        {
            switch (e.Key)
            {
                case Key.Down: _vm.MoveSelection(1); ScrollSelection(); MarkArrowed(); e.Handled = true; break;
                case Key.Up: _vm.MoveSelection(-1); ScrollSelection(); MarkArrowed(); e.Handled = true; break;
                case Key.PageDown: _vm.MoveSelection(6); ScrollSelection(); MarkArrowed(); e.Handled = true; break;
                case Key.PageUp: _vm.MoveSelection(-6); ScrollSelection(); MarkArrowed(); e.Handled = true; break;
                // Ctrl+Enter / Ctrl+Shift+Enter are commands (open location, run as administrator), handled above;
                // when they can't run for this result, the key does nothing rather than opening it.
                case Key.Enter when !Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                    var item = _vm.SelectedResult ?? _vm.Results.FirstOrDefault();
                    if (item is ClipItem c) UseClip(c, copyOnly: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                    else if (item != null) Launch(item);
                    e.Handled = true;
                    break;
                case var _ when IsMenuKey(e) && ShowSelectedResultMenu():
                    e.Handled = true;
                    break;
                // Right arrow with the caret at the end of the query, or Tab after moving through the results: the actions menu.
                case Key.Right when _vm.IsSearch && Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement == SearchBox
                                    && SearchBox.CaretIndex == SearchBox.Text.Length && SearchBox.SelectionLength == 0 && ShowSelectedResultMenu():
                    e.Handled = true;
                    break;
                case Key.Tab when _vm.IsSearch && Keyboard.Modifiers == ModifierKeys.None && IsArrowed && ShowSelectedResultMenu():
                    e.Handled = true;
                    break;
            }
        }
    }

    /// <summary>
    /// Arrow keys on Home: Down from the search box goes to the first pin; on a pin they move through the grid,
    /// and Up from the top row goes back to the search box. False when the key isn't for the grid.
    /// </summary>
    private bool MovePinFocus(Key key)
    {
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down) || _vm.Pinned.Count == 0) return false;
        if (Keyboard.FocusedElement == SearchBox) return key == Key.Down && FocusPin(0);
        if ((Keyboard.FocusedElement as FrameworkElement)?.DataContext is not PinTile tile) return false;
        int i = _vm.Pinned.IndexOf(tile), count = _vm.Pinned.Count, cols = Math.Max(1, _vm.GridColumns);
        if (i < 0) return false;
        int next = key switch { Key.Left => i - 1, Key.Right => i + 1, Key.Up => i - cols, _ => i + cols };
        if (next < 0) { if (key == Key.Up) SearchBox.Focus(); return true; }
        // Down from a row above a shorter last row lands on the last pin.
        if (next >= count) next = key == Key.Down && i / cols < (count - 1) / cols ? count - 1 : i;
        FocusPin(next);
        return true;
    }

    /// <summary>Puts the keyboard focus on the pin at this position on the current page.</summary>
    private bool FocusPin(int index)
    {
        if (index < 0 || index >= _vm.Pinned.Count) return false;
        PinnedList.UpdateLayout();
        if (PinnedList.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter cp) return false;
        cp.ApplyTemplate();
        if (cp.ContentTemplate?.FindName("TileBd", cp) is not FrameworkElement tile) return false;
        tile.BringIntoView();
        return tile.Focus();
    }

    // The query the user last moved through the results with an arrow key. While the query is still the
    // same, Tab opens the selected result's actions instead of leaving the search box.
    private string? _arrowedQuery;

    private void MarkArrowed() => _arrowedQuery = _vm.Query;

    private void TogglePreview()
    {
        if (PreviewPane.IsOpen) { ClosePreview(); return; }
        if (_vm.SelectedResult is not { } item) return;
        PreviewPane.Open(item);
        EasyApp.Theme.Announcer.Say(LiveText, "Preview of " + item.Name + ". Esc closes it.");
    }

    private void ClosePreview()
    {
        if (!PreviewPane.IsOpen) return;
        PreviewPane.Close();
        if (IsVisible) EasyApp.Theme.Announcer.Say(LiveText, "Preview closed");
    }

    private bool IsArrowed => _arrowedQuery != null && _arrowedQuery == _vm.Query && _vm.SelectedResult is { IsNotice: false };

    /// <summary>Opens the selected result's actions (a clip: its own menu) under its row. False when nothing is selected.</summary>
    private bool ShowSelectedResultMenu()
    {
        _vm.FlushSearch();
        if (_vm.SelectedResult is not { IsNotice: false } selected) return false;
        ScrollSelection();
        ResultsList.UpdateLayout();
        if (ResultsList.ItemContainerGenerator.ContainerFromItem(selected) is not FrameworkElement row) return false;
        if (selected is ClipItem clip) { ShowClipMenu(clip, row); return true; }
        var menu = ResultMenu(selected);
        // Keyboard users land on the first action.
        menu.Opened += (_, _) => (menu.Items[0] as MenuItem)?.Focus();
        ShowContextMenu(menu, row);
        return true;
    }

    /// <summary>The Menu key or Shift+F10: open the focused item's right-click menu.</summary>
    private static bool IsMenuKey(KeyEventArgs e) =>
        e.Key == Key.Apps || (e.Key == Key.System && e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);

    /// <summary>Stand-in mouse args so keyboard actions can reuse the click handlers (they only set Handled).</summary>
    private static MouseButtonEventArgs KeyboardMouseArgs() =>
        new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent };

    /// <summary>Focusable tiles, rows, chips and cards: Enter/Space does what a click does, the Menu key what a right-click does.</summary>
    private async void Item_KeyDown(object sender, KeyEventArgs e)
    {
        bool activate = e.Key is (Key.Enter or Key.Space) && Keyboard.Modifiers == ModifierKeys.None;
        bool menu = IsMenuKey(e);
        if (!activate && !menu) return;
        e.Handled = true;
        var el = (FrameworkElement)sender;
        var args = KeyboardMouseArgs();

        if (sender == AddFolderChip) { if (activate) AddFolder_Click(el, args); return; }
        if (sender == PageTitleText) { if (activate) RenameGroupDialog(_vm.PageIndex); else PageTitle_RightClick(el, args); return; }
        switch (el.DataContext)
        {
            case PinTile tile:
                if (activate) Launch(tile); else await ShowTileMenuLogged(tile, el, atMouse: false);
                break;
            case AppEntry: if (activate) AppRow_Click(el, args); else App_RightClick(el, args); break;
            case FolderItem: if (activate) Folder_Click(el, args); else Folder_RightClick(el, args); break;
            case RecentItem: if (activate) Recent_Click(el, args); else Recent_RightClick(el, args); break;
            case PageDot: if (activate) PageDot_Click(el, args); break;
            case WeatherWidget: if (activate) Weather_Click(el, args); break;
        }
    }

    private void ScrollSelection()
    {
        if (_vm.SelectedResult is { } r) ResultsList.ScrollIntoView(r);
    }

    private void ScrollClip()
    {
        if (_vm.SelectedClip is { } c) ClipsList.ScrollIntoView(c);
    }

    /// <summary>Typing anywhere goes to the search box.</summary>
    private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        // Space on a focused button or tile presses it; it isn't typed into the search.
        if (e.Text == " " && Keyboard.FocusedElement is UIElement focused && focused != this) return;
        SearchBox.Focus();
        SearchBox.Text += e.Text;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        e.Handled = true;
    }

    // ---- Launching ---------------------------------------------------------------------------

    private void Launch(LaunchItem item, bool admin = false)
    {
        if (_vm.IsSearch) SearchHistory.Picked(item); // learned ranking: picks from the results only
        switch (item)
        {
            case AppEntry app:
                // Launch first, while we still own the foreground, so the new app can come to the front.
                if (AppIndexService.Launch(app, admin)) HideMenu();
                break;
            case PinTile { App: { } pinnedApp }:
                if (AppIndexService.Launch(pinnedApp, admin)) HideMenu();
                break;
            case PinTile { IsFolder: true } folder:
                FilesLauncher.Open(folder.Target);
                HideMenu();
                break;
            case PinTile { IsUrl: true } link:
                if (ShellService.Open(link.Target)) HideMenu();
                break;
            case PinTile { IsWorkspace: true } ws:
                if (WorkspaceService.Find(ws.Target) is { } workspace) LaunchWorkspace(workspace);
                break;
            case SettingsPageItem page:
                ShellService.Open(page.Uri);
                HideMenu();
                break;
            case ShortcutItem sc:
                RunShortcut(sc);
                break;
            case ClipItem clip:
                UseClip(clip, copyOnly: false);
                break;
            case CommandItem ci:
                CommandService.RunFromPalette(ci.Command);
                // Back to Home unless the command switched to another view itself.
                if (_vm.IsCommands) { _vm.Mode = ViewMode.Home; _vm.Query = ""; }
                break;
            case PluginResult { PasteText: { } paste, IsNotice: false }:
                PasteResult(paste, copyOnly: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                break;
            case PluginResult pr when !pr.IsNotice:
                bool hide = false;
                try { hide = pr.Execute(); }
                catch (Exception ex) { Log.Error($"Search result '{pr.Name}' failed", ex); }
                if (hide) HideMenu();
                break;
        }
    }

    private void RunShortcut(ShortcutItem sc)
    {
        try
        {
            if (sc.Id == CatalogService.CleanTempId) { CleanTemp(); return; }
            if (sc.Id == CatalogService.ClipboardId) { _vm.ShowClipboard(); ClipsList.ScrollIntoView(_vm.SelectedClip); SearchBox.Focus(); return; }

            if (sc.Confirm != null)
            {
                bool ok;
                _suppressHide++;
                try { ok = ConfirmDialog.Ask(this, sc.Name.ToUpperInvariant(), sc.Confirm, sc.Name, destructive: true); }
                finally { _suppressHide--; }
                HideMenu(animate: false);
                if (ok) sc.Execute();
                return;
            }

            if (sc.NeedsPreviousFocus)
            {
                // e.g. Win+V: hide first so the shortcut lands in the window the user came from.
                HideMenu(animate: false);
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                t.Tick += (_, _) => { t.Stop(); sc.Execute(); };
                t.Start();
                return;
            }

            sc.Execute();
            HideMenu();
        }
        catch (Exception ex)
        {
            Log.Error($"Shortcut {sc.Id} failed", ex);
        }
    }

    /// <summary>Measure %TEMP%, show the size, delete only after confirmation.</summary>
    private void CleanTemp()
    {
        string? dir = TempCleanService.TempDir();
        _suppressHide++;
        try
        {
            if (dir == null)
            {
                ConfirmDialog.Info(this, "CLEAN TEMP FILES", "The temp folder could not be found or did not pass the safety checks, so nothing was deleted.");
                return;
            }

            var dlg = new ConfirmDialog("CLEAN TEMP FILES", $"Measuring {dir} ...", "Delete", destructive: true) { Owner = this };
            dlg.ConfirmEnabled = false;
            dlg.Loaded += async (_, _) =>
            {
                var m = await Task.Run(() => TempCleanService.Measure(dir));
                dlg.Message = $"{TempCleanService.Format(m.Bytes)} in {m.Files:N0} files inside\n{dir}\n\nOnly the folder's contents are deleted. Files that are in use are skipped.";
                dlg.ConfirmEnabled = m.Files > 0;
            };
            if (dlg.ShowDialog() != true) return;

            var progress = new ConfirmDialog("CLEAN TEMP FILES", "Deleting ...", "OK", destructive: false, infoOnly: true) { Owner = this };
            progress.ConfirmEnabled = false;
            progress.Loaded += async (_, _) =>
            {
                var r = await Task.Run(() => TempCleanService.Clean(dir));
                progress.Message = $"Freed {TempCleanService.Format(r.Bytes)}.\nDeleted {r.Files:N0} files; skipped {r.Skipped:N0} that were in use or protected.";
                progress.ConfirmEnabled = true;
            };
            progress.ShowDialog();
        }
        catch (Exception ex)
        {
            Log.Error("Temp cleanup failed", ex);
        }
        finally
        {
            _suppressHide--;
            HideMenu(animate: false);
        }
    }

    // ---- Event handlers: tiles, rows, results -------------------------------------------------

    private void Tile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragItem = (sender as FrameworkElement)?.DataContext as PinTile;
    }

    private void Tile_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem == null || _dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(this) - _dragStart;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;

        _dragging = true;
        _suppressHide++;
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(PinTile), _dragItem), DragDropEffects.Move);
        }
        finally
        {
            _suppressHide--;
            _dragging = false;
            _dragItem = null; // so the mouse-up that ends the drag does not launch the app
        }
    }

    private void Tile_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var item = (sender as FrameworkElement)?.DataContext as PinTile;
        if (item != null && ReferenceEquals(item, _dragItem) && !_dragging) Launch(item);
        _dragItem = null;
    }

    private void Tile_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(PinTile)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Tile_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PinTile)) is PinTile source && (sender as FrameworkElement)?.DataContext is PinTile target)
            _vm.MovePin(source, target);
        e.Handled = true;
    }

    private void AppRow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AppEntry app) Launch(app);
    }

    private void Result_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LaunchItem item) return;
        // Like the keys: Ctrl+click opens the file location, Ctrl+Shift+click runs as administrator.
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control) && mods.HasFlag(ModifierKeys.Shift)) RunAsAdmin(item);
        else if (mods.HasFlag(ModifierKeys.Control) && ResultActions.PathOf(item) != null) OpenLocation(item);
        else Launch(item);
    }

    private void App_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LaunchItem item) return;
        e.Handled = true;
        if (item is ClipItem clip) { ShowClipMenu(clip, (UIElement)sender); return; }
        if (item.IsNotice) return;
        ShowContextMenu(ResultMenu(item), (UIElement)sender);
    }

    /// <summary>A result's actions: right-click, the Menu key, Right arrow at the end of the query, or Tab after arrowing.</summary>
    private ContextMenu ResultMenu(LaunchItem item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open", "", () => Launch(item)));
        if (item is AppEntry app)
        {
            bool pinned = _vm.IsPinned(app);
            menu.Items.Add(Item(pinned ? "Unpin" : "Pin to EasyStart", pinned ? "" : "",
                () => { if (pinned) _vm.Unpin(app); else _vm.Pin(app); Toast((pinned ? "Unpinned " : "Pinned ") + app.Name); }));
        }
        if (ResultActions.PathOf(item) != null)
        {
            menu.Items.Add(Item("Open file location", "", () => OpenLocation(item), gesture: GestureOf("result.openLocation")));
            menu.Items.Add(Item("Copy path", "", () => CopyPath(item), gesture: GestureOf("result.copyPath")));
        }
        if (ResultActions.CanRunAsAdmin(item))
            menu.Items.Add(Item("Run as administrator", "", () => RunAsAdmin(item), gesture: GestureOf("result.runAdmin")));
        if (ResultActions.CanOpenWith(item))
            menu.Items.Add(Item("Open with…", "", () => OpenWith(item), gesture: GestureOf("result.openWith")));
        if (item.HistoryKey != null)
            menu.Items.Add(Item("Set alias…", "", () => SetAliasDialog(item)));
        return menu;
    }

    private static string GestureOf(string commandId) => CommandService.Get(commandId)?.GestureText ?? "";

    /// <summary>Opens the result's folder in Files with the result selected (a folder: its parent).</summary>
    private void OpenLocation(LaunchItem item)
    {
        if (ResultActions.PathOf(item) is not { } path) return;
        FilesLauncher.Open(ResultActions.LocationTarget(path, ResultActions.IsFolder(item)));
        HideMenu();
    }

    private void CopyPath(LaunchItem item)
    {
        if (ResultActions.PathOf(item) is not { } path) return;
        try { Clipboard.SetText(path); Toast("Path copied"); }
        catch (Exception ex) { Log.Warn($"Copy path failed: {ex.Message}"); Toast("Couldn't copy: the clipboard is busy. Try again.", error: true); }
    }

    /// <summary>Through the "runas" verb, so Windows shows its normal UAC prompt.</summary>
    private void RunAsAdmin(LaunchItem item)
    {
        if (!ResultActions.CanRunAsAdmin(item)) return;
        if (item is AppEntry) { Launch(item, admin: true); return; }
        if (ResultActions.PathOf(item) is not { } path) return;
        if (_vm.IsSearch) SearchHistory.Picked(item);
        if (ShellService.Open(path, admin: true)) HideMenu();
    }

    private void OpenWith(LaunchItem item)
    {
        if (!ResultActions.CanOpenWith(item) || ResultActions.PathOf(item) is not { } path) return;
        HideMenu(animate: false);
        ShellService.OpenWith(path);
    }

    private void Shortcut_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ShortcutItem sc) RunShortcut(sc);
    }

    private void Folder_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FolderItem f) { FilesLauncher.Open(f.Path); HideMenu(); }
    }

    private void Folder_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FolderItem f) return;
        e.Handled = true;
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open", "", () => { FilesLauncher.Open(f.Path); HideMenu(); }));
        menu.Items.Add(Item("Open in File Explorer", "", () => { if (ShellService.Open(f.Path)) HideMenu(); }));
        menu.Items.Add(Item("Pin to grid", "", () => _vm.PinFolder(f.Path)));
        if (f.IsUser) menu.Items.Add(Item("Remove from EasyStart","", () => _vm.RemoveUserFolder(f)));
        AddPackIconItem(menu, IconPackService.FolderKey(f.Path), true, (UIElement)sender);
        ShowContextMenu(menu, (UIElement)sender);
    }

    private void AddFolder_Click(object sender, MouseButtonEventArgs e)
    {
        _suppressHide++;
        try
        {
            var dlg = new OpenFolderDialog { Title = "Pin a folder to EasyStart" };
            if (dlg.ShowDialog(this) == true) _vm.AddUserFolder(dlg.FolderName);
        }
        catch (Exception ex) { Log.Error("Folder picker failed", ex); }
        finally { _suppressHide--; }
        Activate();
        SearchBox.Focus();
    }

    private void Recent_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RecentItem r && ShellService.Open(r.Target)) HideMenu();
    }

    private void Recent_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RecentItem r) return;
        e.Handled = true;
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open", "", () => { if (ShellService.Open(r.Target)) HideMenu(); }));
        menu.Items.Add(Item("Open file location", "", () => { ShellService.SelectInExplorer(r.Target); HideMenu(); }));
        ShowContextMenu(menu, (UIElement)sender);
    }

    private void AllApps_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.AllAppsItems.Count == 0) _vm.RebuildAllApps();
        _vm.Mode = ViewMode.AllApps;
        AllAppsScroll.ScrollToTop();
        SearchBox.Focus();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        _vm.Mode = ViewMode.Home;
        SearchBox.Focus();
    }

    /// <summary>Letter jump: scroll the A-Z list so the chosen letter's header is at the top.</summary>
    private void Letter_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LetterItem l) return;
        int idx = -1;
        for (int i = 0; i < _vm.AllAppsItems.Count; i++)
            if (_vm.AllAppsItems[i] is LetterHeader h && h.Letter == l.Letter) { idx = i; break; }
        if (idx < 0) return;
        if (AllAppsList.ItemContainerGenerator.ContainerFromIndex(idx) is FrameworkElement fe)
        {
            var p = fe.TransformToAncestor(AllAppsList).Transform(new Point(0, 0));
            AllAppsScroll.ScrollToVerticalOffset(p.Y);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => App.Current.OpenSettings();

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Update is not { } u) return;
        HideMenu();
        ShellService.Open(u.Url);
    }

    // ---- Clipboard history -------------------------------------------------------------------

    /// <summary>
    /// Pastes the entry into the window the user came from: hide first so focus goes back there,
    /// then send Ctrl+V. With copyOnly it just goes on the clipboard.
    /// </summary>
    private void UseClip(ClipItem clip, bool copyOnly)
    {
        string text = clip.Entry.Text;
        HideMenu(animate: false);
        if (copyOnly) { ClipboardService.Copy(text); return; }
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) => { t.Stop(); ClipboardService.Paste(text); };
        t.Start();
    }

    /// <summary>Like <see cref="UseClip"/> for a search result's text (emoji and symbols): paste into the last app, or copy.</summary>
    private void PasteResult(string text, bool copyOnly)
    {
        HideMenu(animate: false);
        if (copyOnly) { ClipboardService.Copy(text); return; }
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) => { t.Stop(); ClipboardService.Paste(text); };
        t.Start();
    }

    private void Clip_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem c) UseClip(c, copyOnly: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void Clip_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ClipItem c) return;
        e.Handled = true;
        ShowClipMenu(c, (UIElement)sender);
    }

    private void ShowClipMenu(ClipItem c, UIElement target)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Paste", "", () => UseClip(c, copyOnly: false)));
        menu.Items.Add(Item("Copy only", "", () => UseClip(c, copyOnly: true)));
        menu.Items.Add(Item(c.Pinned ? "Unpin" : "Pin", c.Pinned ? "" : "",
            () => { bool pin = !c.Pinned; ClipboardService.SetPinned(c.Entry, pin); RefreshClipsEverywhere(); Toast(pin ? "Clip pinned" : "Clip unpinned"); }));
        menu.Items.Add(Item("Delete", "", () => { ClipboardService.Delete(c.Entry); RefreshClipsEverywhere(); Toast("Clip deleted"); }));
        if (c.Pinned) menu.Items.Add(Item(c.Entry.Code == null ? "Set expansion code…" : "Change expansion code…", "", () => SetClipCode(c)));
        ShowContextMenu(menu, target);
    }

    /// <summary>Asks for a pinned snippet's text-expansion code; empty removes it.</summary>
    private void SetClipCode(ClipItem c)
    {
        var answer = WithDialog(() => InputDialog.Ask(this, "EXPANSION CODE",
            "Typing this code in any app replaces it with the snippet while text expansion is on. For example ;addr (empty removes it)",
            c.Entry.Code ?? "", "Save",
            validate: (code, _) => code.Trim().Length == 0 ? null
                : ClipboardService.Store.Entries.Any(o => o != c.Entry && o.Code == code.Trim()) ? "Another snippet already uses this code"
                : TextExpansion.CodeProblem(code.Trim())));
        if (answer == null) return;
        ClipboardService.SetCode(c.Entry, answer.Value.First);
        RefreshClipsEverywhere();
    }

    /// <summary>The Clipboard view refreshes itself on change; search results need a nudge.</summary>
    private void RefreshClipsEverywhere()
    {
        if (_vm.IsSearch) _vm.RefreshSearch();
    }

    private void ClearClips_Click(object sender, RoutedEventArgs e)
    {
        bool ok;
        _suppressHide++;
        try { ok = ConfirmDialog.Ask(this, "CLEAR CLIPBOARD HISTORY", "Remove every entry that is not pinned? This can't be undone.", "Clear", destructive: true); }
        finally { _suppressHide--; }
        Activate();
        if (ok) { ClipboardService.ClearUnpinned(); Toast("Clipboard history cleared (pinned clips kept)"); }
        SearchBox.Focus();
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    private MenuItem Item(string text, string glyph, Action run, bool enabled = true, string gesture = "")
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 13, Width = 18 });
        header.Children.Add(new TextBlock { Text = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (gesture.Length > 0)
        {
            var hint = new TextBlock { Text = gesture, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
            header.Children.Add(hint);
        }
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture.Length > 0) System.Windows.Automation.AutomationProperties.SetAcceleratorKey(mi, gesture);
        mi.Click += (_, _) =>
        {
            try { run(); } catch (Exception ex) { Log.Error($"Menu action '{text}' failed", ex); }
        };
        return mi;
    }

    private void ShowContextMenu(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        // Opened with the keyboard: under the item, not wherever the mouse happens to be.
        menu.Placement = InputManager.Current.MostRecentInputDevice is KeyboardDevice
            ? System.Windows.Controls.Primitives.PlacementMode.Bottom
            : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }
}
