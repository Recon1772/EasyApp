using System.Windows;
using System.Windows.Media;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>The shared palette in Shared/EasyApp.Theme.</summary>
public class ThemeTests
{
    [Theory]
    [InlineData("#D71921", "#FFFFFF")] // Nothing red: white text
    [InlineData("#3D7BFF", "#FFFFFF")]
    [InlineData("#FFFFFF", "#000000")] // white accent: black text, never white on white
    [InlineData("#FFC800", "#000000")]
    [InlineData("#2BD96B", "#000000")]
    public void OnAccent_StaysReadable(string accent, string expected)
    {
        var c = Palette.OnAccent(Palette.ParseColor(accent, Palette.DefaultAccent));
        Assert.Equal(expected, Palette.ToHex(c));
    }

    [Fact]
    public void Presets_StartWithNothingRed_AndAreValid()
    {
        Assert.Equal("#D71921", Palette.AccentPresets[0].Hex);
        Assert.Equal(Palette.ToHex(Palette.DefaultAccent), Palette.AccentPresets[0].Hex);
        foreach (var (_, hex) in Palette.AccentPresets)
            Assert.Equal(hex, Palette.ToHex(Palette.ParseColor(hex, Colors.Transparent)));
    }

    [Fact]
    public void Apply_WritesEveryBrush_ForBothThemes()
    {
        foreach (bool light in new[] { false, true })
        {
            var r = new ResourceDictionary();
            Palette.Apply(r, light, Palette.DefaultAccent, translucentBackground: false);
            foreach (var key in new[] { "BgBrush", "SolidBgBrush", "FgBrush", "SubBrush", "LineBrush", "CardBrush", "MenuBrush",
                                        "HoverBrush", "SelectBrush", "TrackBrush", "AccentBrush", "OnAccentBrush", "AccentTextBrush", "DotGridBrush" })
                Assert.True(r.Contains(key), $"{key} missing (light={light})");
            Assert.Equal(light ? Colors.White : Colors.Black, ((SolidColorBrush)r["SolidBgBrush"]).Color);
        }
    }

    [Fact]
    public void ApplyHighContrast_UsesSystemColours_ForEveryBrush()
    {
        var normal = new ResourceDictionary();
        Palette.Apply(normal, light: false, Palette.DefaultAccent, translucentBackground: false);
        var hc = new ResourceDictionary();
        Palette.ApplyHighContrast(hc);
        foreach (var key in normal.Keys)
            Assert.True(hc.Contains(key), $"{key} missing in high contrast");

        Color C(string key) => ((SolidColorBrush)hc[key]).Color;
        Assert.Equal(Palette.SystemColor(Palette.ColorWindow), C("SolidBgBrush"));
        Assert.Equal(Palette.SystemColor(Palette.ColorWindowText), C("FgBrush"));
        Assert.Equal(Palette.SystemColor(Palette.ColorHighlight), C("SelectBrush"));
        Assert.Equal(Palette.SystemColor(Palette.ColorHighlightText), C("SelectFgBrush"));
        Assert.Equal(Palette.SystemColor(Palette.ColorHighlight), C("AccentBrush"));
    }

    [Fact]
    public void AccentText_IsReadable_ForEveryPreset_OnBothThemes()
    {
        foreach (bool light in new[] { false, true })
            foreach (var (name, hex) in Palette.AccentPresets)
            {
                var r = new ResourceDictionary();
                Palette.Apply(r, light, Palette.ParseColor(hex, Palette.DefaultAccent), translucentBackground: false);
                var text = ((SolidColorBrush)r["AccentTextBrush"]).Color;
                var bg = ((SolidColorBrush)r["SolidBgBrush"]).Color;
                double contrast = Palette.Contrast(text, bg);
                Assert.True(contrast >= 3, $"{name} light={light}: {contrast:0.00}");
            }
    }

    [Fact]
    public void AccentText_KeepsAccent_WhenAlreadyReadable()
    {
        Assert.Equal(Palette.DefaultAccent, Palette.AccentText(Palette.DefaultAccent, light: true));
        Assert.Equal(Palette.DefaultAccent, Palette.AccentText(Palette.DefaultAccent, light: false));
    }
}
