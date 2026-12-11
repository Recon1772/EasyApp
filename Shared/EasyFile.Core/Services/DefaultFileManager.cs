using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace EasyFile.Services;

/// <summary>
/// The retired "Make EasyFile the default file manager" option (up to v2.18.0): a few values under
/// HKCU\Software\Classes, with the previous state saved to explorer-default.json. It pointed Windows straight at
/// EasyFile.exe, so a missing exe broke Win+E; v2.19.0 replaced it with ExplorerTakeover, which changes nothing in
/// Windows. Only the clean-up is left: <see cref="CleanUpLeftovers"/> on start, <see cref="Restore"/> for
/// --restore-explorer and the uninstallers. <see cref="TurnOn"/> stays for the tests that check the clean-up.
/// </summary>
public static class DefaultFileManager
{
    public const string VerbName = "NothingFiles.open";
    /// <summary>"File Explorer Home": what Win+E opens.</summary>
    public const string HomeClsid = "{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";
    /// <summary>Command-line switch the Win+E entry passes (opens a Home tab).</summary>
    public const string WinESwitch = "--win-e";

    // Tests point these somewhere harmless.
    internal static string ClassesRoot = @"Software\Classes";
    internal static string BackupPath = Path.Combine(ConfigService.DataDir, "explorer-default.json");
    internal static string AttemptsPath = Path.Combine(ConfigService.DataDir, "start-attempts.txt"); // old start guard; deleted on restore

    public sealed class Change
    {
        public string Key { get; set; } = "";
        public string? Name { get; set; }
        public bool Existed { get; set; }
        public string? OldValue { get; set; }
        public string NewValue { get; set; } = "";
    }

    public sealed class Backup
    {
        public int Version { get; set; } = 1;
        public string Exe { get; set; } = "";
        public List<Change> Values { get; set; } = new();
        /// <summary>Keys this feature created (parents first); deleted on restore if nothing else was put in them.</summary>
        public List<string> CreatedKeys { get; set; } = new();
    }

    public static bool IsOn => File.Exists(BackupPath);

