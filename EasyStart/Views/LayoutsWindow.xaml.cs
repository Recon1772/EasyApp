using System.Windows;
using System.Windows.Controls;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>Designs snap layouts (columns and rows) and picks the one the snap keys use.</summary>
public partial class LayoutsWindow : Window
{
    private SnapLayout? _current;

    public LayoutsWindow()
    {
        InitializeComponent();
        HotkeysBox.IsChecked = ConfigService.Current.SnapHotkeys;
        ShowHotkeyState();
        Refresh(WindowLayoutService.Active);
    }

    private static List<SnapLayout> All => ConfigService.Current.SnapLayouts ??= WindowLayoutService.DefaultLayouts();

    private void Refresh(SnapLayout? select)
    {
        _current = select;
        ListPanel.Children.Clear();
        foreach (var l in All)
        {
            var b = new RadioButton { Style = (Style)FindResource("Pill"), Content = l.Name, GroupName = "Layouts", IsChecked = l == _current, Margin = new Thickness(0, 0, 0, 6) };
            b.Checked += (_, _) =>
            {
                if (_current == l) return;
                ConfigService.Current.ActiveSnapLayout = l.Name; // choosing one makes it the active layout
                ConfigService.Save();
                Refresh(l);
            };
            ListPanel.Children.Add(b);
        }
        Editor.IsEnabled = _current != null;
        if (_current == null) return;
        NameBox.Text = _current.Name;
        ColumnsBox.Text = string.Join(" ", _current.Columns);
        RowsBox.Text = string.Join(" ", _current.Rows);
        DrawPreview();
    }

    /// <summary>The columns and rows typed, or null with the problem shown.</summary>
    private (List<int> Columns, List<int> Rows)? ReadSpec()
    {
        var columns = WindowLayoutService.ParseNumbers(ColumnsBox.Text);
        var rows = WindowLayoutService.ParseNumbers(RowsBox.Text);
        string? problem = WindowLayoutService.LayoutProblem(columns, rows);
        ErrorText.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Text = problem ?? "";
        if (problem != null) return null;
        rows = rows!.ToList();
        while (rows.Count < columns!.Count) rows.Add(1);
        return (columns, rows);
    }

    private void Spec_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) DrawPreview();
    }

    /// <summary>Numbered zones, the way the snap keys count them (column by column, top to bottom).</summary>
    private void DrawPreview()
    {
        Preview.Children.Clear();
        if (ReadSpec() is not { } spec) return;
        var zones = WindowLayoutService.Zones(new SnapLayout { Columns = spec.Columns, Rows = spec.Rows });
        var canvas = new Canvas();
        Preview.Children.Add(canvas);
        void Layout()
        {
            canvas.Children.Clear();
            double w = Preview.ActualWidth, h = Preview.ActualHeight;
            for (int i = 0; i < zones.Count; i++)
            {
                var z = zones[i];
                var tile = new Border
                {
                    Width = Math.Max(0, z.W * w - 6), Height = Math.Max(0, z.H * h - 6),
                    CornerRadius = EasyApp.Theme.Radius.Small, BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = i < 9 ? (i + 1).ToString() : "–", FontSize = 22,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                tile.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                tile.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                ((TextBlock)tile.Child).SetResourceReference(TextBlock.FontFamilyProperty, "DotoFont");
                Canvas.SetLeft(tile, z.X * w + 3);
                Canvas.SetTop(tile, z.Y * h + 3);
                canvas.Children.Add(tile);
            }
        }
        Preview.SizeChanged -= OnPreviewSize;
        _relayout = Layout;
        Preview.SizeChanged += OnPreviewSize;
        Layout();
    }

    private Action? _relayout;
    private void OnPreviewSize(object sender, SizeChangedEventArgs e) => _relayout?.Invoke();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || ReadSpec() is not { } spec) return;
        string name = NameBox.Text.Trim();
        if (name.Length == 0) { NameBox.Text = _current.Name; return; }
        if (All.Any(l => l != _current && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText.Text = "Another layout has that name.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        bool wasActive = WindowLayoutService.Active == _current;
        _current.Name = name;
        _current.Columns = spec.Columns;
        _current.Rows = spec.Rows;
        if (wasActive) ConfigService.Current.ActiveSnapLayout = name;
        ConfigService.Save();
        Refresh(_current);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        string name = "New layout";
        for (int n = 2; All.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)); n++) name = $"New layout {n}";
        var l = new SnapLayout { Name = name, Columns = { 50, 50 }, Rows = { 1, 1 } };
        All.Add(l);
        ConfigService.Current.ActiveSnapLayout = l.Name;
        ConfigService.Save();
        Refresh(l);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } l) return;
        if (!ConfirmDialog.Ask(this, "DELETE LAYOUT", $"Delete the layout \"{l.Name}\"?", "Delete", destructive: true)) return;
        All.Remove(l);
        ConfigService.Save();
        Refresh(WindowLayoutService.Active);
    }

    private void Hotkeys_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.SnapHotkeys = HotkeysBox.IsChecked == true;
        ConfigService.Save();
        WindowLayoutService.ApplyHotkeys();
        ShowHotkeyState();
    }

    private void ShowHotkeyState() =>
        HotkeysHint.Text = !ConfigService.Current.SnapHotkeys ? "Off. The palette's \"Snap window to zone\" commands still work."
            : WindowLayoutService.HotkeysWork ? "Zone 1 is top left; they count down each column, then along. Also in the palette: \"Snap window to zone…\"."
            : "Some of these keys are taken by another app, so not all zones can be reached by key (see the log).";
}
