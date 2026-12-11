using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Quick preview loading (off the UI thread, from real temp files).</summary>
public class PreviewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nothing-preview-" + Guid.NewGuid().ToString("N"));

    public PreviewTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string Write(string name, byte[] bytes)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    [Fact]
    public async Task Text_files_are_read_and_long_ones_cut()
    {
        string small = Write("notes.txt", Encoding.UTF8.GetBytes("hello\nworld"));
        var c = await PreviewService.LoadAsync(small, false, 400, default);
        Assert.Equal(PreviewKind.Text, c.Kind);
        Assert.Equal("hello\nworld", c.Text);

        string big = Write("big.log", Encoding.UTF8.GetBytes(new string('x', PreviewService.TextBytes + 10)));
        c = await PreviewService.LoadAsync(big, false, 400, default);
        Assert.EndsWith("…", c.Text);
        Assert.Equal(PreviewService.TextBytes + 2, c.Text!.Length);
    }

    [Fact]
    public async Task Unknown_types_that_look_like_text_are_shown_as_text()
    {
        string p = Write("README", Encoding.UTF8.GetBytes("plain words"));
        var c = await PreviewService.LoadAsync(p, false, 400, default);
        Assert.Equal(PreviewKind.Text, c.Kind);
    }

    [Fact]
    public async Task Pictures_are_decoded_small_and_frozen()
    {
        var bmp = BitmapSource.Create(1200, 600, 96, 96, PixelFormats.Bgr32, null, new byte[1200 * 600 * 4], 1200 * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        string p = Write("photo.png", ms.ToArray());

        var c = await PreviewService.LoadAsync(p, false, 300, default);
        Assert.Equal(PreviewKind.Image, c.Kind);
        Assert.True(c.Image!.IsFrozen);
        Assert.Equal(300, c.Image.PixelWidth);
        Assert.Contains("1200×600", c.Details);
    }

    [Fact]
    public async Task Pdf_first_page_is_rendered()
    {
        string p = Write("doc.pdf", MinimalPdf());
        var c = await PreviewService.LoadAsync(p, false, 200, default);
        Assert.Equal(PreviewKind.Image, c.Kind);
        Assert.Equal(200, c.Image!.PixelWidth);
        Assert.Contains("1 page", c.Details);
    }

    [Fact]
    public async Task Binary_files_without_a_handler_get_an_info_card()
    {
        string p = Write("data.zzbin", new byte[] { 0, 1, 2, 0, 255 });
        var c = await PreviewService.LoadAsync(p, false, 200, default);
        Assert.Equal(PreviewKind.Info, c.Kind);
        Assert.Equal("No preview for this type.", c.Message);
    }

    [Fact]
    public async Task A_missing_file_says_so()
    {
        var c = await PreviewService.LoadAsync(Path.Combine(_dir, "gone.txt"), false, 200, default);
        Assert.Equal(PreviewKind.Info, c.Kind);
        Assert.Contains("isn't there", c.Message);
    }

    [Fact]
    public async Task A_cancelled_load_stops()
    {
        string p = Write("a.txt", Encoding.UTF8.GetBytes("x"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PreviewService.LoadAsync(p, false, 200, cts.Token));
    }

    [Fact]
    public void Online_only_files_are_recognised()
    {
        Assert.True(PreviewService.IsOnlineOnly((FileAttributes)0x400000));
        Assert.True(PreviewService.IsOnlineOnly(FileAttributes.Offline | FileAttributes.Archive));
        Assert.False(PreviewService.IsOnlineOnly(FileAttributes.Archive | FileAttributes.ReadOnly));
    }

    [Fact]
    public void Sizes_read_well()
    {
        Assert.Equal("0 bytes", PreviewService.Size(0));
        Assert.Equal($"{1023:N0} bytes", PreviewService.Size(1023));
        Assert.Equal($"{1.5:0.#} KB", PreviewService.Size(1536));
        Assert.Equal("5 MB", PreviewService.Size(5L * 1024 * 1024));
    }

    /// <summary>A one-page blank PDF with a correct cross-reference table.</summary>
    private static byte[] MinimalPdf()
    {
        var objs = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objs.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n");
        }
        int xref = sb.Length;
        sb.Append($"xref\n0 {objs.Length + 1}\n0000000000 65535 f \n");
        foreach (int o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objs.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
