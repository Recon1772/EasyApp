using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Tools;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>
/// The body of a disk-usage tab: a treemap of folder sizes. Click a folder block to drill in;
/// right-click for open / delete. Drawn over the (empty) file list of the tab.
/// </summary>
public sealed class DiskUsageView : UserControl
{
    public static readonly DependencyProperty ScanProperty = DependencyProperty.Register(nameof(Scan), typeof(DiskUsageScan), typeof(DiskUsageView),
        new PropertyMetadata(null, (d, e) => ((DiskUsageView)d).Attach(e.OldValue as DiskUsageScan, e.NewValue as DiskUsageScan)));

    public DiskUsageScan? Scan { get => (DiskUsageScan?)GetValue(ScanProperty); set => SetValue(ScanProperty, value); }

    /// <summary>Set by the pane, for opening tabs and queueing Recycle Bin jobs.</summary>
    public MainViewModel? Main { get; set; }

    private readonly Canvas _map = new() { ClipToBounds = true, Background = System.Windows.Media.Brushes.Transparent };
    private readonly TextBlock _status = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hover = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 0, 0) };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Height = 2, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _up, _rescan, _cancel;

    public DiskUsageView()
    {
        SetResourceReference(BackgroundProperty, "SolidBgBrush");
        _hover.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        _bar.SetResourceReference(ForegroundProperty, "AccentBrush");
        _bar.SetResourceReference(BackgroundProperty, "TrackBrush");

        _up = Btn("Up", (_, _) => { if (Scan?.Current?.Parent is { } p) Scan.Show(p); });
        _rescan = Btn("Rescan", (_, _) => Scan?.Start());
        _cancel = Btn("Cancel", (_, _) => Scan?.Cancel());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _up, _rescan, _cancel }) buttons.Children.Add(b);
        var top = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        top.Children.Add(_status);

        var root = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_bar, Dock.Top);
        DockPanel.SetDock(_hover, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_bar);
        root.Children.Add(_hover);
        var card = new Border { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(4), Child = _map };
        card.SetResourceReference(StyleProperty, "Card");
        root.Children.Add(card);
        Content = root;
        _map.SizeChanged += (_, _) => Draw();
        Update();
    }

    private Button Btn(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(12, 3, 12, 3), MinWidth = 0 };
        b.SetResourceReference(StyleProperty, "OutlineButton");
        b.Click += click;
        return b;
    }

    private void Attach(DiskUsageScan? old, DiskUsageScan? scan)
    {
        if (old != null) old.PropertyChanged -= Scan_Changed;
        if (scan != null) scan.PropertyChanged += Scan_Changed;
        Update();
        Draw();
    }

    private void Scan_Changed(object? sender, PropertyChangedEventArgs e)
    {
        Update();
        if (e.PropertyName == nameof(DiskUsageScan.Current)) Draw();
    }

    private void Update()
    {
        var s = Scan;
        _status.Text = s?.Status ?? "";
        bool scanning = s?.IsScanning == true;
        _bar.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        _rescan.IsEnabled = s != null && !scanning;
        _up.IsEnabled = s?.Current?.Parent != null;
    }

    private void Draw()
    {
        _map.Children.Clear();
        var current = Scan?.Current;
        if (current == null || _map.ActualWidth < 10 || _map.ActualHeight < 10) return;
        var kids = current.Children.Where(c => c.Size > 0).Take(200).ToList();
        if (kids.Count == 0) { _hover.Text = "This folder is empty."; return; }
        _hover.Text = "Click a folder to open it · right-click for more";
        var rects = Treemap.Layout(kids.Select(k => k.Size).ToList(), 0, 0, _map.ActualWidth, _map.ActualHeight, minArea: 40 * 40);
        foreach (var r in rects)
        {
            var node = kids[r.Index];
            var b = new Border
            {
                Width = Math.Max(0, r.W - 2), Height = Math.Max(0, r.H - 2), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                ToolTip = $"{node.Name}\n{Format.Size(node.Size)} · {node.Files:N0} files", Cursor = node.IsDirectory ? Cursors.Hand : Cursors.Arrow,
            };
            // Theme brushes only: folders on the card colour, the "files in this folder" block on the track colour.
            b.SetResourceReference(Border.BackgroundProperty, node.IsDirectory ? "CardBrush" : "TrackBrush");
            b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            if (r.W > 70 && r.H > 28)
            {
                var t = new TextBlock { Text = $"{node.Name}\n{Format.Size(node.Size)}", FontSize = 11, Margin = new Thickness(6, 4, 4, 4), TextTrimming = TextTrimming.CharacterEllipsis };
                t.SetResourceReference(TextBlock.ForegroundProperty, node.IsDirectory ? "FgBrush" : "SubBrush");
                b.Child = t;
            }
            b.MouseEnter += (_, _) => { b.SetResourceReference(Border.BorderBrushProperty, "AccentBrush"); _hover.Text = $"{node.Path}  ·  {Format.Size(node.Size)}  ·  {Percent(node, current)}"; };
            b.MouseLeave += (_, _) => b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            // On press, not release: the button-up never reached the block. ClickCount 1 so a double-click drills only one level.
            b.MouseLeftButtonDown += (_, e) => { if (node.IsDirectory && e.ClickCount == 1) { e.Handled = true; Scan?.Show(node); } };
            if (node.IsDirectory)
            {
                b.ContextMenu = Menu(node); // the Menu key / Shift+F10 open it too
                // Keyboard: Tab reaches folder blocks, Enter opens them.
                b.Focusable = true;
                b.FocusVisualStyle = (Style)b.FindResource("NothingFocus");
                b.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Scan?.Show(node); } };
            }
            Canvas.SetLeft(b, r.X + 1);
            Canvas.SetTop(b, r.Y + 1);
            _map.Children.Add(b);
        }
    }

    private static string Percent(SizeNode n, SizeNode parent) => parent.Size > 0 ? $"{100.0 * n.Size / parent.Size:0.0}% of {parent.Name}" : "";

    private ContextMenu Menu(SizeNode node)
    {
        var m = new ContextMenu();
        void Add(string text, Action run) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => run(); m.Items.Add(mi); }
        Add("Open in new tab", () => Main?.Active.AddTab(node.Path));
        Add("Analyse in new tab", () => Main?.Active.AddTab(Location.DiskUsagePrefix + node.Path));
        Add("Delete to Recycle Bin…", () => Delete(node));
        return m;
    }

    private void Delete(SizeNode node)
    {
        if (Main == null || Scan is not { } scan) return;
        if (!Dialogs.Confirm(Window.GetWindow(this), "DELETE", $"Move the folder \"{node.Name}\" ({Format.Size(node.Size)}, {node.Files:N0} files) to the Recycle Bin? Ctrl+Z restores it.",
                "Move to Recycle Bin", destructive: true, detail: node.Path))
            return;
        var job = DeleteJobs.Recycle(new[] { node.Path });
        // Only take it off the map once the Recycle Bin really has it.
        job.Finished += j => Dispatcher.BeginInvoke(() => { if (j.Status == JobStatus.Completed) scan.Removed(node); });
        Main.Enqueue(job);
    }
}
