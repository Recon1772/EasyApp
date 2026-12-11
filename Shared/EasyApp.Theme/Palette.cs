using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace EasyApp.Theme;

/// <summary>
/// The shared Nothing palette. Each app decides where the brushes go (EasyStart: the
/// application resources; EasyFile: its own windows only) and whether the background is
/// slightly see-through (EasyStart's menu) or solid.
/// </summary>
public static class Palette
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static readonly Color DefaultAccent = Color.FromRgb(0xD7, 0x19, 0x21);

    /// <summary>Accent presets offered by both apps. Nothing red first: it is the default.</summary>
    public static readonly (string Name, string Hex)[] AccentPresets =
    {
        ("Nothing red", "#D71921"), ("White", "#FFFFFF"), ("Orange", "#FF6A00"), ("Yellow", "#FFC800"),
        ("Green", "#2BD96B"), ("Blue", "#3D7BFF"), ("Purple", "#B05CFF"),
    };

    /// <summary>"#RRGGBB".</summary>
    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Text/tick colour that stays readable on the accent: black on light accents, white on dark ones.</summary>
    public static Color OnAccent(Color accent)
    {
        // WCAG relative luminance; 0.4 keeps white text on Nothing red and on the blue/purple presets.
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        double l = 0.2126 * Lin(accent.R) + 0.7152 * Lin(accent.G) + 0.0722 * Lin(accent.B);
        return l > 0.4 ? Colors.Black : Colors.White;
    }

    /// <summary>WCAG relative luminance (0..1).</summary>
    public static double Luminance(Color c)
    {
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>WCAG contrast ratio (1..21).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// The accent for text: unchanged if it has at least 3:1 contrast on the background,
    /// otherwise mixed towards black (light theme) or white (dark theme) until it does.
    /// </summary>
    public static Color AccentText(Color accent, bool light)
    {
        Color bg = light ? Colors.White : Colors.Black, target = light ? Colors.Black : Colors.White;
        for (int i = 0; i <= 20; i++)
        {
            double t = i / 20.0;
            var c = Color.FromRgb((byte)Math.Round(accent.R + (target.R - accent.R) * t),
                                  (byte)Math.Round(accent.G + (target.G - accent.G) * t),
                                  (byte)Math.Round(accent.B + (target.B - accent.B) * t));
            if (Contrast(c, bg) >= 3.0) return c;
        }
        return target;
    }

    public static bool SystemAppsUseLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return k?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public static Color ParseColor(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && ColorConverter.ConvertFromString(hex.Trim()) is Color c)
                return Color.FromRgb(c.R, c.G, c.B);
        }
        catch { }
        return fallback;
    }

    // ---- high contrast ------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    private struct HIGHCONTRAST { public int cbSize; public int dwFlags; public IntPtr lpszDefaultScheme; }
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(int action, int param, ref HIGHCONTRAST v, int winIni);
    [DllImport("user32.dll")] private static extern int GetSysColor(int index);

    /// <summary>
    /// True while a Windows high contrast theme is on. Read straight from Windows (not the cached
    /// SystemParameters) so it is already right when the settings-change event arrives.
    /// </summary>
    public static bool HighContrast
    {
        get
        {
            try
            {
                var hc = new HIGHCONTRAST { cbSize = Marshal.SizeOf<HIGHCONTRAST>() };
                return SystemParametersInfo(0x0042 /* SPI_GETHIGHCONTRAST */, hc.cbSize, ref hc, 0) && (hc.dwFlags & 1 /* HCF_HIGHCONTRASTON */) != 0;
            }
            catch { return false; }
        }
    }

    /// <summary>A Windows system colour (COLOR_* index), e.g. 5 = window, 8 = window text, 13 = highlight.</summary>
    public static Color SystemColor(int index)
    {
        int c = GetSysColor(index); // COLORREF 0x00BBGGRR
        return Color.FromRgb((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
    }

    public const int ColorWindow = 5, ColorWindowText = 8, ColorHighlight = 13, ColorHighlightText = 14,
                     ColorGrayText = 17, ColorHotLight = 26;

    /// <summary>
    /// Replaces the Nothing colours with the user's high contrast colours: window background and
    /// text, highlight for the accent and selection (with highlight text on it), grey text for
    /// secondary text, hyperlink colour for accent text. Hover fills and the dot grid go away.
    /// </summary>
    public static void ApplyHighContrast(ResourceDictionary r)
    {
        Color window = SystemColor(ColorWindow), text = SystemColor(ColorWindowText),
              hi = SystemColor(ColorHighlight), hiText = SystemColor(ColorHighlightText);
        foreach (var key in new[] { "BgBrush", "SolidBgBrush", "CardBrush", "MenuBrush" }) SetBrush(r, key, window);
        SetBrush(r, "FgBrush", text);
        SetBrush(r, "SubBrush", SystemColor(ColorGrayText));
        SetBrush(r, "LineBrush", text);
        SetBrush(r, "HoverBrush", Colors.Transparent);
        SetBrush(r, "SelectBrush", hi);
        SetBrush(r, "SelectFgBrush", hiText);
        SetBrush(r, "TrackBrush", SystemColor(ColorGrayText));
        SetBrush(r, "AccentBrush", hi);
        SetBrush(r, "OnAccentBrush", hiText);
        SetBrush(r, "AccentTextBrush", SystemColor(ColorHotLight));
        r["DotGridBrush"] = Brushes.Transparent;
    }

    /// <summary>Writes the common brushes into <paramref name="r"/> (high contrast colours when that is on).</summary>
    public static void Apply(ResourceDictionary r, bool light, Color accent, bool translucentBackground)
    {
        if (HighContrast) { ApplyHighContrast(r); return; }
        // 0xF5 = 96 % opacity.
        SetBrush(r, "BgBrush", translucentBackground
            ? (light ? Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF5, 0x00, 0x00, 0x00))
            : (light ? Colors.White : Colors.Black));
        SetBrush(r, "SolidBgBrush", light ? Colors.White : Colors.Black);
        SetBrush(r, "FgBrush", light ? Colors.Black : Colors.White);
        SetBrush(r, "SubBrush", light ? Color.FromRgb(0x6E, 0x6E, 0x6E) : Color.FromRgb(0x8A, 0x8A, 0x8A));
        SetBrush(r, "LineBrush", light ? Color.FromRgb(0xE3, 0xE3, 0xE3) : Color.FromRgb(0x1F, 0x1F, 0x1F));
        SetBrush(r, "CardBrush", light ? Color.FromRgb(0xF6, 0xF6, 0xF6) : Color.FromRgb(0x0B, 0x0B, 0x0B));
        SetBrush(r, "MenuBrush", light ? Colors.White : Color.FromRgb(0x0E, 0x0E, 0x0E));
        SetBrush(r, "HoverBrush", light ? Color.FromArgb(0x12, 0, 0, 0) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        SetBrush(r, "SelectBrush", light ? Color.FromArgb(0x1E, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        SetBrush(r, "SelectFgBrush", light ? Colors.Black : Colors.White);
        SetBrush(r, "TrackBrush", light ? Color.FromRgb(0xD6, 0xD6, 0xD6) : Color.FromRgb(0x2A, 0x2A, 0x2A));
        SetBrush(r, "AccentBrush", accent);
        SetBrush(r, "OnAccentBrush", OnAccent(accent));
        SetBrush(r, "AccentTextBrush", AccentText(accent, light));
        r["DotGridBrush"] = MakeDotGrid(light ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    }

    public static void SetBrush(ResourceDictionary r, string key, Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        r[key] = b;
    }

    /// <summary>The subtle Nothing-style dot grid.</summary>
    private static Brush MakeDotGrid(Color dot)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 14, 14))));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(dot), null, new EllipseGeometry(new Point(7, 7), 0.85, 0.85)));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 14, 14),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 14, 14),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        brush.Freeze();
        return brush;
    }

    // ---- native title bar (Windows 11) --------------------------------------------------------
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>
    /// Dark/light title bar for a standard window. With <paramref name="captionColours"/> the caption,
    /// text and border are also painted pure black/white. Call it again after a theme change.
    /// </summary>
    public static void ApplyTitleBar(Window w, bool light, bool captionColours = true)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero)
            {
                w.SourceInitialized += (_, _) => ApplyTitleBar(w, light, captionColours);
                return;
            }
            if (HighContrast) captionColours = false; // Windows draws the high contrast title bar itself
            int dark = light ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, 4);
            if (!captionColours) return;
            int caption = light ? 0x00FFFFFF : 0x00000000;         // COLORREF 0x00BBGGRR
            DwmSetWindowAttribute(hwnd, 35 /* DWMWA_CAPTION_COLOR */, ref caption, 4);
            int text = light ? 0x00000000 : 0x00FFFFFF;
            DwmSetWindowAttribute(hwnd, 36 /* DWMWA_TEXT_COLOR */, ref text, 4);
            int border = light ? 0x00E3E3E3 : 0x001F1F1F;
            DwmSetWindowAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, ref border, 4);
        }
        catch { }
    }
}
