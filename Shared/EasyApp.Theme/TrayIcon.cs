using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace EasyApp.Theme;

/// <summary>
/// Notification-area icon with a themed WPF menu, for EasyStart and EasyFile.
/// Talks to Shell_NotifyIcon directly so the apps don't need to load WinForms at startup.
/// Left click runs <c>leftClick</c>, right click opens <c>menu</c>. The icon comes back by
/// itself when Explorer restarts.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP_TRAY = 0x8000 + 1;
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const int NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
    private const int NIIF_INFO = 0x1, NIIF_NOSOUND = 0x10, NIIF_RESPECT_QUIET_TIME = 0x80;

    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _window;
    private readonly IntPtr _icon;
    private readonly string _tooltip;
    private readonly Action _leftClick;
    private readonly ContextMenu _menu;
    private bool _disposed;

    /// <param name="iconUri">A pack URI to an .ico resource.</param>
    public TrayIcon(string tooltip, Uri iconUri, Action leftClick, ContextMenu menu)
    {
        _tooltip = tooltip;
        _leftClick = leftClick;
        _menu = menu;
        _icon = LoadSmallIcon(iconUri);
        // A hidden top-level window (not message-only: those don't get the TaskbarCreated broadcast).
        _window = new HwndSource(new HwndSourceParameters("EasyAppTrayIcon") { WindowStyle = 0, Width = 0, Height = 0 });
        _window.AddHook(WndProc);
        Add();
    }

    /// <summary>A plain menu item.</summary>
    public static MenuItem Item(string text, Action click, bool bold = false)
    {
        var item = new MenuItem { Header = Label(text, null, bold) };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A menu item with an accent check mark that flips on each click.</summary>
    public static MenuItem CheckItem(string text, Action<bool> changed)
    {
        var check = new TextBlock { Text = "", FontSize = 12, Width = 22, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
        check.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        check.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var item = new MenuItem { Header = Label(text, check, false), IsCheckable = true };
        item.Checked += (_, _) => check.Opacity = 1;
        item.Unchecked += (_, _) => check.Opacity = 0;
        item.Click += (_, _) => changed(item.IsChecked);
        return item;
    }

    private static object Label(string text, TextBlock? check, bool bold)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        // Every row keeps the check column so the labels line up.
        panel.Children.Add(check ?? new TextBlock { Width = 22 });
        panel.Children.Add(new TextBlock { Text = text, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private void Add()
    {
        var data = Data();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = WM_APP_TRAY;
        data.hIcon = _icon;
        data.szTip = _tooltip;
        Shell_NotifyIcon(NIM_ADD, ref data);
    }

    /// <summary>A quiet notification from the icon: no sound, and Windows holds it back during Do not disturb.</summary>
    public void ShowBalloon(string title, string text)
    {
        if (_disposed) return;
        var data = Data();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_INFO | NIIF_NOSOUND | NIIF_RESPECT_QUIET_TIME;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        szTip = "", szInfo = "", szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_TRAY)
        {
            int mouse = (int)lParam & 0xFFFF;
            if (mouse == WM_LBUTTONUP) _leftClick();
            else if (mouse == WM_RBUTTONUP) ShowMenu();
            handled = true;
        }
        else if (msg == TaskbarCreated && !_disposed)
        {
            Add(); // Explorer restarted and forgot every tray icon.
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        _menu.IsOpen = true;
        // The menu must own the foreground, or a click elsewhere wouldn't close it.
        if (PresentationSource.FromVisual(_menu) is HwndSource popup) SetForegroundWindow(popup.Handle);
    }

    /// <summary>Picks the .ico image closest to (but not below) the small-icon size.</summary>
    private static IntPtr LoadSmallIcon(Uri uri)
    {
        try
        {
            var res = Application.GetResourceStream(uri);
            if (res != null)
            {
                byte[] ico;
                using (var ms = new MemoryStream()) { res.Stream.CopyTo(ms); res.Stream.Dispose(); ico = ms.ToArray(); }
                int want = GetSystemMetrics(49 /* SM_CXSMICON */);
                int count = BitConverter.ToUInt16(ico, 4), best = -1, bestSize = 0;
                for (int i = 0; i < count; i++)
                {
                    int e = 6 + 16 * i, size = ico[e] == 0 ? 256 : ico[e];
                    bool better = best < 0 || (size >= want ? bestSize < want || size < bestSize : size > bestSize);
                    if (better) { best = e; bestSize = size; }
                }
                if (best >= 0)
                {
                    int length = BitConverter.ToInt32(ico, best + 8), offset = BitConverter.ToInt32(ico, best + 12);
                    var image = new byte[length];
                    Array.Copy(ico, offset, image, 0, length);
                    var h = CreateIconFromResourceEx(image, length, true, 0x00030000, want, want, 0);
                    if (h != IntPtr.Zero) return h;
                }
            }
        }
        catch { }
        return LoadIcon(IntPtr.Zero, (IntPtr)32512 /* IDI_APPLICATION */);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _menu.IsOpen = false;
        var data = Data();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _window.Dispose();
        DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconFromResourceEx(byte[] bits, int size, bool icon, int version, int cx, int cy, int flags);
    [DllImport("user32.dll")] private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
