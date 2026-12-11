using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using EasyFile.Core.IO;
using EasyApp.Theme;

namespace EasyFile.Services;

/// <summary>
/// Owns the palette. The common brushes come from EasyApp.Theme (shared with EasyStart); this
/// adds the file manager's extras. They go into FilesHost.Resources, which only the file
/// manager's windows use. Every XAML colour is a DynamicResource, so swapping brushes re-themes them.
/// </summary>
public static class ThemeService
{
    public static bool IsLight { get; private set; }
    public static Color Accent { get; private set; } = Palette.DefaultAccent;
    public static event Action? ThemeChanged;

    public static void Initialize()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Apply();
    }

    /// <summary>Hosted mode: stop listening and drop subscribers when the file manager closes.</summary>
    public static void Shutdown()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        ThemeChanged = null;
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
            Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    public static Color ParseColor(string? hex, Color fallback) => Palette.ParseColor(hex, fallback);

    public static void Apply()
    {
        var cfg = ConfigService.Current;
        // Inside EasyStart, follow its theme and accent; standalone, use our own config.
        var (theme, accent) = FilesHost.HostAppearance?.Invoke() ?? (cfg.Theme, cfg.Accent);
        bool light = theme == "light" || (theme == "auto" && Palette.SystemAppsUseLight());
        IsLight = light;
        Accent = Palette.ParseColor(accent, Palette.DefaultAccent);

        var r = FilesHost.Resources;
        Palette.Apply(r, light, Accent, translucentBackground: false);
        Set(r, "AccentSoftBrush", Color.FromArgb(0x30, Accent.R, Accent.G, Accent.B));
        Set(r, "OkBrush", light ? Color.FromRgb(0x1E, 0x8E, 0x3E) : Color.FromRgb(0x7C, 0xD6, 0x8A));
        Set(r, "WarnBrush", light ? Color.FromRgb(0xB2, 0x6A, 0x00) : Color.FromRgb(0xFF, 0xB7, 0x4D));
        Set(r, "DiffAddBrush", light ? Color.FromArgb(0x40, 0x2E, 0xA0, 0x43) : Color.FromArgb(0x38, 0x2E, 0xA0, 0x43));
        Set(r, "DiffDelBrush", light ? Color.FromArgb(0x40, 0xD7, 0x19, 0x21) : Color.FromArgb(0x40, 0xD7, 0x19, 0x21));
        Set(r, "DiffModBrush", light ? Color.FromArgb(0x40, 0xE0, 0xA0, 0x00) : Color.FromArgb(0x38, 0xE0, 0xA0, 0x00));

        foreach (FileCategory c in Enum.GetValues(typeof(FileCategory)))
            Set(r, "Cat" + c + "Brush", CategoryColor(c, light));

        if (Palette.HighContrast)
        {
            // Only the user's high contrast colours: icons and status text in window text / link colour.
            Color text = Palette.SystemColor(Palette.ColorWindowText), link = Palette.SystemColor(Palette.ColorHotLight);
            Set(r, "AccentSoftBrush", Colors.Transparent);
            Set(r, "OkBrush", text);
            Set(r, "WarnBrush", link);
            foreach (FileCategory c in Enum.GetValues(typeof(FileCategory)))
                Set(r, "Cat" + c + "Brush", text);
        }

        bool dense = cfg.Density == "dense";
        r["RowHeight"] = dense ? 22.0 : 30.0;
        r["RowPadding"] = dense ? new Thickness(6, 1, 6, 1) : new Thickness(8, 4, 8, 4);
        r["BodyFontSize"] = cfg.FontSize;
        r["SmallFontSize"] = Math.Max(9, cfg.FontSize - 1.5);

        if (!FilesHost.FollowsHostTheme) Motion.Update(cfg.ReduceMotion); // hosted: EasyStart sets it

        foreach (Window w in FilesHost.Windows) ApplyTitleBar(w);
        ThemeChanged?.Invoke();
    }

    public static Color CategoryColor(FileCategory c, bool light) => c switch
    {
        FileCategory.Folder => light ? Color.FromRgb(0xC9, 0x95, 0x00) : Color.FromRgb(0xF5, 0xC5, 0x18),
        FileCategory.Image => light ? Color.FromRgb(0x00, 0x8F, 0xBF) : Color.FromRgb(0x4F, 0xC3, 0xF7),
        FileCategory.Video => light ? Color.FromRgb(0x8E, 0x24, 0xAA) : Color.FromRgb(0xBA, 0x68, 0xC8),
        FileCategory.Audio => light ? Color.FromRgb(0x2E, 0x7D, 0x32) : Color.FromRgb(0x81, 0xC7, 0x84),
        FileCategory.Document => light ? Color.FromRgb(0x15, 0x65, 0xC0) : Color.FromRgb(0x64, 0xB5, 0xF6),
        FileCategory.Code => light ? Color.FromRgb(0xE6, 0x51, 0x00) : Color.FromRgb(0xFF, 0xB7, 0x4D),
        FileCategory.Archive => light ? Color.FromRgb(0x6D, 0x4C, 0x41) : Color.FromRgb(0xBC, 0xAA, 0xA4),
        FileCategory.Executable => Color.FromRgb(0xD7, 0x19, 0x21),
        FileCategory.Drive => light ? Colors.Black : Colors.White,
        _ => Color.FromRgb(0x8A, 0x8A, 0x8A),
    };

    private static void Set(ResourceDictionary r, string key, Color c) => Palette.SetBrush(r, key, c);

    public static Brush Brush(string key) => (FilesHost.Resources[key] as Brush) ?? Brushes.Gray;

    /// <summary>Makes the standard title bar black (or white) so windows match the theme.</summary>
    public static void ApplyTitleBar(Window w) => Palette.ApplyTitleBar(w, IsLight);
}
