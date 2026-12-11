using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace EasyApp.Theme;

/// <summary>
/// Remembers a window's monitor, position and size the Windows way (Get/SetWindowPlacement, in
/// physical pixels), so it comes back on the same monitor at the right size even when monitors
/// have different scaling. If that monitor is gone the window opens where it would by default.
/// Saved as "left,top,right,bottom,maximized".
/// </summary>
public static class Placement
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public int minX, minY, maxX, maxY;
        public Screens.RECT normal;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Screens.RECT r);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Restores the window when it is created and saves it when it closes.</summary>
    public static void Remember(Window w, Func<string?> load, Action<string> save)
    {
        w.SourceInitialized += (_, _) => Restore(w, load());
        w.Closing += (_, _) => { if (Capture(w) is { } s) save(s); };
    }

    /// <summary>The window's current placement, or null if it has no handle yet.</summary>
    public static string? Capture(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (hwnd == IntPtr.Zero || !GetWindowPlacement(hwnd, ref wp)) return null;
        var r = wp.normal;
        bool max = w.WindowState == WindowState.Maximized;
        return string.Join(",", r.Left, r.Top, r.Right, r.Bottom, max ? 1 : 0);
    }

    /// <summary>Parses a saved placement. False for empty, broken or zero-size values.</summary>
    public static bool TryParse(string? s, out Screens.RECT r, out bool maximized)
    {
        r = default; maximized = false;
        var p = (s ?? "").Split(',');
        if (p.Length != 5) return false;
        var n = new int[5];
        for (int i = 0; i < 5; i++)
            if (!int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return false;
        r = new Screens.RECT { Left = n[0], Top = n[1], Right = n[2], Bottom = n[3] };
        maximized = n[4] == 1;
        return r.Right - r.Left >= 100 && r.Bottom - r.Top >= 100;
    }

    /// <summary>
    /// Call from SourceInitialized (handle exists, window not shown yet). Returns false (and changes
    /// nothing) when there is no saved placement or its monitor is no longer connected.
    /// </summary>
    public static bool Restore(Window w, string? saved)
    {
        if (!TryParse(saved, out var r, out bool max) || !Screens.IsOnAnyMonitor(r)) return false;
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>(), showCmd = 0 /* SW_HIDE: WPF shows it */, normal = r };
        if (!SetWindowPlacement(hwnd, ref wp)) return false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        TextScale.SetKeepSize(w, true);
        // Keep WPF's own size in step with the restored one (in the DIPs of the monitor it is on now).
        if (GetWindowRect(hwnd, out var now))
        {
            double s = Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
            w.Width = (now.Right - now.Left) / s;
            w.Height = (now.Bottom - now.Top) / s;
        }
        if (max) w.WindowState = WindowState.Maximized;
        return true;
    }
}
