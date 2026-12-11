using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace EasyApp.Theme;

/// <summary>
/// Follows Windows Settings > Accessibility > Text size by zooming each window's whole content
/// (text, icons and spacing together, so nothing clips or overlaps). Windows that open at their
/// designed size grow with it, but never past the work area of their monitor. Display scaling
/// (DPI) is handled by WPF itself: both apps are per-monitor DPI aware.
/// </summary>
public static class TextScale
{
    private const string Key = @"Software\Microsoft\Accessibility";
    private static bool _registered;

    /// <summary>Windows text size, 1.0 to 2.25.</summary>
    public static double Factor
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                if (k?.GetValue("TextScaleFactor") is int v) return Math.Clamp(v, 100, 225) / 100.0;
            }
            catch { }
            return 1.0;
        }
    }

    /// <summary>The window zooms itself (the Start menu); the class handler leaves it alone.</summary>
    public static readonly DependencyProperty SkipProperty =
        DependencyProperty.RegisterAttached("Skip", typeof(bool), typeof(TextScale), new PropertyMetadata(false));
    public static void SetSkip(Window w, bool v) => w.SetValue(SkipProperty, v);
    public static bool GetSkip(Window w) => (bool)w.GetValue(SkipProperty);

    /// <summary>The window's size was restored from a saved placement: zoom the content only, don't grow the window.</summary>
    public static readonly DependencyProperty KeepSizeProperty =
        DependencyProperty.RegisterAttached("KeepSize", typeof(bool), typeof(TextScale), new PropertyMetadata(false));
    public static void SetKeepSize(Window w, bool v) => w.SetValue(KeepSizeProperty, v);
    public static bool GetKeepSize(Window w) => (bool)w.GetValue(KeepSizeProperty);

    private static readonly DependencyProperty AppliedProperty =
        DependencyProperty.RegisterAttached("Applied", typeof(double), typeof(TextScale), new PropertyMetadata(1.0));

    /// <summary>Hooks every window, context menu and tooltip of the app. Safe to call more than once.</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Apply((Window)s)));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => Zoom((FrameworkElement)s)));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler((s, _) => Zoom((FrameworkElement)s)));
        // Windows sends a settings change when the text size slider is released.
        SystemEvents.UserPreferenceChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (Window w in Application.Current.Windows) if (w.IsLoaded) Apply(w);
        });
    }

    private static void Zoom(FrameworkElement e)
    {
        double f = Factor;
        e.LayoutTransform = f == 1 ? Transform.Identity : new ScaleTransform(f, f);
    }

    /// <summary>Zooms the window's content to the current text size (no-op when it already matches).</summary>
    public static void Apply(Window w) => Apply(w, Factor);

    /// <summary><see cref="Apply(Window)"/> with a given factor (tests).</summary>
    public static void Apply(Window w, double f)
    {
        if (GetSkip(w) || w.Content is not FrameworkElement content) return;
        double old = (double)w.GetValue(AppliedProperty);
        if (f == old) return;
        w.SetValue(AppliedProperty, f);
        content.LayoutTransform = f == 1 ? Transform.Identity : new ScaleTransform(f, f);

        if (GetKeepSize(w) || w.SizeToContent != SizeToContent.Manual || w.WindowState != WindowState.Normal) return;
        double k = f / old;
        if (w.MinWidth > 0) w.MinWidth *= k;
        if (w.MinHeight > 0) w.MinHeight *= k;
        var wa = Screens.WorkAreaDip(w);
        double ow = w.ActualWidth > 0 ? w.ActualWidth : w.Width, oh = w.ActualHeight > 0 ? w.ActualHeight : w.Height;
        if (double.IsNaN(ow) || double.IsNaN(oh)) return;
        double nw = Math.Min(ow * k, wa.Width), nh = Math.Min(oh * k, wa.Height);
        w.MinWidth = Math.Min(w.MinWidth, wa.Width);
        w.MinHeight = Math.Min(w.MinHeight, wa.Height);
        w.Width = nw;
        w.Height = nh;
        // Grow around the centre for centred windows, then keep the whole window on the monitor.
        if (w.WindowStartupLocation != WindowStartupLocation.Manual)
        {
            w.Left -= (nw - ow) / 2;
            w.Top -= (nh - oh) / 2;
        }
        w.Left = Math.Max(wa.Left, Math.Min(w.Left, wa.Right - nw));
        w.Top = Math.Max(wa.Top, Math.Min(w.Top, wa.Bottom - nh));
    }
}
