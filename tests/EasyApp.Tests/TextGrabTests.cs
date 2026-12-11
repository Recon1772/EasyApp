using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Screen text grab: text joining, scaling, the hotkey setting and a real OCR read.</summary>
public class TextGrabTests
{
    [Fact]
    public void Join_PutsEachLineOnItsOwnLine()
    {
        Assert.Equal("Hello world" + Environment.NewLine + "Second line", TextGrabText.Join(new[] { " Hello world ", "Second line" }, "en-US"));
    }

    [Fact]
    public void Join_RemovesSpacesBetweenCjkCharactersOnly()
    {
        Assert.Equal("日本語のテキスト ABC", TextGrabText.Join(new[] { "日 本 語 の テ キ ス ト ABC" }, "ja"));
        Assert.Equal("中文 text", TextGrabText.Join(new[] { "中 文 text" }, "zh-Hans-CN"));
        // Other languages keep their spaces.
        Assert.Equal("日 本", TextGrabText.Join(new[] { "日 本" }, "en-US"));
    }

    [Fact]
    public void Join_NoLines_IsEmpty() => Assert.Equal("", TextGrabText.Join(Array.Empty<string>(), "en-US"));

    [Theory]
    [InlineData(200, 40, 10000, 2.0)]      // small: doubled
    [InlineData(1200, 800, 10000, 1.0)]    // big enough
    [InlineData(6000, 100, 10000, 1.0)]    // doubling would pass the limit
    [InlineData(20000, 500, 10000, 0.5)]   // over the limit: shrunk
    public void ScaleFor(int w, int h, int max, double expected) => Assert.Equal(expected, TextGrabText.ScaleFor(w, h, max), 3);

    [Fact]
    public void DefaultHotkey_ParsesAndConfigDefaultIsSet()
    {
        Assert.Equal("Win+Shift+G", new AppConfig().TextGrabHotkey);
        Assert.True(HotkeyService.TryParse("Win+Shift+G", out uint mods, out int vk));
        Assert.Equal(0x8u | 0x4u, mods);
        Assert.Equal(0x47, vk);
        Assert.False(HotkeyService.TryParse("Off", out _, out _));
    }

    [Fact]
    public async Task Ocr_ReadsRenderedText()
    {
        if (TextGrabService.Languages().Count == 0) return; // no OCR language on this PC (CI): nothing to check
        BitmapSource? picture = null;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 400, 60));
                    dc.DrawText(new FormattedText("Nothing grabs 2026", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 28, Brushes.Black, 1.0), new Point(10, 10));
                }
                var bmp = new RenderTargetBitmap(400, 60, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(visual);
                bmp.Freeze();
                picture = bmp;
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw error;
        string? text = await TextGrabService.RecognizeAsync(picture!, TextGrabService.DefaultLanguage() ?? TextGrabService.Languages()[0].Tag);
        Assert.NotNull(text);
        Assert.Contains("2026", text);
    }
}
