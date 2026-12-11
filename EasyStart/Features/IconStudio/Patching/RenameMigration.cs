using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using EasyStart.IconStudio.Models;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// First run after the rename (NothingStart → EasyStart): moves Icon Studio's backup list from
/// %LOCALAPPDATA%\NothingStart\IconStudio to %LOCALAPPDATA%\EasyStart\IconStudio and renames the file-type ProgIDs it
/// created (Win11IconStudio.&lt;ext&gt; → IconStudio.&lt;ext&gt;), so Restore keeps working for icons patched before.
/// The .ico files stay in the old PatchedIcons folder: live patches (registry, desktop.ini, shortcuts) point at them by
/// full path, and <see cref="IconPatchService"/> still counts that folder as its own.
/// </summary>
public static class RenameMigration
{
    public const string OldProgIdPrefix = "Win11IconStudio.";
    public const string ProgIdPrefix = "IconStudio.";
    public const string DoneMarker = "backups.json.migrated-to-EasyStart";
    /// <summary>The old list, kept beside it until the move has fully worked.</summary>
    public const string SafetyCopy = "backups.json.before-rename.bak";

    private const string Classes = @"Software\Classes\";

    /// <summary>Returns true if a list was moved. Never throws: a failure is logged, undone, and retried next start.</summary>
    public static bool Run(string oldDir, string newDir)
    {
        string oldFile = Path.Combine(oldDir, "backups.json");
        string newFile = Path.Combine(newDir, "backups.json");
        if (!File.Exists(oldFile) || File.Exists(newFile)) return false;

        string bak = Path.Combine(oldDir, SafetyCopy);
        var undo = new List<Action>();
        var deleteAfter = new List<string>();
        bool newFileWritten = false;
        try
        {
            File.Copy(oldFile, bak, overwrite: true);
            var entries = JsonSerializer.Deserialize<List<PatchBackupEntry>>(File.ReadAllText(oldFile)) ?? new();

            var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int progIds = 0;
            foreach (var e in entries)
                if (RenameProgId(e, moved, undo, deleteAfter)) progIds++;

            Directory.CreateDirectory(newDir);
            string tmp = newFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, newFile);
            newFileWritten = true;

            // A batch that stopped halfway is finished or undone by the health check, from the new folder.
            string journal = Path.Combine(oldDir, "batch-in-progress.json");
            if (File.Exists(journal)) File.Move(journal, Path.Combine(newDir, "batch-in-progress.json"));

            // Everything the new list needs is in place: now the old names can go.
            foreach (string key in deleteAfter)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
                { IconStudioLog.Error($"Rename: could not delete the old ProgID HKCU\\{key} (harmless, nothing uses it now)", ex); }
            }
            File.Move(oldFile, Path.Combine(oldDir, DoneMarker), overwrite: true);
            File.Delete(bak);
            File.WriteAllText(Path.Combine(oldDir, "README - used by EasyStart.txt"),
                "NothingStart is now called EasyStart.\r\n" +
                "Icons you patched before the rename still use the .ico files in PatchedIcons here,\r\n" +
                "so do not delete this folder while those patches are active.\r\n" +
                $"The backup list moved to {newDir}.\r\n" +
                "Restoring those icons in Icon Studio, or uninstalling EasyStart, cleans this up.\r\n");

            IconStudioLog.Info($"Rename: moved the backup list ({entries.Count} entries) from {oldDir} to {newDir}; " +
                               $"{progIds} entries now use {ProgIdPrefix}<ext> ProgIDs; patched icons stay in {Path.Combine(oldDir, "PatchedIcons")}");
            return true;
        }
        catch (Exception ex)
        {
            IconStudioLog.Error($"Rename: moving Icon Studio's backup list from {oldDir} to {newDir} failed; undoing it, will retry at the next start", ex);
            for (int i = undo.Count - 1; i >= 0; i--)
            {
                try { undo[i](); }
                catch (Exception uex) { IconStudioLog.Error("Rename: undo step failed", uex); }
            }
            try
            {
                if (newFileWritten) File.Delete(newFile);
                File.Delete(newFile + ".tmp");
                if (!File.Exists(oldFile) && File.Exists(bak)) File.Copy(bak, oldFile);
            }
            catch (Exception rex) { IconStudioLog.Error($"Rename: putting the old list back failed; it is kept as {bak}", rex); }
            return false;
        }
    }

    /// <summary>
    /// Copies an old Win11IconStudio.&lt;ext&gt; ProgID to IconStudio.&lt;ext&gt;, points the extension at the new one
    /// and updates the entry. The old key is only deleted once the new list is saved (<paramref name="deleteAfter"/>).
    /// </summary>
    private static bool RenameProgId(PatchBackupEntry e, HashSet<string> moved, List<Action> undo, List<string> deleteAfter)
    {
        string? oldRoot = e.CreatedCustomProgIdRootKey;
        if (e.TargetType != PatchTargetType.FileExtension || oldRoot == null) return false;
        string oldProgId = Path.GetFileName(oldRoot);
        if (!oldProgId.StartsWith(OldProgIdPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        string newProgId = ProgIdPrefix + oldProgId[OldProgIdPrefix.Length..];
        string newRoot = Classes + newProgId;

        if (moved.Add(oldProgId))
        {
            using var source = Registry.CurrentUser.OpenSubKey(oldRoot);
            using var existing = Registry.CurrentUser.OpenSubKey(newRoot);
            if (source != null && existing == null)
            {
                using (var target = Registry.CurrentUser.CreateSubKey(newRoot))
                    CopyTree(source, target);
                undo.Add(() => Registry.CurrentUser.DeleteSubKeyTree(newRoot, throwOnMissingSubKey: false));
                deleteAfter.Add(oldRoot);
            }

            // Only move the binding Icon Studio made; anything else an app set since is left alone.
            if (e.CreatedCustomExtKey is { } extKeyPath)
            {
                using var extKey = Registry.CurrentUser.OpenSubKey(extKeyPath, writable: true);
                if (extKey != null && string.Equals(extKey.GetValue("") as string, oldProgId, StringComparison.OrdinalIgnoreCase))
                {
                    extKey.SetValue("", newProgId);
                    undo.Add(() =>
                    {
                        using var k = Registry.CurrentUser.OpenSubKey(extKeyPath, writable: true);
                        k?.SetValue("", oldProgId);
                    });
                }
            }
        }

        e.CreatedCustomProgIdRootKey = newRoot;
        e.RegistrySubKey = Swap(e.RegistrySubKey, oldProgId, newProgId);
        e.CreatedRegistryRoot = Swap(e.CreatedRegistryRoot, oldProgId, newProgId);
        e.TargetDisplayName = Swap(e.TargetDisplayName, oldProgId, newProgId) ?? e.TargetDisplayName;
        return true;
    }

    private static string? Swap(string? text, string oldName, string newName) =>
        text?.Replace(oldName, newName, StringComparison.OrdinalIgnoreCase);

    private static void CopyTree(RegistryKey from, RegistryKey to)
    {
        foreach (string name in from.GetValueNames())
            to.SetValue(name, from.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!, from.GetValueKind(name));
        foreach (string sub in from.GetSubKeyNames())
        {
            using var s = from.OpenSubKey(sub);
            using var t = to.CreateSubKey(sub);
            if (s != null) CopyTree(s, t);
        }
    }
}
