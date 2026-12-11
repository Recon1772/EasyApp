using System.Windows;
using EasyStart.IconStudio.Patching;

namespace EasyStart.IconStudio;

/// <summary>
/// EasyStart's way in to Icon Studio. Everything here runs only when the user opens Icon Studio
/// or EasyStart is started with one of the Icon Studio command-line modes.
/// </summary>
public static class IconStudioHost
{
    private static IconStudioWindow? _window;

    /// <summary>Set by EasyStart: runs for each new window before it shows (restores its monitor and size).</summary>
    public static Action<Window>? WindowCreated { get; set; }

    /// <summary>
    /// Opens Icon Studio, or brings the open window to the front. With a <paramref name="target"/>
    /// (folder, drive, .lnk/.url shortcut or any file for its type) that item is selected.
    /// </summary>
    public static void Open(string? target = null)
    {
        if (_window == null)
        {
            var window = new IconStudioWindow();
            _window = window;
            window.Closed += (_, _) => { _window = null; ReleaseMemory(new WeakReference(window)); };
            // Runs after the window's own Loaded handler has listed the targets.
            if (target != null) window.Loaded += (_, _) => window.Preselect(target);
            WindowCreated?.Invoke(window);
            window.Show();
        }
        else if (target != null)
        {
            _window.Preselect(target);
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>
    /// After the window closes, give its memory (rendered previews, app lists) back to Windows now
    /// rather than at EasyStart's next GC. WPF finishes tearing the window down a moment later.
    /// </summary>
    private static void ReleaseMemory(WeakReference closed)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            try { SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1); } catch { }
            WindowReleased = !closed.IsAlive;
        };
        timer.Start();
    }

    /// <summary>Whether the last closed window was garbage-collected (for diagnostics).</summary>
    public static bool? WindowReleased { get; private set; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    /// <summary>Elevated helper mode (EasyStart.exe --iconstudio-elevated &lt;job&gt;). Returns the exit code.</summary>
    public static int RunElevatedJob(string payload) => Elevation.Execute(payload);

    /// <summary>
    /// Headless "restore every patched icon" used by EasyStart's uninstaller
    /// (EasyStart.exe --iconstudio-restore-all). Returns 0 when everything was restored,
    /// 2 when some patches are still active (their backups are kept), 1 on error.
    /// </summary>
    public static int RestoreAll(string? dataDir = null)
    {
        try
        {
            // The uninstaller waits for a change that is still running (Icon Studio open, a batch) instead of failing.
            var service = new IconPatchService(new BackupStore(dataDir)) { LockWait = TimeSpan.FromSeconds(30) };
            // A damaged backup list with no usable copy: nothing can be restored, so report failure
            // (the uninstaller then keeps the data and shows a message) instead of "all restored".
            if (service.Backups.IsBlocked) return 1;
            foreach (var o in service.RestoreAll().Where(o => !o.Result.Success))
                IconStudioLog.Warn($"Uninstall restore: {o.Entry.TargetKey}: {o.Result.Message}");
            service.RefreshWindowsIconCache(restartExplorer: false);
            return service.Backups.Entries.Count == 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            IconStudioLog.Error("Restoring all patched icons (uninstall) failed", ex);
            return 1;
        }
    }

    /// <summary>
    /// At EasyStart's startup and when Icon Studio opens: a batch that ended halfway (crash), patched icons whose
    /// file in the store is gone (P8), and patches that Windows or an app update put back. Each is listed with a choice.
    /// "Not now" is remembered until EasyStart restarts.
    /// </summary>
    public static void CheckHealth(Window? owner = null, IconPatchService? service = null)
    {
        service ??= new IconPatchService(new BackupStore());
        // Loading may have recovered from a damaged list (P1); this load is the one that noticed, so say it here.
        if (owner == null && service.Backups.LoadProblem is { } problem) ReportDialog.Show(null, "Icon Studio", problem);
        if (service.Backups.IsBlocked) return;

        CheckUnfinishedBatch(owner, service);
        CheckMissingIcons(owner, service);
        CheckRevertedIcons(owner, service);
    }

    private static readonly HashSet<string> NotNow = new();

    private static void CheckUnfinishedBatch(Window? owner, IconPatchService service)
    {
        var journal = service.FindUnfinishedBatch();
        if (journal == null) return;
        int answer = ReportDialog.Show(owner, "Icon Studio",
            $"Icon Studio was closed while it was in the middle of '{journal.Label}' (started {journal.StartedUtc.ToLocalTime():g}), " +
            "so only part of it was applied.\n\n" +
            "Undo it: puts back the items it changed. Items that already had an Icon Studio icon before keep the new one.\n" +
            "Keep it: keeps what was applied; it stays in Backups as one action you can undo later.",
            "Undo it", "Keep it");
        if (answer == 0)
        {
            var outcomes = service.UndoUnfinishedBatch(journal);
            service.RefreshWindowsIconCache(restartExplorer: false);
            ReportDialog.Show(owner, "Icon Studio", RestoreFlow.Report(outcomes));
        }
        else
        {
            service.KeepUnfinishedBatch();
        }
    }

    private static void CheckMissingIcons(Window? owner, IconPatchService service)
    {
        var missing = service.FindMissingStoredIcons().Where(e => !NotNow.Contains("missing:" + e.Id)).ToList();
        if (missing.Count == 0) return;

        string list = string.Join("\n", missing.Select(e => $"• {e.TargetDisplayName}  ({e.TargetKey})\n   missing: {e.AppliedIconPath}"));
        int answer = ReportDialog.Show(owner, "Icon Studio",
            $"{missing.Count} patched icon(s) lost their icon file, so Windows shows them blank or generic:\n\n{list}\n\n" +
            $"Icon Studio keeps these files in {service.Backups.PatchedIconsDirectory}; that folder must not be deleted while icons are patched.\n\n" +
            "Re-create: makes the icon files again from the backup, leaving the patches as they are.\n" +
            "Restore originals: puts these items back to their Windows icons.",
            "Re-create", "Restore originals", "Not now");

        if (answer == 0)
        {
            var results = missing.Select(e => service.RecreateStoredIcon(e)).ToList();
            service.RefreshWindowsIconCache(restartExplorer: false);
            int ok = results.Count(r => r.Success);
            ReportDialog.Show(owner, "Icon Studio",
                $"Re-created {ok} of {results.Count}.\n\n" + string.Join("\n", results.Select(r => (r.Success ? "✓ " : "✗ ") + r.Message)) +
                (ok < results.Count ? "\n\nFor the ones not re-created, open Icon Studio > Backups & Cache to restore them or patch them again." : ""));
        }
        else if (answer == 1)
        {
            RestoreFlow.Run(owner, service, missing);
        }
        else
        {
            foreach (var e in missing) NotNow.Add("missing:" + e.Id);
        }
    }

    private static void CheckRevertedIcons(Window? owner, IconPatchService service)
    {
        var reverted = service.FindRevertedPatches().Where(e => !NotNow.Contains("reverted:" + e.Id)).ToList();
        if (reverted.Count == 0) return;

        string list = string.Join("\n", reverted.Select(e => $"• {e.TargetDisplayName}  ({e.TargetKey})"));
        int answer = ReportDialog.Show(owner, "Icon Studio",
            $"{reverted.Count} patched icon(s) were changed back since Icon Studio set them, usually by a Windows or app update:\n\n{list}\n\n" +
            "Re-apply: sets Icon Studio's icon again. What Windows shows now becomes the original that Restore goes back to.\n" +
            "Forget these: keeps the current icons and removes their backups.",
            "Re-apply", "Forget these", "Not now");

        if (answer == 0)
        {
            var results = reverted.Select(e => service.ReapplyEntry(e)).ToList();
            service.RefreshWindowsIconCache(restartExplorer: false);
            int ok = results.Count(r => r.Success);
            ReportDialog.Show(owner, "Icon Studio",
                $"Re-applied {ok} of {results.Count}.\n\n" + string.Join("\n", results.Select(r => (r.Success ? "✓ " : "✗ ") + r.Message)));
        }
        else if (answer == 1)
        {
            // Restore leaves an icon that is no longer ours as it is and only drops its backup.
            ReportDialog.Show(owner, "Icon Studio", RestoreFlow.Report(service.RestoreEntries(reverted)));
        }
        else
        {
            foreach (var e in reverted) NotNow.Add("reverted:" + e.Id);
        }
    }
}
