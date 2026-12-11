using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyApp.Tests;

/// <summary>Dot-matrix clock widget: rendering and its place in the widget list.</summary>
public class DotClockTests
{
    private static string Row(List<DotCell> cells, int columns, int row) =>
        new(cells.Skip(row * columns).Take(columns).Select(c => c.On ? '#' : '.').ToArray());

    [Fact]
    public void Render_HHmm_IsSevenRowsWithGaps()
    {
        var (cells, cols) = DotMatrix.Render("12:45");
        Assert.Equal(4 * 5 + 1 + 4, cols); // four digits, a 1-wide colon, a gap between each
        Assert.Equal(cols * DotMatrix.Rows, cells.Count);
        // "1" gap "2" gap ":" gap "4" gap "5", top and colon rows.
        Assert.Equal("..#....###.......#..#####", Row(cells, cols, 0));
        Assert.Equal("..#.....#...#.#####.....#", Row(cells, cols, 4));
    }

    [Fact]
    public void Render_ColonIsTheAccent_AndUnknownCharactersAreSkipped()
    {
        var (cells, cols) = DotMatrix.Render("9:05 PM");
        Assert.Equal(5 + 1 + 1 + 1 + 5 + 1 + 5, cols);
        var lit = cells.Where(c => c.On).ToList();
        Assert.Equal(2, lit.Count(c => c.Accent)); // the colon's two dots
        Assert.True(lit.Count > 20);
    }

    [Fact]
    public void CopyInto_SameSize_ChangesTheShownCells_OtherSizeRefuses()
    {
        var (shown, cols) = DotMatrix.Render("12:45");
        var keep = shown[0];
        var (next, _) = DotMatrix.Render("12:46");
        Assert.True(DotMatrix.CopyInto(shown, next));
        Assert.Same(keep, shown[0]);
        for (int row = 0; row < DotMatrix.Rows; row++) Assert.Equal(Row(next, cols, row), Row(shown, cols, row));

        var (longer, _) = DotMatrix.Render("10:00");
        var (shorter, _) = DotMatrix.Render("9:59");
        Assert.False(DotMatrix.CopyInto(shorter, longer));
    }

    [Fact]
    public void Widget_IsKnown_AndOffByDefault()
    {
        var w = WidgetLayout.Normalize(null).Single(x => x.Id == WidgetLayout.DotClock);
        Assert.False(w.Visible);
        Assert.Equal("dotClock", WidgetLayout.DotClock); // saved in config: never rename
    }
}
