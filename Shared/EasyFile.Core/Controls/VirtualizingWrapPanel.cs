using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace EasyFile.Controls;

/// <summary>
/// Uniform-size wrap panel that only creates containers for visible rows, so the grid view
/// stays smooth with 100,000 items (WPF's WrapPanel would create all of them).
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(120.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(110.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ItemWidth { get => (double)GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }
    public double ItemHeight { get => (double)GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }

    private Size _extent, _viewport;
    private Point _offset;
    private int _perRow = 1;
    private readonly TranslateTransform _trans = new();

    public VirtualizingWrapPanel() { RenderTransform = _trans; }

    private int ItemCount => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    protected override Size MeasureOverride(Size available)
    {
        _ = InternalChildren; // makes sure the generator exists
        var gen = ItemContainerGenerator;
        int count = ItemCount;
        double width = double.IsInfinity(available.Width) ? ItemWidth * 4 : available.Width;
        _perRow = Math.Max(1, (int)(width / ItemWidth));
        int rows = (count + _perRow - 1) / _perRow;
        double height = double.IsInfinity(available.Height) ? rows * ItemHeight : available.Height;
        UpdateScrollInfo(new Size(width, height), new Size(width, rows * ItemHeight));

        int firstRow = (int)Math.Floor(_offset.Y / ItemHeight);
        int lastRow = (int)Math.Ceiling((_offset.Y + _viewport.Height) / ItemHeight);
        int first = Math.Max(0, firstRow * _perRow);
        int last = Math.Min(count - 1, (lastRow + 1) * _perRow - 1);

        if (count > 0 && first <= last)
        {
            var start = gen.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (gen.StartAt(start, GeneratorDirection.Forward, true))
            {
                for (int i = first; i <= last; i++, childIndex++)
                {
                    var child = (UIElement)gen.GenerateNext(out bool fresh);
                    if (fresh)
                    {
                        if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                        else InsertInternalChild(childIndex, child);
                        gen.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(ItemWidth, ItemHeight));
                }
            }
        }
        Cleanup(first, last);
        return new Size(width, height);
    }

    private void Cleanup(int first, int last)
    {
        var gen = ItemContainerGenerator;
        // Recycle off-screen tiles instead of destroying them, so scrolling does not rebuild templates.
        bool recycle = ItemsControl.GetItemsOwner(this) is { } owner && GetVirtualizationMode(owner) == VirtualizationMode.Recycling;
        for (int i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int index = gen.IndexFromGeneratorPosition(pos);
            if (index < first || index > last)
            {
                if (InternalChildren[i].IsKeyboardFocusWithin) continue; // keep the focused item alive
                if (recycle) ((IRecyclingItemContainerGenerator)gen).Recycle(pos, 1);
                else gen.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    protected override Size ArrangeOverride(Size final)
    {
        var gen = ItemContainerGenerator;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = gen.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0) continue;
            int row = index / _perRow, col = index % _perRow;
            InternalChildren[i].Arrange(new Rect(col * ItemWidth, row * ItemHeight, ItemWidth, ItemHeight));
        }
        _trans.Y = -_offset.Y;
        return final;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                _offset = new Point();
                _trans.Y = 0;
                ScrollOwner?.InvalidateScrollInfo();
                break;
        }
        base.OnItemsChanged(sender, args);
    }

    protected override void BringIndexIntoView(int index)
    {
        if (_perRow <= 0) return;
        double top = index / _perRow * ItemHeight;
        if (top < _offset.Y) SetVerticalOffset(top);
        else if (top + ItemHeight > _offset.Y + _viewport.Height) SetVerticalOffset(top + ItemHeight - _viewport.Height);
    }

    /// <summary>Items per row (used for Up/Down keyboard navigation).</summary>
    public int Columns => _perRow;

    private void UpdateScrollInfo(Size viewport, Size extent)
    {
        bool changed = viewport != _viewport || extent != _extent;
        _viewport = viewport;
        _extent = extent;
        double max = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > max) _offset.Y = max;
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    // ---- IScrollInfo ------------------------------------------------------------------------
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    public void LineUp() => SetVerticalOffset(_offset.Y - ItemHeight / 3);
    public void LineDown() => SetVerticalOffset(_offset.Y + ItemHeight / 3);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - ItemHeight * 0.75);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + ItemHeight * 0.75);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Max(0, Math.Min(offset, _extent.Height - _viewport.Height));
        if (Math.Abs(offset - _offset.Y) < 0.1) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        // Walk up from the visual to the direct child of this panel (the item container).
        DependencyObject? cur = visual;
        while (cur != null && VisualTreeHelper.GetParent(cur) is { } parent && parent != this) cur = parent;
        if (cur is UIElement child)
        {
            int i = InternalChildren.IndexOf(child);
            if (i >= 0)
            {
                int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
                if (index >= 0) BringIndexIntoView(index);
            }
        }
        return rectangle;
    }
}
