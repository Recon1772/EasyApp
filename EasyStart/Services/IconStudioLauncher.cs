using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace EasyStart.Services;

/// <summary>
/// Opens Icon Studio (Features/IconStudio). Like FilesLauncher, only the NoInlining methods mention
/// Icon Studio types, so EasyStart.IconStudio.dll loads the first time one of them runs.
/// </summary>
public static class IconStudioLauncher
{
    /// <summary>Opens Icon Studio once the menu has finished closing.</summary>
    public static void Open()
    {
        var t = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher) { Interval = TimeSpan.FromMilliseconds(170) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            try { OpenNow(); }
            catch (Exception ex) { Log.Error("Opening Icon Studio failed", ex); }
        };
        t.Start();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenNow()
    {
        RememberPlacement();
        EasyStart.IconStudio.IconStudioHost.Open();
    }

    /// <summary>Icon Studio opens on the monitor it was last closed on, at that size.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RememberPlacement() =>
        EasyStart.IconStudio.IconStudioHost.WindowCreated ??= w => EasyApp.Theme.Placement.Remember(w,
            () => ConfigService.Current.IconStudioPlacement,
            v => { if (SafeMode.IsOn) return; ConfigService.Current.IconStudioPlacement = v; ConfigService.Save(); });

    /// <summary>From the file manager's "Change icon…": opens Icon Studio with this folder, drive, shortcut or file selected.</summary>
    public static void OpenFor(string path)
    {
        try { OpenForNow(path); }
        catch (Exception ex) { Log.Error("Opening Icon Studio failed", ex); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenForNow(string path)
    {
        RememberPlacement();
        EasyStart.IconStudio.IconStudioHost.Open(path);
    }

    /// <summary>
    /// Once after startup: warns about patched icons that lost their file in Icon Studio's store, a batch that ended
    /// halfway, or patches a Windows/app update put back. The list is read on a worker without Icon Studio; Icon
    /// Studio (its DLL) loads only when <see cref="NeedsFullCheck"/> finds a reason, and its own check then says what
    /// is wrong. People who never patched an icon, or whose icons are fine, pay nothing.
    /// </summary>
    public static void CheckStoredIcons()
    {
        // Same folder as BackupStore.DefaultDataDirectory (not AppPaths: patched icons belong to the PC).
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dir = Path.Combine(local, "EasyStart", "IconStudio");
        // Before the rename the list was in NothingStart's folder; the full check loads Icon Studio, which moves it.
        string oldList = Path.Combine(local, "NothingStart", "IconStudio", "backups.json");
        var dispatcher = Application.Current.Dispatcher;
        Task.Run(() =>
        {
            bool renamePending = File.Exists(oldList) && !File.Exists(Path.Combine(dir, "backups.json"));
            if (!renamePending && !NeedsFullCheck(dir)) return;
            dispatcher.BeginInvoke(() =>
            {
                try { CheckStoredIconsNow(); }
                catch (Exception ex) { Log.Error("Checking Icon Studio's patched icons failed", ex); }
            }, DispatcherPriority.ApplicationIdle);
        });
    }

    /// <summary>
    /// True when Icon Studio's full check is needed: a batch journal is left over, the list can't be read, an entry's
    /// icon file (and its portable copy) is gone, or an entry's live icon may have been changed back (its registry
    /// value or desktop.ini differs from what was written, or its shortcut was rewritten after the patch). Property
    /// names as Icon Studio's BackupStore writes them (PatchBackupEntry, no naming policy, TargetType as a number).
    /// </summary>
    public static bool NeedsFullCheck(string dataDir)
    {
        if (File.Exists(Path.Combine(dataDir, "batch-in-progress.json"))) return true;
        string backupsPath = Path.Combine(dataDir, "backups.json");
        if (!File.Exists(backupsPath)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(backupsPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return true;
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) return true;
                string? applied = Text(entry, "AppliedIconPath");
                if (!string.IsNullOrEmpty(applied) && !File.Exists(applied) &&
                    !(Text(entry, "LocalPortableIconPath") is { Length: > 0 } local && File.Exists(local)))
                    return true;
                if (MayBeReverted(entry)) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {
            Log.Info($"Icon Studio's backup list needs a full check: {ex.Message}");
            return true;
        }

        static string? Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        // A cheap first look; Icon Studio's IsStillApplied decides. Only entries from 2.20.0 on record AppliedIconRef.
        static bool MayBeReverted(JsonElement e)
        {
            if (Text(e, "AppliedIconRef") is not { Length: > 0 } ours) return false;
            int type = e.TryGetProperty("TargetType", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : -1;
            string key = Text(e, "TargetKey") ?? "";
            switch (type)
            {
                case 0: // Folder: desktop.ini no longer names our icon
                    string ini = Path.Combine(key, "desktop.ini");
                    return Directory.Exists(key) && (!File.Exists(ini) || !File.ReadAllText(ini).Contains("IconResource=" + ours, StringComparison.OrdinalIgnoreCase));
                case 1 or 2 or 4: // file type, Desktop icon, drive: the HKCU value differs
                    if (Text(e, "RegistrySubKey") is not { Length: > 0 } subKey) return false;
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey))
                        return !string.Equals(k?.GetValue(Text(e, "RegistryValueName") ?? "", null,
                            Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString(), ours, StringComparison.OrdinalIgnoreCase);
                case 3: // shortcut: rewritten well after the patch (an app update replaces its shortcut)
                    return File.Exists(key) && e.TryGetProperty("TimestampUtc", out var ts) && ts.TryGetDateTime(out var patched) &&
                           File.GetLastWriteTimeUtc(key) > patched.ToUniversalTime().AddMinutes(1);
                default:
                    return false;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckStoredIconsNow() => EasyStart.IconStudio.IconStudioHost.CheckHealth();

    /// <summary>EasyStart.exe --iconstudio-restore-all (used by uninstall.ps1). Returns the exit code.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RestoreAll() => EasyStart.IconStudio.IconStudioHost.RestoreAll();

    /// <summary>EasyStart.exe --iconstudio-elevated &lt;job&gt;: one protected icon change, then exit.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RunElevatedJob(string payload) => EasyStart.IconStudio.IconStudioHost.RunElevatedJob(payload);
}
