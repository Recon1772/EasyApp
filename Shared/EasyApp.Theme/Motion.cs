using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace EasyApp.Theme;

/// <summary>
/// Reduce motion: animations are skipped when Windows "Animation effects" is off or the app's own
/// "Reduce motion" setting is on. XAML can bind to it: {Binding Path=(theme:Motion.Reduced)}.
/// Files opened inside EasyStart shares this (one process), so it follows EasyStart's setting.
/// </summary>
public static class Motion
{
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(int action, int param, out int value, int winIni);

    private static bool _userReduce;

    /// <summary>Windows Settings > Accessibility > Visual effects > Animation effects.</summary>
    public static bool WindowsAnimations
    {
        get
        {
            try { return !SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out int on, 0) || on != 0; }
            catch { return true; }
        }
    }

    /// <summary>True when animations should be skipped.</summary>
    public static bool Reduced => _userReduce || !WindowsAnimations;

    /// <summary>WPF's change notification for bindings to static properties.</summary>
    public static event EventHandler<PropertyChangedEventArgs>? StaticPropertyChanged;

    /// <summary>Sets the app's own toggle and re-reads the Windows setting (call it after either changes).</summary>
    public static void Update(bool userReduce)
    {
        _userReduce = userReduce;
        StaticPropertyChanged?.Invoke(null, new PropertyChangedEventArgs(nameof(Reduced)));
    }
}
