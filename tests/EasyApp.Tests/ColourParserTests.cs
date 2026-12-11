using ColourPlugin;

namespace EasyApp.Tests;

/// <summary>The colour tool: parsing CSS-style colours and writing HEX, RGB and HSL.</summary>
public class ColourParserTests
{
    [Theory]
    [InlineData("#ff0000", "#FF0000", "rgb(255, 0, 0)", "hsl(0, 100%, 50%)")]
    [InlineData("#F80", "#FF8800", "rgb(255, 136, 0)", "hsl(32, 100%, 50%)")]
    [InlineData("  #00ff0080 ", "#00FF0080", "rgba(0, 255, 0, 0.5)", "hsla(120, 100%, 50%, 0.5)")]
    [InlineData("#0008", "#00000088", "rgba(0, 0, 0, 0.53)", "hsla(0, 0%, 0%, 0.53)")]
    [InlineData("rgb(255, 255, 255)", "#FFFFFF", "rgb(255, 255, 255)", "hsl(0, 0%, 100%)")]
    [InlineData("RGB(18 52 86)", "#123456", "rgb(18, 52, 86)", "hsl(210, 65%, 20%)")]
    [InlineData("rgba(0,0,255,0.25)", "#0000FF40", "rgba(0, 0, 255, 0.25)", "hsla(240, 100%, 50%, 0.25)")]
    [InlineData("rgb(100% 50% 0% / 50%)", "#FF800080", "rgba(255, 128, 0, 0.5)", "hsla(30, 100%, 50%, 0.5)")]
    [InlineData("hsl(120, 100%, 25%)", "#008000", "rgb(0, 128, 0)", "hsl(120, 100%, 25%)")]
    [InlineData("hsl(210deg 50% 40%)", "#336699", "rgb(51, 102, 153)", "hsl(210, 50%, 40%)")]
    [InlineData("hsla(-60, 100%, 50%, .5)", "#FF00FF80", "rgba(255, 0, 255, 0.5)", "hsla(300, 100%, 50%, 0.5)")]
    [InlineData("hsl(720, 0%, 50%)", "#808080", "rgb(128, 128, 128)", "hsl(0, 0%, 50%)")]
    public void Parses_AndWritesEveryFormat(string input, string hex, string rgb, string hsl)
    {
        Assert.True(ColourParser.TryParse(input, out var c), input);
        Assert.Equal(hex, ColourParser.Hex(c));
        Assert.Equal(rgb, ColourParser.Rgb(c));
        Assert.Equal(hsl, ColourParser.Hsl(c));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ff0000")]          // no #
    [InlineData("#ff000")]          // 5 digits
    [InlineData("#gg0000")]
    [InlineData("rgb(256, 0, 0)")]  // out of range
    [InlineData("rgb(-1, 0, 0)")]
    [InlineData("rgb(1, 2)")]
    [InlineData("rgba(0, 0, 0, 2)")]
    [InlineData("hsl(0, 101%, 50%)")]
    [InlineData("hsl(0, 50%, 50%")] // unclosed
    [InlineData("red")]             // names aren't supported
    public void Rejects_NonColours(string input)
    {
        Assert.False(ColourParser.TryParse(input, out _), input);
    }

    [Fact]
    public void Hsl_RoundTripsEveryPrimaryAndGrey()
    {
        foreach (var hex in new[] { "#FF0000", "#00FF00", "#0000FF", "#FFFF00", "#00FFFF", "#FF00FF", "#000000", "#FFFFFF", "#808080" })
        {
            Assert.True(ColourParser.TryParse(hex, out var c));
            Assert.True(ColourParser.TryParse(ColourParser.Hsl(c), out var back));
            Assert.Equal(hex, ColourParser.Hex(back));
        }
    }
}
