using System.Diagnostics;
using EasyFile.Core.IO;
using EasyFile.Core.Undo;
using EasyFile.Services;

namespace EasyFile.ViewModels;

/// <summary>Paste shortcut, the Windows Share sheet and Ctrl+N (new window).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The "name - Shortcut.lnk" Explorer would make for <paramref name="target"/> in <paramref name="dir"/>, never an existing name.</summary>
    internal static string ShortcutPathFor(string dir, string target)
    {
        string name = Path.GetFileName(target.TrimEnd('\\'));
        if (name.Length == 0) name = target.TrimEnd('\\', ':'); // a drive root
        string path = Path.Combine(dir, name + " - Shortcut.lnk");
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++) path = Path.Combine(dir, $"{name} - Shortcut ({n}).lnk");
        return path;
    }

    internal static void WriteShortcut(string lnk, string target)
    {
        var shell = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows could not create shortcuts (WScript.Shell is missing).");
        dynamic wsh = Activator.CreateInstance(shell)!;
        dynamic link = wsh.CreateShortcut(lnk);
        link.TargetPath = target;
        link.WorkingDirectory = Directory.Exists(target) ? target : Path.GetDirectoryName(target) ?? "";
        link.Save();
    }

    /// <summary>Paste shortcut: a .lnk to each file or folder on the clipboard (copied or cut), made in this folder. Nothing is moved.</summary>
    public void PasteShortcut()
    {
        var (paths, _) = FileClipboard.Get();
        paths = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (paths.Count == 0) { Toast("Copy a file or folder first, then paste its shortcut."); return; }
        if (!RequireFolder(out var dir)) return;
        if (!Tab.IsFileSystem) { Toast("Shortcuts can only be made in a folder on disk.", error: true); return; }
        var made = new List<string>();
        try
        {
            foreach (var target in paths)
            {
                string lnk = ShortcutPathFor(dir, target);
                WriteShortcut(lnk, target);
                made.Add(lnk);
                Undo.Push(new CreateUndo(lnk, false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Warn($"Paste shortcut into {dir} failed: {ex.Message}");
            Toast("Could not make the shortcut: " + Core.ErrorText.Friendly(ex, dir), error: true);
        }
        if (made.Count == 0) return;
        RefreshFolders(new[] { dir }, made.Select(Path.GetFileName).ToList()!);
        Toast(made.Count == 1 ? $"Made {Path.GetFileName(made[0])}" : $"Made {made.Count} shortcuts");
    }

    /// <summary>The Windows Share sheet for the selected files (the same one Explorer's Share button opens).</summary>
    public void Share()
    {
        var paths = TargetPaths().Where(File.Exists).ToList();
        if (paths.Count == 0 || Window == null) { Toast("Select one or more files to share. Folders can't be shared.", error: true); return; }
        try { Interop.ShareSheet.Show(Window, paths); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException or IOException)
        {
            Log.Warn("Share sheet failed: " + ex.Message);
            Toast("Could not open the Windows share sheet: " + ex.Message, error: true);
        }
    }

    /// <summary>
    /// Ctrl+N: another EasyFile window, in the current folder. It is its own process (own tabs; settings stay shared in
    /// config.json), see <c>--new-window</c> in the launcher. Hosted in EasyStart it uses EasyFile.exe beside it.
    /// </summary>
    public void NewWindow()
    {
        string exe = FilesHost.IsStandalone ? ShellIntegrationService.ExePath : Path.Combine(AppContext.BaseDirectory, "EasyFile.exe");
        if (!File.Exists(exe)) { Toast("A new window needs EasyFile.exe next to EasyStart.exe.", error: true); return; }
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        info.ArgumentList.Add(FilesCommandLine.NewWindowSwitch);
        if (Tab.IsFileSystem && Directory.Exists(Tab.Path)) info.ArgumentList.Add(Tab.Path);
        try { Process.Start(info)?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("New window: " + ex.Message);
            Toast("Could not start a new window: " + ex.Message, error: true);
        }
    }
}
