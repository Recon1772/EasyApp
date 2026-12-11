using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>Settings backup: export to and import from one ".easybackup" file (Settings > Backup and the palette).</summary>
public static class BackupFlow
{
    private static string AppVersion => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";

    private static string ReadNotes()
    {
        try { return File.Exists(ConfigService.NotesPath) ? File.ReadAllText(ConfigService.NotesPath) : ""; }
        catch { return ""; }
    }

    /// <summary>The settings as they are now. Pinned snippets only when asked (they are not encrypted in a backup).</summary>
    private static BackupFile Current(bool includeClips)
    {
        App.Current.Menu?.SaveState(); // notes typed a moment ago
        return BackupService.Build(ConfigService.Current, ReadNotes(),
            includeClips ? ClipboardService.Store.Entries : null, BackupService.ReadFilesConfig(), AppVersion, DateTime.Now);
    }

    public static void Export(Window? owner)
    {
        try
        {
            bool include = false;
            int pinned = ClipboardService.Store.Entries.Count(e => e.Pinned);
            if (pinned > 0)
                include = ConfirmDialog.Ask(owner, "PINNED SNIPPETS",
                    $"Include your {pinned} pinned clipboard snippet(s)? In the backup file they are plain readable text, not encrypted like the clipboard history. Leave them out if they hold anything private.",
                    "Include", destructive: true, cancelText: "Leave out");

            var d = new SaveFileDialog
            {
                FileName = $"EasyStart-settings-{DateTime.Now:yyyy-MM-dd}{BackupService.Extension}",
                Filter = $"Settings backup|*{BackupService.Extension}",
                DefaultExt = BackupService.Extension,
            };
            if (d.ShowDialog(owner) != true) return;
            File.WriteAllText(d.FileName, BackupService.Serialize(Current(include)));
            Log.Info($"Settings exported to {d.FileName} (pinned snippets: {include})");
            ConfirmDialog.Info(owner, "EXPORTED", $"Saved EasyStart and Files settings, pins, notes and shortcuts{(include ? " and pinned snippets" : "")} to\n{d.FileName}");
        }
        catch (Exception ex)
        {
            Log.Error("Settings export failed", ex);
            ConfirmDialog.Info(owner, "EXPORT FAILED", ex.Message);
        }
    }

    /// <summary>Returns true if settings were imported (the caller should drop any stale copy it holds).</summary>
    public static bool Import(Window? owner)
    {
        var d = new OpenFileDialog { Filter = $"Settings backup|*{BackupService.Extension};*{BackupService.OldExtension};*.json|All files|*.*" };
        if (d.ShowDialog(owner) != true) return false;

        BackupFile incoming;
        try { incoming = BackupService.Parse(File.ReadAllText(d.FileName)); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ConfirmDialog.Info(owner, "CAN'T IMPORT", ex.Message);
            return false;
        }

        if (incoming.EasyFile != null && (FilesLauncher.IsOpen || Process.GetProcessesByName("EasyFile").Length > 0))
        {
            ConfirmDialog.Info(owner, "CLOSE FILES FIRST", "The backup includes Files settings. Close the Files window (and EasyFile.exe, tray > Exit, if it runs), then import again; otherwise Files would overwrite them when it closes.");
            return false;
        }

        var current = Current(includeClips: true);
        try { BackupService.EnsureFilesPartBackedUp(current, BackupService.FilesConfigPath); }
        catch (InvalidDataException ex)
        {
            ConfirmDialog.Info(owner, "CAN'T IMPORT", ex.Message);
            return false;
        }
        var changes = BackupService.Describe(incoming, current);
        if (changes.Count == 0)
        {
            ConfirmDialog.Info(owner, "NOTHING TO CHANGE", "The backup matches your current settings.");
            return false;
        }

        string from = incoming.Version == 0
            ? "a plain config.json"
            : $"a backup made {incoming.Created:d MMM yyyy HH:mm} by EasyStart {incoming.AppVersion}";
        string message = $"Importing {Path.GetFileName(d.FileName)} ({from}) will change:\n\n• " + string.Join("\n• ", changes) +
            "\n\nYour current settings are saved to the backups folder first. Start at login and text expansion on/off (with its \"Never expand in\" list) stay as they are on this PC.";
        if (!ConfirmDialog.Ask(owner, "IMPORT SETTINGS", message, "Import", destructive: true, width: 560)) return false;

        try
        {
            // The safety copy leaves out pinned snippets: import only adds them, so nothing is lost.
            string safety = BackupService.Apply(incoming, Current(includeClips: false),
                text => { if (App.Current.Menu is { } m) m.ReplaceNotes(text); else File.WriteAllText(ConfigService.NotesPath, text); },
                ClipboardService.AddPinned);
            CommandService.ReloadBindings();
            App.Current.ApplySettings();
            ConfirmDialog.Info(owner, "IMPORTED", $"Settings imported. Your previous settings are in\n{safety}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Settings import failed", ex);
            ConfirmDialog.Info(owner, "IMPORT FAILED", ex.Message + "\n\nYour previous settings are in " + BackupService.BackupDir);
            return true; // something may already have changed
        }
    }

