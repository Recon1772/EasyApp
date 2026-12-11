using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Windows Text size zoom (Shared/EasyApp.Theme/TextScale.cs).</summary>
public class TextScaleTests
{
    private static void OnSta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw error;
    }

    [Fact]
    public void Factor_IsBetweenOneAndTwoAndAQuarter()
    {
        double f = TextScale.Factor;
        Assert.InRange(f, 1.0, 2.25);
    }

    [Fact]
    public void Apply_ZoomsContent_GrowsWindow_AndGoesBack() => OnSta(() =>
    {
        var content = new Grid();
        var w = new Window { Width = 400, Height = 300, MinWidth = 200, Content = content, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        TextScale.Apply(w, 1.5);
        Assert.Equal(1.5, ((ScaleTransform)content.LayoutTransform).ScaleX);
        Assert.Equal(600, w.Width);
        Assert.Equal(450, w.Height);
        Assert.Equal(300, w.MinWidth);
        TextScale.Apply(w, 1.0);
        Assert.Equal(400, w.Width, 3);
        Assert.Equal(300, w.Height, 3);
    });

    [Fact]
    public void Apply_NeverGrowsPastTheWorkArea() => OnSta(() =>
    {
        var wa = SystemParameters.WorkArea;
        var w = new Window { Width = wa.Width * 0.8, Height = wa.Height * 0.8, Content = new Grid(), WindowStartupLocation = WindowStartupLocation.Manual, Left = wa.Left, Top = wa.Top };
        TextScale.Apply(w, 2.25);
        Assert.True(w.Width <= wa.Width && w.Height <= wa.Height);
        Assert.True(w.Left >= wa.Left && w.Top >= wa.Top);
    });

    [Fact]
    public void Apply_KeepSize_And_Skip() => OnSta(() =>
    {
        var kept = new Window { Width = 400, Height = 300, Content = new Grid() };
        TextScale.SetKeepSize(kept, true);
        TextScale.Apply(kept, 2);
        Assert.Equal(400, kept.Width);
        Assert.IsType<ScaleTransform>(((FrameworkElement)kept.Content).LayoutTransform);

        var skipped = new Window { Width = 400, Content = new Grid() };
        TextScale.SetSkip(skipped, true);
        TextScale.Apply(skipped, 2);
        Assert.Equal(400, skipped.Width);
        Assert.False(((FrameworkElement)skipped.Content).LayoutTransform is ScaleTransform);
    });
}
