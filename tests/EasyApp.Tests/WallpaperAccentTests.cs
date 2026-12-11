using System.Windows.Media;
using EasyStart.Services;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Accent from wallpaper: picking the main colour, and keeping it readable in both themes.</summary>
public class WallpaperAccentTests
{
    /// <summary>BGRA pixels: <paramref name="count"/> of each colour.</summary>
    private static byte[] Pixels(params (Color C, int Count)[] parts)
    {
        var list = new List<byte>();
        foreach (var (c, n) in parts)
            for (int i = 0; i < n; i++) list.AddRange(new[] { c.B, c.G, c.R, (byte)255 });
        return list.ToArray();
    }

    [Fact]
    public void Pick_TheMostColourfulHue_IgnoringGreys()
    {
        var px = Pixels((Colors.Gray, 600), (Colors.Black, 300), (Color.FromRgb(20, 120, 230), 80), (Color.FromRgb(230, 60, 40), 20));
        var c = WallpaperAccent.Pick(px)!.Value;
        Assert.True(c.B > c.R && c.B > c.G, $"expected blue, got {Palette.ToHex(c)}");
    }

    [Fact]
    public void Pick_GreyPicture_HasNoColour()
    {
        Assert.Null(WallpaperAccent.Pick(Pixels((Colors.Gray, 500), (Colors.White, 500), (Color.FromRgb(200, 10, 10), 3))));
        Assert.Null(WallpaperAccent.Pick(Array.Empty<byte>()));
    }

    [Theory]
    [InlineData("#FFE600")] // bright yellow: too light on white
    [InlineData("#0A0A40")] // near-black navy: too dark on black
    [InlineData("#2BD96B")]
    [InlineData("#D71921")]
    [InlineData("#7F7F80")] // almost grey: gets some colour
    public void Readable_PassesInBothThemes(string hex)
    {
        var c = WallpaperAccent.Readable(Palette.ParseColor(hex, Colors.Red));
        Assert.True(Palette.Contrast(c, Colors.White) >= 4.5, $"{Palette.ToHex(c)} on white");
        Assert.True(Palette.Contrast(c, Colors.Black) >= 4.5, $"{Palette.ToHex(c)} on black");
        Assert.True(Palette.Contrast(Palette.OnAccent(c), c) >= 4.5, $"text on {Palette.ToHex(c)}");
        // The theme's accent-text colour needs no further change.
        Assert.Equal(c, Palette.AccentText(c, light: true));
        Assert.Equal(c, Palette.AccentText(c, light: false));
        Assert.True(WallpaperAccent.Saturation(c) >= 0.3);
    }

    [Fact]
    public void Readable_KeepsTheHue()
    {
        var c = WallpaperAccent.Readable(Color.FromRgb(255, 230, 0)); // yellow
        Assert.True(c.R >= c.G && c.G > c.B, $"expected a darker yellow, got {Palette.ToHex(c)}");
    }

    [Fact]
    public void AccentFromWallpaper_IsPerProfile()
    {
        var c = new AppConfig();
        ConfigService.Sanitize(c);
        c.AccentFromWallpaper = true;
        var work = ProfileService.Create(c, "Work");
        ProfileService.Switch(c, work.Id);
        c.AccentFromWallpaper = false;
        ProfileService.Switch(c, c.Profiles[0].Id);
        Assert.True(c.AccentFromWallpaper);
    }
}