    /// <summary>Settings only (no pins, profiles, macros or other data) to a .json file.</summary>
    public static void ExportSettings(Window? owner)
    {
        var d = new SaveFileDialog { Filter = "EasyStart settings|*.json", DefaultExt = ".json", FileName = $"EasyStart-settings-{DateTime.Now:yyyy-MM-dd}.json" };
        if (d.ShowDialog(owner) != true) return;
        try
        {
            var o = SettingsExport.Build(ConfigService.Current, AppVersion, DateTime.Now);
            File.WriteAllText(d.FileName, o.ToJsonString(ConfigService.Json));
            Log.Info($"Settings (only) exported to {d.FileName}");
            ConfirmDialog.Info(owner, "EXPORTED", $"Saved EasyStart's settings (no pins, profiles, macros or other data) to\n{d.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings export failed", ex);
            ConfirmDialog.Info(owner, "EXPORT FAILED", ex.Message);
        }
    }

    /// <summary>Imports a settings .json made by <see cref="ExportSettings"/>. Returns true if settings were changed.</summary>
    public static bool ImportSettings(Window? owner)
    {
        var d = new OpenFileDialog { Filter = "EasyStart settings|*.json|All files|*.*" };
        if (d.ShowDialog(owner) != true) return false;

        AppConfig incoming;
        List<string> changes;
        try { (incoming, changes) = SettingsExport.Read(File.ReadAllText(d.FileName), ConfigService.Current); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ConfirmDialog.Info(owner, "CAN'T IMPORT", ex.Message);
            return false;
        }
        if (changes.Count == 0)
        {
            ConfirmDialog.Info(owner, "NOTHING TO CHANGE", "The file matches your current settings.");
            return false;
        }
        string list = string.Join("\n• ", changes.Take(20)) + (changes.Count > 20 ? $"\n• and {changes.Count - 20} more" : "");
        if (!ConfirmDialog.Ask(owner, "IMPORT SETTINGS",
                $"Importing {Path.GetFileName(d.FileName)} will change:\n\n• {list}\n\nPins, profiles, macros, aliases and history stay as they are; " +
                "per-profile settings change in the active profile. Your current settings are saved to the backups folder first.",
                "Import", destructive: true, width: 560))
            return false;
        try
        {
            string safety = SettingsExport.Apply(incoming, BackupService.BackupDir);
            CommandService.ReloadBindings();
            App.Current.ApplySettings();
            ConfirmDialog.Info(owner, "IMPORTED", $"Settings imported. Your previous settings are in\n{safety}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EasyApp.Common.SettingsSaveException)
        {
            Log.Error("Settings import failed", ex);
            ConfirmDialog.Info(owner, "IMPORT FAILED", ex.Message + "\n\nYour previous settings are in " + BackupService.BackupDir);
            return true; // something may already have changed
        }
    }
}
