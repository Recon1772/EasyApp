using System.Runtime.InteropServices;
using EasyFile.Services;

namespace EasyFile.Interop;

/// <summary>
/// Asks the shell to post a message when drives, media or network drives come and go. Mapped network drives
/// (net use, Map network drive) and their disconnects send no WM_DEVICECHANGE, so this catches what that misses.
/// </summary>
internal static class DriveNotifications
{
    private const int SHCNE_MEDIAINSERTED = 0x20, SHCNE_MEDIAREMOVED = 0x40, SHCNE_DRIVEREMOVED = 0x80, SHCNE_DRIVEADD = 0x100,
        SHCNE_NETSHARE = 0x200, SHCNE_NETUNSHARE = 0x400, SHCNE_SERVERDISCONNECT = 0x4000, SHCNE_DRIVEADDGUI = 0x10000;
    private const int SHCNRF_InterruptLevel = 0x1, SHCNRF_ShellLevel = 0x2;

    /// <summary>Returns the registration id (0 if Windows refused; the 8-second drive timer still covers that).</summary>
    public static uint Register(IntPtr hwnd, int message)
    {
        var entry = new SHChangeNotifyEntry { pidl = IntPtr.Zero, fRecursive = true }; // the desktop: every drive
        uint id = SHChangeNotifyRegister(hwnd, SHCNRF_InterruptLevel | SHCNRF_ShellLevel,
            SHCNE_MEDIAINSERTED | SHCNE_MEDIAREMOVED | SHCNE_DRIVEREMOVED | SHCNE_DRIVEADD | SHCNE_DRIVEADDGUI
            | SHCNE_NETSHARE | SHCNE_NETUNSHARE | SHCNE_SERVERDISCONNECT,
            message, 1, new[] { entry });
        if (id == 0) Log.Warn("Drive change notifications are not available; drives update every few seconds instead.");
        return id;
    }

    public static void Unregister(uint id)
    {
        if (id != 0 && !SHChangeNotifyDeregister(id)) Log.Info("Drive change notifications were already gone.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHChangeNotifyEntry
    {
        public IntPtr pidl;
        [MarshalAs(UnmanagedType.Bool)] public bool fRecursive;
    }

    [DllImport("shell32.dll")]
    private static extern uint SHChangeNotifyRegister(IntPtr hwnd, int fSources, int fEvents, int wMsg, int cEntries, [In] SHChangeNotifyEntry[] entries);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotifyDeregister(uint id);
}
