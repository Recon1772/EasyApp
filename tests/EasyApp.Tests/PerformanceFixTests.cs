using System.Threading;
using System.Windows.Automation.Peers;
using EasyFile.Controls;
using EasyFile.ViewModels;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>v2.17.1 speed fixes: file rows as single accessibility items, and Icon Studio's startup check without Icon Studio.</summary>
public sealed class PerformanceFixTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static void OnSta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Fact]
    public void FileRows_AreSingleItems_WithoutCellChildren() => OnSta(() =>
    {
        var list = new FileListView
        {
            ItemsSource = new[]
            {
                new FileItem("a.txt", @"C:\x\a.txt", false, 10, new DateTime(2026, 12, 6, 10, 7, 0), DateTime.MinValue, FileAttributes.Normal),
                new FileItem("b", @"C:\x\b", true, -1, new DateTime(2026, 12, 6, 10, 7, 0), DateTime.MinValue, FileAttributes.Directory),
            },
        };
        // Rows exist for automation only once the list is shown (off-screen, never activated).
        var w = new System.Windows.Window { Content = list, Width = 400, Height = 300, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.None };
        try
        {
            w.Show();
            w.UpdateLayout();
            var peer = UIElementAutomationPeer.CreatePeerForElement(list);
            Assert.IsAssignableFrom<ListBoxAutomationPeer>(peer);
            var rows = peer.GetChildren();
            Assert.NotNull(rows);
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.Null(r.GetChildren()));
        }
        finally { w.Close(); }
    });

    [Fact]
    public void AccessibleName_SaysNameTypeSizeAndDate()
    {
        var file = new FileItem("report.pdf", @"C:\x\report.pdf", false, 2048, new DateTime(2026, 12, 6, 10, 7, 0), DateTime.MinValue, FileAttributes.Normal);
        Assert.StartsWith("report.pdf, PDF file, ", file.AccessibleName);
        Assert.EndsWith(", modified 2026-12-06 10:07", file.AccessibleName);

        // A folder whose size isn't known yet has no empty part.
        var folder = new FileItem("Docs", @"C:\x\Docs", true, -1, new DateTime(2026, 12, 6, 10, 7, 0), DateTime.MinValue, FileAttributes.Directory);
        Assert.Equal("Docs, Folder, modified 2026-12-06 10:07", folder.AccessibleName);
    }

    [Fact]
    public void IconStudioCheck_LoadsIconStudio_OnlyWhenAFileIsMissing()
    {
        string icon = _t.File(@"store\a.ico");
        string portable = _t.File(@"folder\.win11icon.ico");
        string Esc(string p) => p.Replace(@"\", @"\\");
        string List(string name, string json) => System.IO.Path.GetDirectoryName(_t.File($@"{name}\backups.json", json))!;

        Assert.False(IconStudioLauncher.NeedsFullCheck(List("empty", "[]")));
        Assert.False(IconStudioLauncher.NeedsFullCheck(List("ok", $"[{{\"AppliedIconPath\":\"{Esc(icon)}\"}},{{\"AppliedIconPath\":\"\"}}]")));
        Assert.True(IconStudioLauncher.NeedsFullCheck(List("missing", $"[{{\"AppliedIconPath\":\"{Esc(icon)}.gone\"}}]")));
        // The portable copy next to the folder still shows the icon.
        Assert.False(IconStudioLauncher.NeedsFullCheck(List("portable",
            $"[{{\"AppliedIconPath\":\"{Esc(icon)}.gone\",\"LocalPortableIconPath\":\"{Esc(portable)}\"}}]")));
        // Damaged or unexpected lists go to Icon Studio's own check, which reports them.
        Assert.True(IconStudioLauncher.NeedsFullCheck(List("damaged", "[{\"AppliedIconPath\":")));
        Assert.True(IconStudioLauncher.NeedsFullCheck(List("object", "{}")));
    }
}
