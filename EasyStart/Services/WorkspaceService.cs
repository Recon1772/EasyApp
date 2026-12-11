using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using EasyStart.Interop;
using EasyStart.Search;
using EasyStart.Services.QuickToggles;

namespace EasyStart.Services;

/// <summary>A named set of apps, folders, files and web addresses opened together (config "workspaces").</summary>
public sealed class Workspace
{
    /// <summary>Stable id; workspace pins point at it, so never change it.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<WorkspaceItem> Items { get; set; } = new();
    /// <summary>Start a Windows focus session when the workspace is launched.</summary>
    public bool Focus { get; set; }
    /// <summary>0..100: set the volume when launched. Null leaves it as it is.</summary>
    public int? Volume { get; set; }
}

public sealed class WorkspaceItem
{
    /// <summary>"app", "folder", "file" or "url".</summary>
    public string Kind { get; set; } = WorkspaceService.KindApp;
    /// <summary>App: an .exe, a shortcut or "shell:AppsFolder\&lt;AppUserModelID&gt;". Otherwise the path or address.</summary>
    public string Target { get; set; } = "";
    /// <summary>App: the program whose windows count as this app. Filled in when known (or learned at launch).</summary>
    public string? Exe { get; set; }
    /// <summary>Where its window goes on launch; null leaves it where it opens. For folders, the first one with a spot places the Files window.</summary>
    public WindowSpot? Window { get; set; }
}

/// <summary>An open top-level window with what identifies its app.</summary>
public sealed record WorkspaceWindow(IntPtr Handle, string? Exe, string? AppId, uint Pid);

/// <summary>Launching, capturing and checking workspaces.</summary>
public static class WorkspaceService
{
    public const string KindApp = "app", KindFolder = "folder", KindFile = "file", KindUrl = "url";
    private const string AppsFolder = @"shell:AppsFolder\";

    /// <summary>Raised on the UI thread after workspaces were added, changed or deleted (pins show their names).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<Workspace> All => ConfigService.Current.Workspaces;

    public static Workspace? Find(string id) => All.FirstOrDefault(w => w.Id == id);

