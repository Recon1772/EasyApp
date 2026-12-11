using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace EasyApp.Theme;

/// <summary>
/// Process-wide UI defaults, set once at startup (before the first window): layout rounding and
/// high-quality image scaling on every window, so 1 px lines and icons stay sharp at 125–200 %.
/// </summary>
public static class UiDefaults
{
    private static bool _done;

    public static void Init()
    {
        if (_done) return;
        _done = true;
        // Window subclasses don't pick up implicit styles, so every window is set up as it loads (before its first frame).
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window w || !ReferenceEquals(e.OriginalSource, w)) return;
        // A local value is inherited by the whole tree: every element rounds to whole device pixels.
        if (w.ReadLocalValue(FrameworkElement.UseLayoutRoundingProperty) == DependencyProperty.UnsetValue) w.UseLayoutRounding = true;
        // Applies to the window's visual subtree: icons scaled to 125/150 % stay sharp instead of blurry.
        if (w.ReadLocalValue(RenderOptions.BitmapScalingModeProperty) == DependencyProperty.UnsetValue)
            RenderOptions.SetBitmapScalingMode(w, BitmapScalingMode.HighQuality);
    }
}

/// <summary>
/// Default tooltip for the shared button styles: the button's visible text (never an icon glyph).
/// A ToolTip set on the button itself wins. Bound to Content and ActualWidth (re-read after layout).
/// </summary>
public sealed class AutoToolTipConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = AccessibleName.Text(values.Length > 0 ? values[0] : null).Replace("_", "");
        return text.Length > 0 ? text : null;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
