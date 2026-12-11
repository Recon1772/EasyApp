using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using EasyStart.Interop;
using EasyApp.Theme;

namespace EasyStart.Services;

/// <summary>
/// Owns the colour palette. All XAML uses DynamicResource brushes, so swapping the brushes in
/// Application.Resources re-themes every window instantly. The colours come from EasyApp.Theme.
/// </summary>
public static class ThemeService
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsLight { get; private set; }
    public static Color Accent { get; private set; } = Palette.DefaultAccent;
    public static event Action? ThemeChanged;

    public static void Initialize()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
                Application.Current?.Dispatcher.BeginInvoke(Apply);
            if (e.Category == UserPreferenceCategory.Desktop) // a new wallpaper
                Application.Current?.Dispatcher.BeginInvoke(RefreshWallpaperAccent);
        };
        Apply();
    }

    public static void Apply()
    {
        var cfg = ConfigService.Current;
        bool light = cfg.Theme == "light" || (cfg.Theme == "auto" && Palette.SystemAppsUseLight());
        IsLight = light;
        // Accent from wallpaper: the picked colour once it has been read (off the UI thread), else the chosen accent.
        if (cfg.AccentFromWallpaper && WallpaperAccent.Current == null) RefreshWallpaperAccent();
        Accent = cfg.AccentFromWallpaper && WallpaperAccent.Current is { } w ? w : Palette.ParseColor(cfg.Accent, Palette.DefaultAccent);
        Palette.Apply(Application.Current.Resources, light, Accent, translucentBackground: true);
        Motion.Update(cfg.ReduceMotion);
        ThemeChanged?.Invoke();
    }

    /// <summary>Re-reads the wallpaper colour if it changed (only while "Accent from wallpaper" is on).</summary>
    public static void RefreshWallpaperAccent()
    {
        if (ConfigService.Current.AccentFromWallpaper) WallpaperAccent.Refresh(Apply);
    }

    /// <summary>
    /// Flips Windows between light and dark mode (apps + system), then broadcasts the same
    /// "ImmersiveColorSet" notification the Settings app sends so everything repaints.
    /// </summary>
    public static void ToggleWindowsMode()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(PersonalizeKey, writable: true);
            bool nowLight = k.GetValue("AppsUseLightTheme") is int v && v == 1;
            int target = nowLight ? 0 : 1;
            k.SetValue("AppsUseLightTheme", target, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", target, RegistryValueKind.DWord);
            NativeMethods.SendMessageTimeout(new IntPtr(0xFFFF), NativeMethods.WM_SETTINGCHANGE, IntPtr.Zero,
                "ImmersiveColorSet", 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out _);
            Log.Info($"Windows colour mode switched to {(target == 1 ? "light" : "dark")}");
        }
        catch (Exception ex)
        {
            Log.Error("Toggling Windows dark/light mode failed", ex);
        }
    }
}
