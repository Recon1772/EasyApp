using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>
/// Layout editor: places the menu's sections (order, column, size, hidden) and switches compact mode.
/// The sections themselves are defined once in MainWindow.xaml; this only moves them between panels.
/// </summary>
public partial class MainWindow
{
    private const double FullWidth = 900, CompactWidth = 780, CompactHeight = 540;
    private bool _compactNow;

    private double DesignWidth => _compactNow ? CompactWidth : FullWidth;

    /// <summary>The element of a section; toggles and shortcuts have one host per column.</summary>
    private FrameworkElement SectionElement(string id, string column = MenuLayout.Left) => id switch
    {
        MenuLayout.Pins => PinsSection,
        MenuLayout.Folders => FoldersSection,
        MenuLayout.Widgets => WidgetsSection,
        MenuLayout.Recent => RecentSection,
        MenuLayout.Toggles => column == MenuLayout.Right ? TogglesRight : TogglesLeft,
        MenuLayout.Shortcuts => column == MenuLayout.Right ? ShortcutsRight : ShortcutsLeft,
        _ => SearchCard,
    };

    /// <summary>Compact mode hides the widgets row and Recent and notes; the widgets row also hides while no widget is on.</summary>
    private bool SectionShown(LayoutSection s) => s.Visible
        && !(_compactNow && s.Id is MenuLayout.Widgets or MenuLayout.Recent)
        && !(s.Id == MenuLayout.Widgets && !_vm.Widgets.RowEnabled);

    private LayoutSection? Section(string id) => ConfigService.Current.Layout.Sections.FirstOrDefault(s => s.Id == id);

    /// <summary>Puts every section in its place. Called at start, after Settings or an import, and when compact changes.</summary>
    private void ApplyLayout()
    {
        var layout = ConfigService.Current.Layout;
        _vm.IsCompact = _compactNow;
        _vm.PinsSize = Section(MenuLayout.Pins)?.Size ?? "m";

        // Sections never leave their panel; they are only collapsed, re-rowed and re-sized (taking a loaded element
        // out of the tree can fail inside WPF's app-resource lookup). Toggles and shortcuts have a host per column.
        var all = layout.Sections.Where(s => s.Id != MenuLayout.Search).ToList();
        foreach (var s in all)
        {
            SectionElement(s.Id, MenuLayout.Left).Visibility = Visibility.Collapsed;
            SectionElement(s.Id, MenuLayout.Right).Visibility = Visibility.Collapsed;
        }

        // Home view: one row per visible left section; the pinned grid takes the space left over.
        var left = all.Where(s => s.Column == MenuLayout.Left && SectionShown(s)).ToList();
        var right = all.Where(s => s.Column == MenuLayout.Right && SectionShown(s)).ToList();
        SetRows(HomeGrid, left.Select(s => s.Id == MenuLayout.Pins ? new GridLength(1, GridUnitType.Star) : GridLength.Auto));
        SetRows(RightHost, right.Select(_ => GridLength.Auto).Append(new GridLength(1, GridUnitType.Star)));
        for (int i = 0; i < left.Count; i++)
        {
            var s = left[i];
            var el = Show(SectionElement(s.Id, MenuLayout.Left), i);
            double side = s.Id == MenuLayout.Widgets ? -5 : 0;
            el.Margin = new Thickness(side, 0, side, i == left.Count - 1 ? 0 : s.Id == MenuLayout.Pins ? 10 : 12);
            SizeSection(el, s);
        }
        for (int i = 0; i < right.Count; i++)
        {
            var el = Show(SectionElement(right[i].Id, MenuLayout.Right), i);
            el.Margin = new Thickness(0, 0, 0, right[i].Id == MenuLayout.Toggles ? 10 : 0);
            SizeSection(el, right[i]);
        }

        PlaceSearch(layout);
        UpdateHeight();
    }

    private static void SetRows(Grid g, IEnumerable<GridLength> heights)
    {
        g.RowDefinitions.Clear();
        foreach (var h in heights) g.RowDefinitions.Add(new RowDefinition { Height = h });
    }

    private static FrameworkElement Show(FrameworkElement el, int row)
    {
        Grid.SetRow(el, row);
        el.Visibility = Visibility.Visible;
        return el;
    }

