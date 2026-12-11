using System.Globalization;
using System.Windows.Threading;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>One dot of the dot-matrix clock. Changeable, so a new time only switches dots instead of rebuilding them.</summary>
public sealed class DotCell : ObservableObject
{
    private bool _on, _accent;

    public DotCell(bool on, bool accent) { _on = on; _accent = accent; }

    public bool On { get => _on; set => Set(ref _on, value); }
    public bool Accent { get => _accent; set => Set(ref _accent, value); }
}

/// <summary>5×7 dot-matrix rendering of a time ("12:45"), Nothing Glyph style.</summary>
public static class DotMatrix
{
    public const int Rows = 7;

    // Each digit: 7 rows of 5 columns, '#' = lit.
    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['0'] = new[] { " ### ", "#   #", "#  ##", "# # #", "##  #", "#   #", " ### " },
        ['1'] = new[] { "  #  ", " ##  ", "  #  ", "  #  ", "  #  ", "  #  ", " ### " },
        ['2'] = new[] { " ### ", "#   #", "    #", "   # ", "  #  ", " #   ", "#####" },
        ['3'] = new[] { "#####", "   # ", "  #  ", "   # ", "    #", "#   #", " ### " },
        ['4'] = new[] { "   # ", "  ## ", " # # ", "#  # ", "#####", "   # ", "   # " },
        ['5'] = new[] { "#####", "#    ", "#### ", "    #", "    #", "#   #", " ### " },
        ['6'] = new[] { "  ## ", " #   ", "#    ", "#### ", "#   #", "#   #", " ### " },
        ['7'] = new[] { "#####", "    #", "   # ", "  #  ", " #   ", " #   ", " #   " },
        ['8'] = new[] { " ### ", "#   #", "#   #", " ### ", "#   #", "#   #", " ### " },
        ['9'] = new[] { " ### ", "#   #", "#   #", " ####", "    #", "   # ", " ##  " },
        [':'] = new[] { " ", " ", "#", " ", "#", " ", " " },
    };

    /// <summary>
    /// The dots row by row (<see cref="Rows"/> rows of the returned column count), one blank column between
    /// characters. The colon is in the accent colour; characters it doesn't know are left out.
    /// </summary>
    public static (List<DotCell> Cells, int Columns) Render(string text)
    {
        var chars = text.Where(Glyphs.ContainsKey).ToList();
        int columns = chars.Sum(c => Glyphs[c][0].Length) + Math.Max(0, chars.Count - 1);
        var cells = new List<DotCell>(columns * Rows);
        for (int row = 0; row < Rows; row++)
            for (int i = 0; i < chars.Count; i++)
            {
                if (i > 0) cells.Add(new DotCell(false, false));
                foreach (char px in Glyphs[chars[i]][row]) cells.Add(new DotCell(px == '#', chars[i] == ':'));
            }
        return (cells, columns);
    }

    /// <summary>
    /// Copies the dots of <paramref name="next"/> into the cells already on screen. False (nothing changed) when the
    /// sizes differ, e.g. "9:59" → "10:00"; then the caller replaces the whole list.
    /// </summary>
    public static bool CopyInto(List<DotCell> shown, List<DotCell> next)
    {
        if (shown.Count != next.Count || shown.Count == 0) return false;
        for (int i = 0; i < shown.Count; i++)
        {
            shown[i].On = next[i].On;
            shown[i].Accent = next[i].Accent;
        }
        return true;
    }
}

/// <summary>
/// Optional dot-matrix clock card. Redraws once a minute, on the minute, and only while the menu is open.
/// </summary>
public sealed class DotClockWidget : Widget
{
    private DispatcherTimer? _tick;
    private List<DotCell> _dots = new();
    private int _columns = 1;
    private string _time = "", _drawn = "";

    public override string Id => WidgetLayout.DotClock;

    public List<DotCell> Dots { get => _dots; private set => Set(ref _dots, value); }
    public int Columns { get => _columns; private set => Set(ref _columns, value); }
    /// <summary>The time as text, for screen readers.</summary>
    public string TimeText { get => _time; private set => Set(ref _time, value); }

    public override void Open()
    {
        _tick = new DispatcherTimer(DispatcherPriority.Background);
        _tick.Tick += (_, _) => Draw();
        Draw();
    }

    public override void Close()
    {
        _tick?.Stop();
        _tick = null;
        // The dots stay as they are: the next open only changes the ones a new time needs.
    }

    private void Draw()
    {
        var now = DateTime.Now;
        bool twelve = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('h');
        string text = now.ToString(twelve ? "h:mm" : "HH:mm", CultureInfo.InvariantCulture);
        if (text != _drawn)
        {
            _drawn = text;
            var (cells, cols) = DotMatrix.Render(text);
            if (cols != Columns || !DotMatrix.CopyInto(Dots, cells))
            {
                Columns = cols;
                Dots = cells;
            }
            TimeText = now.ToString("t", CultureInfo.CurrentCulture);
        }
        if (_tick == null) return;
        // Next tick just after the next minute starts.
        _tick.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(50);
        _tick.Start();
    }
}
