using System.Globalization;
using System.Text.RegularExpressions;

namespace ColourPlugin;

/// <summary>A colour with 0–255 channels and alpha 0–1.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, double A = 1);

/// <summary>Reads CSS-style colours (#rgb, #rrggbb, #rrggbbaa, rgb(), rgba(), hsl(), hsla()) and writes them back in each format.</summary>
public static class ColourParser
{
    private const string Num = @"[+-]?(?:\d+\.?\d*|\.\d+)";
    private static readonly Regex HexRx = new(@"^#([0-9a-f]{3}|[0-9a-f]{4}|[0-9a-f]{6}|[0-9a-f]{8})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Commas or spaces between parts; the alpha after a comma or "/". Percentages are allowed where CSS allows them.
    private static readonly Regex RgbRx = new($@"^rgba?\(\s*({Num}%?)\s*[,\s]\s*({Num}%?)\s*[,\s]\s*({Num}%?)\s*(?:[,/]\s*({Num}%?)\s*)?\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HslRx = new($@"^hsla?\(\s*({Num})(?:deg)?\s*[,\s]\s*({Num})%?\s*[,\s]\s*({Num})%?\s*(?:[,/]\s*({Num}%?)\s*)?\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryParse(string text, out Rgba colour)
    {
        colour = default;
        text = text.Trim();
        if (HexRx.Match(text) is { Success: true } hex) return TryHex(hex.Groups[1].Value, out colour);

        if (RgbRx.Match(text) is { Success: true } rgb)
        {
            if (!TryChannel(rgb.Groups[1].Value, out byte r) || !TryChannel(rgb.Groups[2].Value, out byte g) || !TryChannel(rgb.Groups[3].Value, out byte b)) return false;
            if (!TryAlpha(rgb.Groups[4].Value, out double a)) return false;
            colour = new Rgba(r, g, b, a);
            return true;
        }

        if (HslRx.Match(text) is { Success: true } hsl)
        {
            double h = D(hsl.Groups[1].Value), s = D(hsl.Groups[2].Value), l = D(hsl.Groups[3].Value);
            if (s is < 0 or > 100 || l is < 0 or > 100 || !TryAlpha(hsl.Groups[4].Value, out double a)) return false;
            colour = FromHsl(h, s / 100, l / 100, a);
            return true;
        }
        return false;
    }

    private static bool TryHex(string h, out Rgba colour)
    {
        if (h.Length <= 4) h = string.Concat(h.Select(c => new string(c, 2))); // #f80 → #ff8800
        byte P(int i) => byte.Parse(h.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        colour = new Rgba(P(0), P(2), P(4), h.Length == 8 ? P(6) / 255.0 : 1);
        return true;
    }

    private static double D(string s) => double.Parse(s.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static bool TryChannel(string s, out byte value)
    {
        double v = s.EndsWith('%') ? D(s) / 100 * 255 : D(s);
        value = 0;
        if (v is < 0 or > 255.0001) return false;
        value = (byte)Math.Round(Math.Min(v, 255), MidpointRounding.AwayFromZero);
        return true;
    }

    private static bool TryAlpha(string s, out double a)
    {
        a = s.Length == 0 ? 1 : s.EndsWith('%') ? D(s) / 100 : D(s);
        return a is >= 0 and <= 1;
    }

    public static Rgba FromHsl(double h, double s, double l, double a = 1)
    {
        h = ((h % 360) + 360) % 360 / 360;
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        byte C(double t)
        {
            t = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
            double v = t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
            return (byte)Math.Round(v * 255);
        }
        return new Rgba(C(h + 1.0 / 3), C(h), C(h - 1.0 / 3), a);
    }

    /// <summary>Hue in degrees, saturation and lightness 0–1.</summary>
    public static (double H, double S, double L) ToHsl(Rgba c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
        if (d == 0) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    private static string A(double a) => a.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Hex(Rgba c) => c.A < 1 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}{(byte)Math.Round(c.A * 255):X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    public static string Rgb(Rgba c) => c.A < 1 ? $"rgba({c.R}, {c.G}, {c.B}, {A(c.A)})" : $"rgb({c.R}, {c.G}, {c.B})";

    public static string Hsl(Rgba c)
    {
        var (h, s, l) = ToHsl(c);
        string body = $"{Math.Round(h) % 360}, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%";
        return c.A < 1 ? $"hsla({body}, {A(c.A)})" : $"hsl({body})";
    }
}