    public static string NewId() => "w" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>"My workspace", or "My workspace 2" and so on when that name is taken.</summary>
    public static string UniqueName(string baseName)
    {
        string name = baseName;
        for (int n = 2; All.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{baseName} {n}";
        return name;
    }

    /// <summary>Saves the config and tells the views.</summary>
    public static void SaveAndNotify()
    {
        ConfigService.Save();
        Changed?.Invoke();
    }

    /// <summary>Makes loaded or imported workspaces consistent: names, unique ids, known kinds, safe addresses.</summary>
    public static void Normalize(AppConfig c)
    {
        c.Workspaces = (c.Workspaces ?? new()).Where(w => w != null && !string.IsNullOrWhiteSpace(w.Name)).ToList();
        var ids = new HashSet<string>();
        foreach (var w in c.Workspaces)
        {
            w.Name = w.Name.Trim();
            if (string.IsNullOrWhiteSpace(w.Id) || !ids.Add(w.Id)) { w.Id = NewId(); ids.Add(w.Id); }
            w.Items = (w.Items ?? new())
                .Where(i => i != null && !string.IsNullOrWhiteSpace(i.Target) && i.Kind is KindApp or KindFolder or KindFile or KindUrl)
                .ToList();
            foreach (var i in w.Items.Where(i => i.Kind == KindUrl)) i.Target = PinLayout.NormalizeUrl(i.Target) ?? "";
            w.Items.RemoveAll(i => i.Target.Length == 0); // never open odd schemes
            if (w.Volume is int v) w.Volume = Math.Clamp(v, 0, 100);
        }
    }

    // ---- Launching -------------------------------------------------------------------------

    /// <summary>
    /// Opens everything in the workspace. Apps that already have a window are reused (restored if
    /// minimised) instead of started again.
    /// </summary>
    public static void Launch(Workspace w)
    {
        Log.Info($"Launching workspace \"{w.Name}\" ({w.Items.Count} items)");
        var open = OpenWindows();
        var reused = AssignWindows(w.Items, open);
        // Start waiting for new windows before anything starts, so none is missed.
        var toPlace = w.Items.Where(i => i.Kind == KindApp && i.Window != null && !reused.ContainsKey(i)).ToList();
        var watcher = toPlace.Count > 0 ? LaunchWatcher.Begin(toPlace, open.Select(x => x.Handle)) : null;
        foreach (var item in w.Items)
        {
            switch (item.Kind)
            {
                case KindApp when reused.TryGetValue(item, out var win):
                    if (item.Window is { } spot) WindowLayoutService.Place(win.Handle, spot);
                    else if (NativeMethods.IsIconic(win.Handle)) NativeMethods.ShowWindow(win.Handle, NativeMethods.SW_RESTORE);
                    break;
                case KindApp:
                    var process = StartApp(item, out bool ok);
                    if (!ok) watcher?.Forget(item);
                    else watcher?.Started(item, process);
                    break;
                case KindFile or KindUrl:
                    ShellService.Open(item.Target);
                    break;
            }
        }
        var folders = w.Items.Where(i => i.Kind == KindFolder).Select(i => i.Target).ToList();
        var filesSpot = w.Items.FirstOrDefault(i => i.Kind == KindFolder && i.Window != null)?.Window;
        if (folders.Count > 0) FilesLauncher.OpenFolders(folders, filesSpot == null ? null : h => WindowLayoutService.Place(h, filesSpot));
        ApplySettings(w);
    }

    /// <summary>Starts the app; the process when the shell reports one (not for Store apps or apps that hand over to a running copy).</summary>
    private static Process? StartApp(WorkspaceItem item, out bool ok)
    {
        ok = true;
        try { return Process.Start(new ProcessStartInfo(item.Target) { UseShellExecute = true }); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { ok = false; return null; } // UAC cancelled
        catch (Exception ex) { Log.Error($"Workspace: starting {item.Target} failed", ex); ok = false; return null; }
    }

    private static void ApplySettings(Workspace w)
    {
        if (w.Volume is int v)
        {
            if (!VolumeService.Available) VolumeService.Refresh();
            VolumeService.SetLevel(v);
        }
        if (w.Focus)
            Task.Run(async () =>
            {
                await RadioService.StartAsync(); // first use loads the WinRT focus API
                if (RadioService.FocusOn == false) RadioService.SetFocus(true);
                else if (RadioService.FocusOn == null) Log.Info("Workspace: focus sessions aren't available to EasyStart on this PC");
            });
    }

    // ---- Matching windows to apps ------------------------------------------------------------

    /// <summary>The AppUserModelID a "shell:AppsFolder\…" target launches, else null.</summary>
    public static string? AppIdOfTarget(string target) =>
        target.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase) ? target[AppsFolder.Length..] : null;

    /// <summary>
    /// Whether a window belongs to this app item: the same packaged app (AppUserModelID), else the
    /// same program (exe path; an .exe target is its own program).
    /// </summary>
    public static bool Matches(WorkspaceItem item, string? exe, string? appId)
    {
        if (item.Kind != KindApp) return false;
        if (AppIdOfTarget(item.Target) is { } id && appId != null && string.Equals(id, appId, StringComparison.OrdinalIgnoreCase)) return true;
        string? want = item.Exe ?? (item.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? item.Target : null);
        return want != null && exe != null && string.Equals(want, exe, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gives each app item at most one matching window (top of the Z-order first); a window is used once.</summary>
    public static Dictionary<WorkspaceItem, WorkspaceWindow> AssignWindows(IEnumerable<WorkspaceItem> items, IReadOnlyList<WorkspaceWindow> windows)
    {
        var map = new Dictionary<WorkspaceItem, WorkspaceWindow>();
        var used = new HashSet<IntPtr>();
        foreach (var item in items.Where(i => i.Kind == KindApp))
        {
            var win = windows.FirstOrDefault(x => !used.Contains(x.Handle) && Matches(item, x.Exe, x.AppId));
            if (win == null) continue;
            used.Add(win.Handle);
            map[item] = win;
        }
        return map;
    }

    /// <summary>Open app windows (as Alt+Tab lists them), EasyStart's own left out.</summary>
    public static List<WorkspaceWindow> OpenWindows()
    {
        uint self = (uint)Environment.ProcessId;
        var list = new List<WorkspaceWindow>();
        foreach (var w in WindowSwitcherPlugin.List())
        {
            NativeMethods.GetWindowThreadProcessId(w.Handle, out uint pid);
            if (pid == self) continue;
            list.Add(Describe(w.Handle, pid, w.ExePath));
        }
        return list;
    }

    /// <summary>What identifies the app behind a window. Store apps live in ApplicationFrameHost: their own process is the CoreWindow child's.</summary>
    public static WorkspaceWindow Describe(IntPtr hwnd, uint pid, string? exe)
    {
        uint appPid = pid;
        var sb = new StringBuilder(64);
        NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        if (sb.ToString() == "ApplicationFrameWindow")
        {
            exe = null; // ApplicationFrameHost.exe says nothing about the app
            var core = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core != IntPtr.Zero) NativeMethods.GetWindowThreadProcessId(core, out appPid);
        }
        return new WorkspaceWindow(hwnd, exe, AppIdOfProcess(appPid), pid);
    }

    private static string? AppIdOfProcess(uint pid)
    {
        IntPtr p = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            uint len = 256;
            var sb = new StringBuilder((int)len);
            return NativeMethods.GetApplicationUserModelId(p, ref len, sb) == 0 && sb.Length > 0 ? sb.ToString() : null;
        }
        finally { NativeMethods.CloseHandle(p); }
    }

    // ---- Capturing ---------------------------------------------------------------------------

    /// <summary>The app item that would start this window's app again, or null when it can't be started.</summary>
    public static WorkspaceItem? AppItemFor(WorkspaceWindow w)
    {
        if (w.AppId != null) return new WorkspaceItem { Kind = KindApp, Target = AppsFolder + w.AppId, Exe = w.Exe };
        if (w.Exe != null) return new WorkspaceItem { Kind = KindApp, Target = w.Exe, Exe = w.Exe };
        return null;
    }

    /// <summary>A new (unsaved) workspace with one app item per open window and the folders open in Files.</summary>
    public static Workspace CaptureCurrent(string name)
    {
        var w = new Workspace { Id = NewId(), Name = name };
        foreach (var win in OpenWindows())
            if (AppItemFor(win) is { } item)
            {
                item.Window = WindowLayoutService.SpotOf(win.Handle);
                w.Items.Add(item);
            }
        foreach (var folder in FilesLauncher.OpenTabs())
            w.Items.Add(new WorkspaceItem { Kind = KindFolder, Target = folder });
        if (w.Items.FirstOrDefault(i => i.Kind == KindFolder) is { } first) first.Window = FilesSpot();
        return w;
    }

    private static WindowSpot? FilesSpot() => FilesLauncher.WindowHandle() is var h && h != IntPtr.Zero ? WindowLayoutService.SpotOf(h) : null;

    /// <summary>
    /// Saves where the workspace's windows are now: each app item takes the spot of its open window,
    /// the first folder takes the Files window's. Returns how many spots were saved.
    /// </summary>
    public static int RememberSpots(Workspace w)
    {
        int n = 0;
        foreach (var (item, win) in AssignWindows(w.Items, OpenWindows()))
            if (WindowLayoutService.SpotOf(win.Handle) is { } spot) { item.Window = spot; n++; }
        if (w.Items.FirstOrDefault(i => i.Kind == KindFolder) is { } first && FilesSpot() is { } files) { first.Window = files; n++; }
        return n;
    }

    /// <summary>A new app item for a program or shortcut the user picked (its exe is looked up for shortcuts).</summary>
    public static WorkspaceItem AppItemForPath(string path)
    {
        string? exe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path
            : JumpListService.LinkTarget(path) is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : null;
        return new WorkspaceItem { Kind = KindApp, Target = path, Exe = exe };
    }
}
