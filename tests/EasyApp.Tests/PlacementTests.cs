using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Window monitor/position memory (Shared/EasyApp.Theme/Placement.cs).</summary>
public class PlacementTests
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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1,2,3")]
    [InlineData("a,b,c,d,0")]
    [InlineData("0,0,50,50,0")] // too small to be a real window
    public void TryParse_RejectsBrokenValues(string? s) => Assert.False(Placement.TryParse(s, out _, out _));

    [Fact]
    public void TryParse_ReadsRectAndMaximized()
    {
        Assert.True(Placement.TryParse("-1900,100,-300,900,1", out var r, out bool max));
        Assert.Equal(-1900, r.Left);
        Assert.Equal(900, r.Bottom);
        Assert.True(max);
    }

    [Fact]
    public void Restore_ThenCapture_RoundTrips_OnTheMainMonitor() => OnSta(() =>
    {
        var w = new Window { Width = 300, Height = 200, Content = new Grid() };
        new WindowInteropHelper(w).EnsureHandle();
        Assert.True(Placement.Restore(w, "100,120,700,520,0"));
        Assert.Equal(WindowStartupLocation.Manual, w.WindowStartupLocation);
        Assert.True(TextScale.GetKeepSize(w));
        Assert.Equal("100,120,700,520,0", Placement.Capture(w));
        w.Close();
    });

    [Fact]
    public void Restore_SkipsAMonitorThatIsGone() => OnSta(() =>
    {
        var w = new Window { Width = 300, Height = 200, Content = new Grid() };
        new WindowInteropHelper(w).EnsureHandle();
        // Far outside any real desktop, like a monitor that was unplugged.
        Assert.False(Placement.Restore(w, "-90000,-90000,-89000,-89000,0"));
        Assert.Equal(300, w.Width);
        Assert.False(TextScale.GetKeepSize(w));
        w.Close();
    });
}
