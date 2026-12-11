using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EasyStart.Interop;

namespace EasyStart.Services;

/// <summary>
/// Lock / sleep / sign out / restart / shut down. Confirmation dialogs are shown by the
/// caller (MainWindow) before any of the destructive ones run.
/// </summary>
public static class PowerService
{
    public static void Lock()
    {
        if (!NativeMethods.LockWorkStation()) Log.Error($"LockWorkStation failed ({Marshal.GetLastWin32Error()})");
    }

    public static void Sleep()
    {
        // hibernate=false -> sleep. On Modern Standby devices Windows may treat this as "screen off".
        if (!NativeMethods.SetSuspendState(false, false, false)) Log.Error($"SetSuspendState failed ({Marshal.GetLastWin32Error()})");
    }

    public static void SignOut()
    {
        const uint EWX_LOGOFF = 0;
        if (!NativeMethods.ExitWindowsEx(EWX_LOGOFF, 0)) Log.Error($"ExitWindowsEx failed ({Marshal.GetLastWin32Error()})");
    }

    public static void Restart() => RunShutdown("/r /t 0", elevate: false);

    public static void ShutDown() => RunShutdown("/s /t 0", elevate: false);

    /// <summary>
    /// "shutdown /r /fw" reboots straight into the UEFI firmware setup. It needs an
    /// administrator token, so when we are not elevated we launch shutdown.exe with the
    /// "runas" verb, which shows the normal UAC prompt for just that one command.
    /// </summary>
    public static void RestartToFirmware() => RunShutdown("/r /fw /t 0", elevate: !ShellService.IsElevated);

    private static void RunShutdown(string args, bool elevate)
    {
        try
        {
            string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            var psi = elevate
                ? new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }
                : new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true };
            Process.Start(psi);
            Log.Info($"shutdown.exe {args}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("Elevation for shutdown cancelled by user");
        }
        catch (Exception ex)
        {
            Log.Error($"shutdown {args} failed", ex);
        }
    }
}
