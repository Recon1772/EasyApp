using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace EasyApp.Theme;

/// <summary>Monitor work areas, for keeping windows on a screen that exists.</summary>
public static class Screens
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);

    private const uint DefaultToNull = 0, DefaultToNearest = 2;

    /// <summary>Work area (no taskbar) of the monitor a window is on, in that window's DIPs. Primary work area if unknown.</summary>
    public static Rect WorkAreaDip(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, DefaultToNearest), ref mi))
            {
                var dpi = VisualTreeHelper.GetDpi(w);
                var r = mi.rcWork;
                return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY,
                                (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
            }
        }
        return SystemParameters.WorkArea;
    }

    /// <summary>True if any monitor overlaps the rectangle (physical pixels).</summary>
    public static bool IsOnAnyMonitor(RECT r) => MonitorFromRect(ref r, DefaultToNull) != IntPtr.Zero;
}
