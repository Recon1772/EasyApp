using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using EasyStart.Interop;

namespace EasyStart.Services;

/// <summary>Small wrappers around ShellExecute and a few shell tricks.</summary>
public static class ShellService
{
    public static bool IsElevated
    {
        get
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }
    }

    /// <summary>Opens a file, folder, URI (ms-settings:...) or .msc through the shell.</summary>
    public static bool Open(string target, string? args = null, bool admin = false)
    {
        try
        {
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
            if (admin) psi.Verb = "runas";
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // user cancelled UAC
        }
        catch (Exception ex)
        {
            Log.Error($"Open '{target}' failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Windows' own "Open with" dialog for a file (SHOpenWithDialog), on its own STA thread so the menu's
    /// UI thread never waits for it.
    /// </summary>
    public static void OpenWith(string path)
    {
        var t = new Thread(() =>
        {
            try
            {
                var info = new OpenAsInfo { File = path, Flags = OAIF_ALLOW_REGISTRATION | OAIF_EXEC };
                int hr = SHOpenWithDialog(IntPtr.Zero, ref info);
                if (hr < 0 && hr != unchecked((int)0x800704C7)) Log.Warn($"Open with failed (0x{hr:X8}) for {path}"); // 0x800704C7: cancelled
            }
            catch (Exception ex) { Log.Error("Open with failed", ex); }
        }) { IsBackground = true, Name = "Open with" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private const int OAIF_ALLOW_REGISTRATION = 0x1, OAIF_EXEC = 0x4;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct OpenAsInfo
    {
        public string File;
        public string? Class;
        public int Flags;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr hwnd, ref OpenAsInfo info);

    public static void SelectInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open file location failed", ex); }
    }

    public static void OpenTerminal(bool admin)
    {
        // wt.exe is an app execution alias; fall back to PowerShell where Terminal is absent.
        if (Open("wt.exe", null, admin)) return;
        Open(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), null, admin);
    }

    public static void OpenSnippingTool()
    {
        if (Open("snippingtool.exe")) return;
        Open("ms-screenclip:");
    }

    /// <summary>The real Run dialog, via the Shell.Application automation object (UI/STA thread).</summary>
    public static void OpenRunDialog()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return;
            dynamic? shell = Activator.CreateInstance(type);
            shell?.FileRun();
        }
        catch (Exception ex)
        {
            Log.Error("Run dialog failed", ex);
        }
    }

    /// <summary>
    /// Sends Win+&lt;key&gt; (e.g. Win+V for clipboard history). These keys are injected, so our
    /// own keyboard hook ignores them.
    /// </summary>
    public static void SendWinCombo(int vk)
    {
        NativeMethods.Send(
            NativeMethods.Key(NativeMethods.VK_LWIN, false),
            NativeMethods.Key(vk, false),
            NativeMethods.Key(vk, true),
            NativeMethods.Key(NativeMethods.VK_LWIN, true));
    }

    /// <summary>
    /// Same as right-click desktop > View > Show desktop icons: send the shell view the
    /// toggle command (0x7402). No registry editing, and Explorer keeps its own state.
    /// </summary>
    public static void ToggleDesktopIcons()
    {
        try
        {
            IntPtr defView = NativeMethods.FindWindowEx(NativeMethods.FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero)
            {
                // With a wallpaper slideshow the view lives under a WorkerW window instead.
                NativeMethods.EnumWindows((h, _) =>
                {
                    var dv = NativeMethods.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (dv != IntPtr.Zero) { defView = dv; return false; }
                    return true;
                }, IntPtr.Zero);
            }
            if (defView != IntPtr.Zero)
                NativeMethods.SendMessage(defView, NativeMethods.WM_COMMAND, new IntPtr(0x7402), IntPtr.Zero);
            else
                Log.Warn("Desktop view window not found; cannot toggle icons");
        }
        catch (Exception ex)
        {
            Log.Error("Toggle desktop icons failed", ex);
        }
    }
}
