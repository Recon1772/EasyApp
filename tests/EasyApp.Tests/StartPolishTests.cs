using System.Runtime.InteropServices;
using System.Windows.Interop;
using EasyStart.Services;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>v2.21.0 polish: system shortcut order, and the Win key going to Windows when the app is frozen.</summary>
public class StartPolishTests
{
    [Fact]
    public void Ordered_PutsSavedIdsFirst_ThenTheRestInCatalogOrder()
    {
        var catalog = CatalogService.Shortcuts.Select(s => s.Id).ToList();
        Assert.Equal(catalog, CatalogService.Ordered([]).Select(s => s.Id)); // nothing saved: catalog order

        var order = new List<string> { "terminal", "nope", "FILES", "terminal" }; // unknown and repeated ids ignored, case ignored
        var ids = CatalogService.Ordered(order).Select(s => s.Id).ToList();
        Assert.Equal(catalog.Count, ids.Count);
        Assert.Equal(["terminal", "files"], ids.Take(2));
        Assert.Equal(catalog.Where(id => id is not ("terminal" or "files")), ids.Skip(2));
    }

    [Fact]
    public void ShortcutOrder_MissingInOldConfig_LoadsAsEmpty()
    {
        var c = System.Text.Json.JsonSerializer.Deserialize<AppConfig>("{\"shortcutOrder\":null}")!;
        ConfigService.Sanitize(c);
        Assert.NotNull(c.ShortcutOrder);
        Assert.Empty(c.ShortcutOrder);
    }

    [Fact]
    public void IsThreadHung_TrueOnlyWhileTheThreadStopsReadingMessages()
    {
        uint threadId = 0;
        using var created = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            using var window = new HwndSource(new HwndSourceParameters("hung test") { Width = 10, Height = 10 });
            created.Set();
            // Busy, never reading messages: Windows calls it hung after about 5 s. (A blocking Wait on an STA
            // thread still pumps some messages, so it would not count as hung.)
            while (!release.IsSet) Thread.SpinWait(1000);
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        created.Wait();
        try
        {
            Assert.False(KeyboardHook.IsThreadHung(threadId));
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (!KeyboardHook.IsThreadHung(threadId) && DateTime.UtcNow < deadline) Thread.Sleep(250);
            Assert.True(KeyboardHook.IsThreadHung(threadId));
        }
        finally
        {
            release.Set();
            t.Join();
        }
        Assert.False(KeyboardHook.IsThreadHung(GetCurrentThreadId())); // a thread with no hung windows
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