    private void SizeSection(FrameworkElement el, LayoutSection s)
    {
        string size = _compactNow ? "s" : s.Size;
        switch (s.Id)
        {
            case MenuLayout.Pins:
                break; // tile size comes from the view model (TileHeight)
            case MenuLayout.Recent:
                el.Height = MenuLayout.RecentHeight(size);
                break;
            default:
                double z = MenuLayout.Scale(size);
                el.LayoutTransform = z == 1 ? Transform.Identity : new ScaleTransform(z, z);
                break;
        }
    }

    /// <summary>The search box goes above the views, or below them when it is after every other left section.</summary>
    private void PlaceSearch(MenuLayoutConfig layout)
    {
        var search = Section(MenuLayout.Search)!;
        var leftIds = layout.Sections.Where(s => s.Column == MenuLayout.Left && SectionShown(s)).Select(s => s.Id).ToList();
        bool bottom = leftIds.Count > 1 && leftIds[^1] == MenuLayout.Search;
        int searchRow = bottom ? 4 : 2, viewRow = bottom ? 2 : 4;
        foreach (UIElement child in LeftGrid.Children)
        {
            if (child == SearchCard) Grid.SetRow(child, searchRow);
            else if (Grid.GetRow(child) is 2 or 4) Grid.SetRow(child, viewRow);
        }
        LeftGrid.RowDefinitions[searchRow].Height = GridLength.Auto;
        LeftGrid.RowDefinitions[viewRow].Height = new GridLength(1, GridUnitType.Star);
        double z = MenuLayout.Scale(_compactNow ? "s" : search.Size);
        SearchCard.LayoutTransform = z == 1 ? Transform.Identity : new ScaleTransform(z, z);
        UpdateSearchVisibility();
    }

    /// <summary>
    /// A hidden search box takes no room on Home until something is typed (typing still goes to it),
    /// and shows in the other views (All apps, clipboard, results), which need it.
    /// </summary>
    private void UpdateSearchVisibility()
    {
        bool hidden = Section(MenuLayout.Search) is { Visible: false } && _vm.IsHome && !_vm.HasQuery;
        SearchCard.Height = hidden ? 0 : 46;
        SearchCard.BorderThickness = hidden ? new Thickness(0) : new Thickness(1);
        bool bottom = Grid.GetRow(SearchCard) == 4;
        LeftGrid.RowDefinitions[bottom ? 3 : 1].Height = new GridLength(hidden ? 0 : 14);
        LeftGrid.RowDefinitions[bottom ? 1 : 3].Height = new GridLength(14);
    }

    /// <summary>Compact mode: the user's switch, or on by itself when the full menu doesn't fit this monitor.</summary>
    private void UpdateCompact(double workWidthDip, double workHeightDip)
    {
        bool compact = ConfigService.Current.Layout.Compact
            || MenuLayout.AutoCompact(workWidthDip, workHeightDip, FullWidth, BaseHeight + FullWidgetRowHeight());
        if (compact == _compactNow) return;
        _compactNow = compact;
        ApplyLayout();
    }

    private double FullWidgetRowHeight()
    {
        var w = Section(MenuLayout.Widgets);
        return _vm.Widgets.RowEnabled && w is { Visible: true } ? 96 * MenuLayout.Scale(w.Size) + 12 : 0;
    }

    private void RegisterLayoutCommands()
    {
        Reg("layout.reset", "Reset to default layout", "Layout", "", ResetLayout, keywords: "sections order compact default restore", destructive: true);
        Reg("layout.compact.toggle", "Compact mode on or off", "Layout", "", ToggleCompact, keywords: "small screen layout size");
    }

    public void ResetLayout()
    {
        if (SafeMode.IsOn) return;
        ConfigService.Current.Layout = MenuLayout.Default();
        ConfigService.Save();
        _compactNow = false;
        ApplyLayout();
        if (IsVisible) PositionOnActiveMonitor();
    }

    private void ToggleCompact()
    {
        if (SafeMode.IsOn) return;
        ConfigService.Current.Layout.Compact = !ConfigService.Current.Layout.Compact;
        ConfigService.Save();
        _compactNow = ConfigService.Current.Layout.Compact;
        ApplyLayout();
        if (IsVisible) PositionOnActiveMonitor(); // may turn compact back on if the full menu doesn't fit here
    }
}