    /// <summary>The exe the current setting points at (null when off or unreadable). Two installs share the data folder.</summary>
    public static string? CurrentExe()
    {
        try { return File.Exists(BackupPath) ? JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupPath))?.Exe : null; }
        catch { return null; }
    }

    /// <summary>The values written, relative to HKCU\Software\Classes. (key, value name or null for default, data)</summary>
    internal static List<(string Key, string? Name, string Value)> Wanted(string exe)
    {
        var list = new List<(string, string?, string)>();
        foreach (var cls in new[] { "Directory", "Drive" })
        {
            list.Add(($@"{cls}\shell", null, VerbName));
            list.Add(($@"{cls}\shell\{VerbName}", "MUIVerb", "Open in EasyFile"));
            list.Add(($@"{cls}\shell\{VerbName}", "Icon", $"\"{exe}\",0"));
            list.Add(($@"{cls}\shell\{VerbName}\command", null, $"\"{exe}\" \"%1\""));
        }
        list.Add(($@"CLSID\{HomeClsid}\shell\opennewwindow\command", null, $"\"{exe}\" {WinESwitch}"));
        list.Add(($@"CLSID\{HomeClsid}\shell\opennewwindow\command", "DelegateExecute", ""));
        return list;
    }

    /// <summary>Turns it on (or re-points it at <paramref name="exe"/>). Throws with a readable message on failure; nothing is left half-done.</summary>
    internal static void TurnOn(string exe)
    {
        if (!File.Exists(exe)) throw new InvalidOperationException("EasyFile.exe was not found at " + exe);
        if (IsOn) Restore(); // re-apply from a clean state (e.g. the exe moved)

        var backup = new Backup { Exe = exe };
        var wanted = Wanted(exe);
        using var root = Registry.CurrentUser.CreateSubKey(ClassesRoot);
        foreach (var (key, name, value) in wanted)
        {
            // Every missing key on the way down is ours.
            string path = "";
            foreach (var part in key.Split('\\'))
            {
                path = path.Length == 0 ? part : path + "\\" + part;
                if (backup.CreatedKeys.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                using var existing = root.OpenSubKey(path);
                if (existing == null) backup.CreatedKeys.Add(path);
            }
            if (backup.Values.Any(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && c.Name == name)) continue;
            using var k = root.OpenSubKey(key);
            object? old = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (old != null && k!.GetValueKind(name) is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
                throw new InvalidOperationException($"HKCU\\{ClassesRoot}\\{key} already has a non-text value \"{name ?? "(default)"}\"; nothing was changed.");
            backup.Values.Add(new Change { Key = key, Name = name, Existed = old != null, OldValue = old as string, NewValue = value });
        }

        // Backup first, so a failure half-way can always be undone.
        Directory.CreateDirectory(Path.GetDirectoryName(BackupPath)!);
        string tmp = BackupPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, BackupPath, overwrite: true);
        try
        {
            foreach (var (key, name, value) in wanted)
            {
                using var k = root.CreateSubKey(key);
                k.SetValue(name, value, RegistryValueKind.String);
            }
        }
        catch
        {
            try { Restore(); } catch (Exception ex) { Log.Error("Undoing a failed default file manager change", ex); }
            throw;
        }
        NotifyAssociationsChanged();
        Log.Info($"EasyFile is the default file manager ({wanted.Count} values under HKCU\\{ClassesRoot}, backup {BackupPath})");
    }

    /// <summary>
    /// Puts every value back as it was and removes the keys this feature created. A value someone else changed since is
    /// left alone and listed in the result. Without a backup file, only entries that point at EasyFile are removed.
    /// </summary>
    public static List<string> Restore()
    {
        var skipped = new List<string>();
        Backup? backup = null;
        try { if (File.Exists(BackupPath)) backup = JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupPath)); }
        catch (Exception ex) { Log.Error("Reading " + BackupPath, ex); }

        using var root = Registry.CurrentUser.CreateSubKey(ClassesRoot);
        if (backup != null)
        {
            for (int i = backup.Values.Count - 1; i >= 0; i--)
            {
                var c = backup.Values[i];
                using var k = root.OpenSubKey(c.Key, writable: true);
                var current = k?.GetValue(c.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (current != c.NewValue)
                {
                    // Already back to the old state (or gone with no old value): nothing to do. Otherwise someone else changed it.
                    if (!(current == c.OldValue || (current == null && !c.Existed)))
                        skipped.Add($@"HKCU\{ClassesRoot}\{c.Key} [{c.Name ?? "(default)"}]");
                    continue;
                }
                if (c.Existed) k!.SetValue(c.Name, c.OldValue ?? "", RegistryValueKind.String);
                else k!.DeleteValue(c.Name ?? "", throwOnMissingValue: false);
            }
            for (int i = backup.CreatedKeys.Count - 1; i >= 0; i--) DeleteIfEmpty(root, backup.CreatedKeys[i]);
        }
        else
        {
            foreach (var cls in new[] { "Directory", "Drive" })
            {
                using (var shell = root.OpenSubKey($@"{cls}\shell", writable: true))
                    if (shell?.GetValue(null) as string == VerbName) shell.DeleteValue("", throwOnMissingValue: false);
                root.DeleteSubKeyTree($@"{cls}\shell\{VerbName}", throwOnMissingSubKey: false);
                DeleteIfEmpty(root, $@"{cls}\shell");
                DeleteIfEmpty(root, cls);
            }
            string win = $@"CLSID\{HomeClsid}\shell\opennewwindow";
            bool ours;
            using (var cmd = root.OpenSubKey(win + @"\command"))
                ours = (cmd?.GetValue(null) as string)?.Contains("NothingFiles", StringComparison.OrdinalIgnoreCase) == true;
            if (ours)
            {
                root.DeleteSubKeyTree(win, throwOnMissingSubKey: false);
                foreach (var k in new[] { $@"CLSID\{HomeClsid}\shell", $@"CLSID\{HomeClsid}" }) DeleteIfEmpty(root, k);
            }
        }

        try { File.Delete(BackupPath); } catch (Exception ex) { Log.Error("Deleting " + BackupPath, ex); }
        ResetAttempts();
        NotifyAssociationsChanged();
        Log.Info("File Explorer is the default file manager again" + (skipped.Count > 0 ? "; changed by someone else, left alone: " + string.Join(", ", skipped) : ""));
        return skipped;
    }

    private static void DeleteIfEmpty(RegistryKey root, string path)
    {
        try
        {
            using (var k = root.OpenSubKey(path))
                if (k == null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
            root.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
        catch (Exception ex) { Log.Error("Removing empty key " + path, ex); }
    }

    /// <summary>
    /// True when the retired option is still on, or left values pointing at EasyFile behind (e.g. its backup was lost).
    /// </summary>
    public static bool HasLeftovers()
    {
        if (IsOn) return true;
        using var root = Registry.CurrentUser.OpenSubKey(ClassesRoot);
        if (root == null) return false;
        foreach (var cls in new[] { "Directory", "Drive" })
            using (var shell = root.OpenSubKey($@"{cls}\shell"))
                if (shell?.GetValue(null) as string == VerbName) return true;
        using var cmd = root.OpenSubKey($@"CLSID\{HomeClsid}\shell\opennewwindow\command");
        return (cmd?.GetValue(null) as string)?.Contains("NothingFiles", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>
    /// On start: removes what the retired option left in the registry. Returns true when it did, so the caller can turn
    /// on the new "Open EasyFile instead of File Explorer" switch for someone who had the old one on.
    /// </summary>
    public static bool CleanUpLeftovers()
    {
        try
        {
            if (!HasLeftovers()) return false;
            var skipped = Restore();
            Log.Info("Removed the retired default file manager settings" + (skipped.Count > 0 ? "; left alone: " + string.Join(", ", skipped) : ""));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Removing the retired default file manager settings", ex);
            return false;
        }
    }

    private static void ResetAttempts()
    {
        try { if (File.Exists(AttemptsPath)) File.Delete(AttemptsPath); } catch (Exception ex) { Log.Error("Deleting " + AttemptsPath, ex); }
    }

    /// <summary>A plain Windows message box: works even when WPF could not start.</summary>
    public static void NativeMessage(string text, bool error = false) =>
        MessageBoxW(IntPtr.Zero, text, "EasyFile", error ? 0x10u : 0x40u);

    private static void NotifyAssociationsChanged()
    {
        try { SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
