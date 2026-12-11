using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using EasyFile.Core.IO;
using EasyFile.Interop;
using EasyFile.Views;

namespace EasyFile.Services;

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

    public static IntPtr Hwnd(Window? w) => w == null ? IntPtr.Zero : new WindowInteropHelper(w).Handle;

    /// <summary>
    /// The only path by which EasyFile starts a program or script, and only after the user
    /// has seen the full path and said yes. Returns "edit" when they chose to open it as text.
    /// </summary>
    public static string? ConfirmRun(Window? owner, string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool script = ext is ".bat" or ".cmd" or ".ps1" or ".psm1" or ".vbs" or ".js" or ".py" or ".pyw" or ".reg" or ".sh" or ".wsf" or ".hta" or ".inf";
        bool elevatable = ext is ".exe" or ".bat" or ".cmd" or ".msi" or ".ps1";
        var buttons = new List<string> { "Run" };
        if (elevatable) buttons.Add("Run as administrator");
        if (script) buttons.Add("Open in editor");
        buttons.Add("Cancel");
        string what = ext == ".lnk" ? "This shortcut may start a program." : ext == ".reg" ? "This file changes the Windows registry when run." : "This file runs code on your PC.";
        int i = Dialogs.Choose(owner, "RUN THIS?", what + " Only continue if you trust where it came from.", buttons.ToArray(), detail: path);
        if (i < 0 || buttons[i] == "Cancel") return null;
        if (buttons[i] == "Open in editor") return "edit";
        try
        {
            bool admin = buttons[i] == "Run as administrator";
            ProcessStartInfo psi;
            if (ext is ".ps1")
                psi = new ProcessStartInfo(ExeFor("powershell")) { ArgumentList = { "-NoExit", "-File", path } };
            else
                psi = new ProcessStartInfo(path);
            psi.UseShellExecute = true;
            psi.WorkingDirectory = Path.GetDirectoryName(path) ?? "";
            if (admin) psi.Verb = "runas";
            Process.Start(psi);
            Log.Info($"Started {path}{(admin ? " (elevated)" : "")}");
            return "run";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; } // UAC cancelled
        catch (Exception ex)
        {
            Dialogs.Info(owner, "COULD NOT RUN", Core.ErrorText.Friendly(ex, path), path, error: true);
            return null;
        }
    }

    /// <summary>Opens a non-executable file with its associated app.</summary>
    public static void OpenDefault(Window? owner, string path)
    {
        if (FileTypes.IsExecutableOrScript(path)) { ConfirmRun(owner, path); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" }); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155) { OpenWith(owner, path); } // no association
        catch (Exception ex) { Dialogs.Info(owner, "COULD NOT OPEN", Core.ErrorText.Friendly(ex, path), path, error: true); }
    }

    public static void OpenWith(Window? owner, string path)
    {
        var info = new NativeMethods.OPENASINFO { pcszFile = path, oaifInFlags = NativeMethods.OAIF_ALLOW_REGISTRATION | NativeMethods.OAIF_EXEC };
        NativeMethods.SHOpenWithDialog(Hwnd(owner), ref info);
    }

    public static void ShowProperties(Window? owner, string path) =>
        NativeMethods.SHObjectProperties(Hwnd(owner), NativeMethods.SHOP_FILEPATH, path, null);

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            EasyApp.Theme.ExplorerTakeover.AllowNextWindow(); // asked for File Explorer: don't bring it back here
            Process.Start(new ProcessStartInfo(Explorer) { ArgumentList = { "/select," + path }, UseShellExecute = false });
        }
        catch (Exception ex) { Log.Error("Explorer launch failed", ex); }
    }

    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public static void OpenExplorer(string? folder = null)
    {
        try { Process.Start(new ProcessStartInfo(Explorer) { ArgumentList = { folder ?? "" }, UseShellExecute = false }); }
        catch (Exception ex) { Log.Error("Explorer launch failed", ex); }
    }

    public static void OpenTerminal(string folder, bool admin = false)
    {
        try
        {
            string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
            ProcessStartInfo psi = File.Exists(wt)
                ? new ProcessStartInfo(wt) { ArgumentList = { "-d", folder } }
                : new ProcessStartInfo(ShellExe()) { WorkingDirectory = folder };
            psi.UseShellExecute = true;
            if (admin) psi.Verb = "runas";
            Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
        catch (Exception ex) { Log.Error("Terminal launch failed", ex); }
    }

    public static string ShellExe() => ExeFor(ConfigService.Current.TerminalShell);

    /// <summary>
    /// A shell's full path. Never a bare name: Windows would look in the app's folder (and for ShellExecute, the
    /// working folder, which is the browsed one) before System32.
    /// </summary>
    public static string ExeFor(string shell) => shell switch
    {
        "cmd" => SystemExe("cmd.exe"),
        "pwsh" => FindOnPath("pwsh.exe") ?? SystemExe(@"WindowsPowerShell\v1.0\powershell.exe"),
        "wsl" => SystemExe("wsl.exe"),
        _ => SystemExe(@"WindowsPowerShell\v1.0\powershell.exe"),
    };

    public static string SystemExe(string name) => Path.Combine(Environment.SystemDirectory, name);

    /// <summary>The exe in a PATH folder, skipping relative entries (they would mean the current folder), or null.</summary>
    public static string? FindOnPath(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string d = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
                if (!Path.IsPathFullyQualified(d)) continue;
                string p = Path.Combine(d, exe);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { } // a malformed PATH entry
        }
        return null;
    }

    /// <summary>Shells installed on this PC, as (config value, label). Windows PowerShell and cmd are always there.</summary>
    public static List<(string Value, string Text)> AvailableShells()
    {
        var list = new List<(string, string)> { ("powershell", "Windows PowerShell") };
        if (FindOnPath("pwsh.exe") != null) list.Add(("pwsh", "PowerShell 7"));
        list.Add(("cmd", "Command Prompt"));
        if (WslInstalled()) list.Add(("wsl", "WSL"));
        return list;
    }

    /// <summary>True when WSL has at least one Linux distribution (wsl.exe alone can be a stub).</summary>
    public static bool WslInstalled()
    {
        try
        {
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"))) return false;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            return key?.GetSubKeyNames().Length > 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Arguments for cmd.exe to make a symbolic link (mklink only exists inside cmd). /d: no AutoRun commands from the
    /// user's registry, which would run as administrator too. /e:on /v:off: the user's cmd defaults don't count, and ! in a
    /// name stays as it is. cmd still expands %name%, so callers must refuse paths with a % sign.
    /// </summary>
    internal static string MklinkArgs(string link, string target, bool isDirectory) =>
        $"/d /e:on /v:off /c mklink {(isDirectory ? "/D " : "")}\"{link}\" \"{target}\"";

    /// <summary>Runs a program elevated (UAC prompt), each argument quoted as needed. Returns the exit code, or null if cancelled.</summary>
    public static int? RunElevated(string exe, string[] args) => RunElevated(new ProcessStartInfo(exe, args));

    /// <summary>The same with a ready-made command line.</summary>
    public static int? RunElevated(string exe, string args) => RunElevated(new ProcessStartInfo(exe, args));

    private static int? RunElevated(ProcessStartInfo psi)
    {
        try
        {
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            using var p = Process.Start(psi);
            if (p == null) return -1;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; }
    }
}

/// <summary>Copy/cut/paste of files in the same clipboard format Explorer uses.</summary>
public static class FileClipboard
{
    private const string DropEffect = "Preferred DropEffect";

    public static void Set(IReadOnlyList<string> paths, bool cut)
    {
        var data = new DataObject();
        var col = new StringCollection();
        col.AddRange(paths.ToArray());
        data.SetFileDropList(col);
        data.SetData(DropEffect, new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        Retry(() => Clipboard.SetDataObject(data, true));
    }

    public static (List<string> Paths, bool Cut) Get()
    {
        var result = (new List<string>(), false);
        Retry(() =>
        {
            if (!Clipboard.ContainsFileDropList()) return;
            var list = Clipboard.GetFileDropList().Cast<string>().ToList();
            bool cut = false;
            if (Clipboard.GetData(DropEffect) is MemoryStream ms && ms.Length >= 4)
            {
                var b = new byte[4];
                ms.Read(b, 0, 4);
                cut = (BitConverter.ToInt32(b, 0) & 2) != 0;
            }
            result = (list, cut);
        });
        return result;
    }

    public static void SetText(string text) => Retry(() => Clipboard.SetText(text));

    private static void Retry(Action a)
    {
        for (int i = 0; i < 5; i++)
        {
            try { a(); return; }
            catch (COMException) { Thread.Sleep(60); }
            catch (ExternalException) { Thread.Sleep(60); }
        }
        Log.Warn("Clipboard is busy");
    }
}
