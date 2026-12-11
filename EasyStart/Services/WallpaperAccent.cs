using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using EasyApp.Theme;

namespace EasyStart.Services;

/// <summary>
/// "Accent from wallpaper": picks the main colour of the desktop wallpaper and moves its brightness to a
/// level where text stays readable in both themes (see <see cref="Readable"/>). Reading and decoding the
/// picture runs off the UI thread; the result is cached until the wallpaper file changes.
/// </summary>
public static class WallpaperAccent
{
    /// <summary>The last colour picked, or null (not read yet, or a wallpaper with no clear colour).</summary>
    public static Color? Current { get; private set; }

    private static string _source = "";
    private static int _busy;

    /// <summary>
    /// Re-reads the wallpaper if it changed since last time, then calls <paramref name="changed"/> on the UI thread
    /// when the picked colour is different. Does nothing while a read is already running.
    /// </summary>
    public static void Refresh(Action changed)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        var dispatcher = Application.Current.Dispatcher;
        Task.Run(() =>
        {
            try
            {
                var (source, color) = Read(_source);
                if (source == _source) return; // same wallpaper as before
                _source = source;
                if (color == Current) return;
                dispatcher.BeginInvoke(() => { Current = color; changed(); });
            }
            catch (Exception ex) { Log.Warn($"Reading the wallpaper colour failed: {ex.Message}"); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
    }

    /// <summary>A key for the current wallpaper (file + time, or the solid colour) and its readable accent.</summary>
    private static (string Source, Color? Color) Read(string previous)
    {
        string? file = WallpaperFile();
        if (file != null)
        {
            string key = file + "|" + File.GetLastWriteTimeUtc(file).Ticks;
            if (key == previous) return (key, Current);
            return (key, Pick(file) is { } c ? Readable(c) : null);
        }
        // No picture: a solid colour background.
        string solid = SolidBackground() is { } s ? Palette.ToHex(s) : "none";
        if (solid == previous) return (solid, Current);
        return (solid, SolidBackground() is { } bg && Saturation(bg) >= 0.2 ? Readable(bg) : null);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(int action, int param, StringBuilder value, int winIni);

    /// <summary>The wallpaper picture: the set file, or Windows' copy of it (also used by slideshows), or null.</summary>
    private static string? WallpaperFile()
    {
        var sb = new StringBuilder(520);
        if (SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, sb.Capacity, sb, 0))
        {
            string path = sb.ToString();
            if (path.Length > 0 && File.Exists(path)) return path;
            if (path.Length == 0) return null; // solid colour
        }
        string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }

    private static Color? SolidBackground()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            var parts = (k?.GetValue("Background") as string ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && byte.TryParse(parts[0], out var r) && byte.TryParse(parts[1], out var g) && byte.TryParse(parts[2], out var b))
                return Color.FromRgb(r, g, b);
        }
        catch { }
        return null;
    }

    /// <summary>Decodes the picture small (64 px wide) and picks its colour.</summary>
    private static Color? Pick(string file)
    {
        var bmp = new BitmapImage();
        using (var fs = File.OpenRead(file))
        {
            bmp.BeginInit();
            bmp.StreamSource = fs;
            bmp.DecodePixelWidth = 64;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
        }
        bmp.Freeze();
        var src = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        return Pick(px);
    }

    // ---- Pure parts (tested) -----------------------------------------------------------------

    /// <summary>
    /// The wallpaper's main colour from BGRA pixels: the hue (in 24 buckets) with the most colourful
    /// pixels, averaged. Grey, near-black and near-white pixels don't count; null when nearly all are.
    /// </summary>
    public static Color? Pick(byte[] bgra)
    {
        const int Buckets = 24;
        var weight = new double[Buckets];
        var sum = new double[Buckets, 3];
        int counted = 0, total = bgra.Length / 4;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            var c = Color.FromRgb(bgra[i + 2], bgra[i + 1], bgra[i]);
            var (hue, s, v) = Hsv(c);
            if (s < 0.25 || v < 0.15 || v > 0.98) continue;
            int b = (int)(hue / 360.0 * Buckets) % Buckets;
            double wgt = s * v; // vivid pixels count more
            weight[b] += wgt;
            sum[b, 0] += c.R * wgt; sum[b, 1] += c.G * wgt; sum[b, 2] += c.B * wgt;
            counted++;
        }
        if (total == 0 || counted < Math.Max(4, total / 50)) return null; // under 2 % colourful: no clear colour
        int best = Array.IndexOf(weight, weight.Max());
        double wb = weight[best];
        return Color.FromRgb((byte)Math.Round(sum[best, 0] / wb), (byte)Math.Round(sum[best, 1] / wb), (byte)Math.Round(sum[best, 2] / wb));
    }

    /// <summary>Target relative luminance: 4.5:1 against both white and black, and white text on it 4.5:1.</summary>
    public const double TargetLuminance = 0.178;

    /// <summary>
    /// Keeps the hue, makes sure it is colourful enough to be an accent, and sets its brightness so the accent
    /// (and accent text) has at least 4.5:1 contrast on both the light and the dark background, and white text
    /// on it has 4.5:1 too.
    /// </summary>
    public static Color Readable(Color c)
    {
        var (h, s, _) = Hsl(c);
        s = Math.Max(s, 0.5);
        double lo = 0, hi = 1;
        for (int i = 0; i < 30; i++)
        {
            double mid = (lo + hi) / 2;
            if (Palette.Luminance(FromHsl(h, s, mid)) < TargetLuminance) lo = mid; else hi = mid;
        }
        // Rounding to bytes can land just under; step up until both sides pass.
        var result = FromHsl(h, s, hi);
        for (double l = hi; l <= 1 && Palette.Contrast(result, Colors.Black) < 4.5; l += 0.002) result = FromHsl(h, s, l);
        return result;
    }

    public static double Saturation(Color c) => Hsv(c).S;

    private static (double H, double S, double V) Hsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        return (Hue(r, g, b, max, d), max == 0 ? 0 : d / max, max);
    }

    private static (double H, double S, double L) Hsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min, l = (max + min) / 2;
        double s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
        return (Hue(r, g, b, max, d), s, l);
    }

    private static double Hue(double r, double g, double b, double max, double d)
    {
        if (d == 0) return 0;
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60;
        return h < 0 ? h + 360 : h;
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromRgb(B(r + m), B(g + m), B(b + m));
    }
}
