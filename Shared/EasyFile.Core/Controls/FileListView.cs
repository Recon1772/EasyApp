using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EasyFile.ViewModels;

namespace EasyFile.Controls;

/// <summary>
/// ListView with what a file manager needs on top: bulk selection, type-to-select, grid-mode
/// arrow keys, and multi-item drag out to Explorer / desktop / other apps.
/// </summary>
public sealed class FileListView : ListView
{
    private string _typeBuffer = "";
    private DateTime _lastType;
    private Point _dragStart;
    private FileItem? _pendingClick;
    private bool _dragging;

    public FileListView()
    {
        SelectionMode = SelectionMode.Extended;
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        // 10 rows ready above and below for smooth scrolling. A page each way made every folder open build and lay out
        // three screens of rows (about 15 % slower, measured 2026-12-06).
        VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Item);
        VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(10));
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel); // smooth scrolling instead of row-by-row jumps
        ScrollViewer.SetIsDeferredScrollingEnabled(this, false);
        ScrollViewer.SetCanContentScroll(this, true);
        AllowDrop = true;
        FocusVisualStyle = null;
    }

    /// <summary>
    /// Accessibility tools see each row as one item (its name says name, type, size and date) instead of a table of
    /// separate cells. With any such tool running, WPF updates its view of every element after each layout, and the
    /// cells made opening a folder about 3x slower (880 vs 330 ms, 2026-12-06).
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new FileListAutomationPeer(this);

    private sealed class FileListAutomationPeer(ListBox owner) : ListBoxAutomationPeer(owner)
    {
        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new RowAutomationPeer(item, this);
    }

    private sealed class RowAutomationPeer(object item, SelectorAutomationPeer list) : ListBoxItemAutomationPeer(item, list)
    {
        protected override List<AutomationPeer>? GetChildrenCore() => null;
    }

    /// <summary>Raised when the user starts dragging selected items; the pane runs the drag (returns when it ends).</summary>
    public event Action<IReadOnlyList<FileItem>>? DragOutRequested;

    public IReadOnlyList<FileItem> SelectedFiles => SelectedItems.Cast<FileItem>().ToList();

    /// <summary>Replaces the whole selection in one go (fast even for 100,000 items).</summary>
    public void SetSelection(IEnumerable<FileItem> items)
    {
        var list = items.ToList();
        SetSelectedItems(list);
        if (list.Count > 0) FocusItem(list[0], select: false);
    }

    public FileItem? FocusedFile
    {
        get
        {
            if (Keyboard.FocusedElement is ListViewItem lvi && ItemContainerGenerator.ItemFromContainer(lvi) is FileItem f) return f;
            return SelectedItem as FileItem;
        }
    }

    public void FocusItem(FileItem item, bool select = true)
    {
        if (select)
        {
            SelectedItems.Clear();
            SelectedItem = item;
        }
        ScrollIntoView(item);
        Dispatcher.BeginInvoke(() =>
        {
            if (ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c && IsKeyboardFocusWithin) c.Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void FocusList()
    {
        var target = SelectedItem ?? (Items.Count > 0 ? Items[0] : null);
        if (target != null && ItemContainerGenerator.ContainerFromItem(target) is ListViewItem c) c.Focus();
        else Focus();
    }

    public FileItem? ItemAt(Point p)
    {
        var hit = InputHitTest(p) as DependencyObject;
        while (hit != null && hit != this)
        {
            if (hit is ListViewItem lvi) return ItemContainerGenerator.ItemFromContainer(lvi) as FileItem;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    // ---- type to select -----------------------------------------------------------------------
    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
        {
            base.OnTextInput(e);
            return;
        }
        if ((DateTime.Now - _lastType).TotalMilliseconds > 900) _typeBuffer = "";
        _lastType = DateTime.Now;
        _typeBuffer += e.Text;
        var items = Items.Cast<FileItem>().ToList();
        if (items.Count == 0) return;
        int start = SelectedIndex < 0 ? 0 : SelectedIndex + (_typeBuffer.Length == 1 ? 1 : 0);
        for (int k = 0; k < items.Count; k++)
        {
            var it = items[(start + k) % items.Count];
            if (it.Name.StartsWith(_typeBuffer, StringComparison.OrdinalIgnoreCase)) { FocusItem(it); break; }
        }
        e.Handled = true;
    }

    // ---- grid navigation ----------------------------------------------------------------------
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (FindWrapPanel(this) is VirtualizingWrapPanel wrap && e.Key is Key.Up or Key.Down or Key.Left or Key.Right && Items.Count > 0)
        {
            int cur = SelectedItem is FileItem f ? Items.IndexOf(FocusedFile ?? f) : 0;
            int delta = e.Key switch { Key.Up => -wrap.Columns, Key.Down => wrap.Columns, Key.Left => -1, _ => 1 };
            int next = Math.Clamp(cur + delta, 0, Items.Count - 1);
            var item = (FileItem)Items[next];
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                int anchor = SelectedItems.Count > 0 ? Items.IndexOf(SelectedItems[0]) : cur;
                int a = Math.Min(anchor, next), b = Math.Max(anchor, next);
                var range = Enumerable.Range(a, b - a + 1).Select(i => (FileItem)Items[i]).ToList();
                if (anchor > next) range.Reverse();
                SetSelectedItems(range);
                FocusItem(item, select: false);
            }
            else FocusItem(item);
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private static VirtualizingWrapPanel? FindWrapPanel(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is VirtualizingWrapPanel w) return w;
            if (child is ListViewItem) continue;
            if (FindWrapPanel(child) is { } found) return found;
        }
        return null;
    }

    // ---- drag out -------------------------------------------------------------------------
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragging = false;
        _pendingClick = null;
        var item = ItemAt(_dragStart);
        // Clicking an already-selected item must not collapse a multi-selection before a drag.
        if (item != null && SelectedItems.Contains(item) && SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
        {
            _pendingClick = item;
            e.Handled = true;
            Focus();
        }
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_pendingClick != null && !_dragging)
        {
            var it = _pendingClick;
            _pendingClick = null;
            FocusItem(it);
        }
        base.OnPreviewMouseLeftButtonUp(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (e.LeftButton != MouseButtonState.Pressed || _dragging) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (ItemAt(_dragStart) is not { } start || !SelectedItems.Contains(start)) return;
        if (DragOutRequested == null) return;
        _dragging = true;
        try { DragOutRequested(SelectedFiles); }
        catch (Exception ex) { Services.Log.Warn("Drag failed: " + ex.Message); }
        finally { _dragging = false; _pendingClick = null; }
    }
}
