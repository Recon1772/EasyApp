namespace EasyStart.Services;

/// <summary>One section of the Start menu in the layout editor.</summary>
public sealed class LayoutSection
{
    /// <summary>One of <see cref="MenuLayout.Ids"/>. Saved: never rename.</summary>
    public string Id { get; set; } = "";
    /// <summary>"left" or "right" (only sections in <see cref="MenuLayout.CanMove"/> may be on the right).</summary>
    public string Column { get; set; } = MenuLayout.Left;
    /// <summary>"s", "m" or "l".</summary>
    public string Size { get; set; } = "m";
    public bool Visible { get; set; } = true;
}

/// <summary>Where the menu's sections go, their size, and compact mode (config <c>layout</c>).</summary>
public sealed class MenuLayoutConfig
{
    /// <summary>In order, top to bottom within each column.</summary>
    public List<LayoutSection> Sections { get; set; } = new();
    /// <summary>Smaller menu: 4 columns, small tiles, no widgets row or Recent and Notes.</summary>
    public bool Compact { get; set; }
}

/// <summary>Pure rules for <see cref="MenuLayoutConfig"/>; the window applies it in MainWindow.Layout.cs.</summary>
public static class MenuLayout
{
    public const string Left = "left", Right = "right";
    public const string Search = "search", Pins = "pins", Folders = "folders", Widgets = "widgets",
        Recent = "recent", Toggles = "toggles", Shortcuts = "shortcuts";

    /// <summary>Every section, in the default order.</summary>
    public static readonly string[] Ids = { Search, Pins, Folders, Widgets, Recent, Toggles, Shortcuts };

    public static string NameOf(string id) => id switch
    {
        Search => "Search box",
        Pins => "Pinned apps",
        Folders => "Pinned folders",
        Widgets => "Widgets row",
        Recent => "Recent and notes",
        Toggles => "Quick toggles",
        Shortcuts => "System shortcuts",
        _ => id,
    };

    /// <summary>Sections that fit both the wide left part and the narrow right column.</summary>
    public static bool CanMove(string id) => id is Toggles or Shortcuts;

    /// <summary>The menu as it was before the layout editor.</summary>
    public static MenuLayoutConfig Default() => new()
    {
        Sections = Ids.Select(id => new LayoutSection { Id = id, Column = id is Toggles or Shortcuts ? Right : Left }).ToList(),
    };

    /// <summary>Drops unknown and repeated sections, fixes bad values and adds missing sections at their default place.</summary>
    public static MenuLayoutConfig Normalize(MenuLayoutConfig? layout)
    {
        if (layout == null) return Default();
        var known = new HashSet<string>(Ids);
        var seen = new HashSet<string>();
        var list = new List<LayoutSection>();
        foreach (var s in layout.Sections ?? new())
        {
            if (s == null || !known.Contains(s.Id) || !seen.Add(s.Id)) continue;
            if (s.Size is not ("s" or "m" or "l")) s.Size = "m";
            s.Column = CanMove(s.Id) && s.Column == Right ? Right : Left;
            list.Add(s);
        }
        foreach (var d in Default().Sections.Where(d => !seen.Contains(d.Id)))
        {
            // Insert after the section that comes before it by default, so a new section lands where it belongs.
            int at = Array.IndexOf(Ids, d.Id);
            int after = at == 0 ? -1 : list.FindIndex(x => x.Id == Ids[at - 1]);
            list.Insert(after + 1, d);
        }
        layout.Sections = list;
        return layout;
    }

    /// <summary>Visible sections of one column, in order.</summary>
    public static List<LayoutSection> InColumn(MenuLayoutConfig layout, string column) =>
        layout.Sections.Where(s => s.Visible && s.Column == column).ToList();

    /// <summary>Moves a section one place up (-1) or down (+1) in the list.</summary>
    public static void Move(MenuLayoutConfig layout, string id, int delta)
    {
        int from = layout.Sections.FindIndex(s => s.Id == id), to = from + delta;
        if (from < 0 || to < 0 || to >= layout.Sections.Count) return;
        var s = layout.Sections[from];
        layout.Sections.RemoveAt(from);
        layout.Sections.Insert(to, s);
    }

    /// <summary>Zoom of a section for its size.</summary>
    public static double Scale(string size) => size switch { "s" => 0.86, "l" => 1.16, _ => 1.0 };

    /// <summary>Pinned tile height and icon size for a size (compact always uses small).</summary>
    public static (double Tile, double Icon) TileSize(string size) => size switch
    {
        "s" => (68, 28),
        "l" => (100, 40),
        _ => (84, 34),
    };

    /// <summary>Height of the Recent and notes cards for a size.</summary>
    public static double RecentHeight(string size) => size switch { "s" => 110, "l" => 200, _ => 150 };

    /// <summary>
    /// Compact turns on by itself when the full menu doesn't fit the monitor's work area
    /// (in DIPs at 100 % text size), instead of shrinking everything to fit.
    /// </summary>
    public static bool AutoCompact(double workWidthDip, double workHeightDip, double fullWidth, double fullHeight) =>
        workWidthDip > 0 && workHeightDip > 0 && (workWidthDip - 24 < fullWidth || workHeightDip - 24 < fullHeight);
}
