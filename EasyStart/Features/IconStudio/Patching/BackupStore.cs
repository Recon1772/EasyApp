using System.IO;
using System.Text.Json;
using EasyStart.IconStudio.Models;

namespace EasyStart.IconStudio.Patching;

public sealed class BackupStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string BaseDataDirectory { get; }
    public string PatchedIconsDirectory { get; }
    public string BackupFilePath { get; }

    public List<PatchBackupEntry> Entries { get; private set; } = new();

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Icon Studio's data folder inside EasyStart: %LOCALAPPDATA%\EasyStart\IconStudio.</summary>
    public static string DefaultDataDirectory => Path.Combine(LocalAppData, "EasyStart", "IconStudio");

    /// <summary>The old standalone Win11IconStudio data folder. Icons patched before the merge still live here.</summary>
    public static string LegacyDataDirectory => Path.Combine(LocalAppData, "Win11IconStudio");

    /// <summary>
    /// The data folder from before the rename (NothingStart → EasyStart). Icons patched before it still use the .ico
    /// files in its PatchedIcons folder; the backup list moves out of it once (<see cref="RenameMigration"/>).
    /// </summary>
    public static string PreviousDataDirectory => Path.Combine(LocalAppData, "NothingStart", "IconStudio");

    public const string MigratedMarker = "backups.json.migrated-to-EasyStart";

    public BackupStore(string? customDataDir = null)
    {
        if (customDataDir == null)
        {
            RenameMigration.Run(PreviousDataDirectory, DefaultDataDirectory);
            MigrateLegacy(LegacyDataDirectory, DefaultDataDirectory);
        }
        BaseDataDirectory = customDataDir ?? DefaultDataDirectory;

        PatchedIconsDirectory = Path.Combine(BaseDataDirectory, "PatchedIcons");
        BackupFilePath = Path.Combine(BaseDataDirectory, "backups.json");

        Directory.CreateDirectory(BaseDataDirectory);
        Directory.CreateDirectory(PatchedIconsDirectory);
        Load();
    }

    /// <summary>
    /// First run after the merge: move the backup history from the standalone app into EasyStart's
    /// folder. The .ico files stay where they are, because live patches (desktop.ini, registry,
    /// shortcuts) point at them by full path; a note in the old folder says not to delete it.
    /// Returns true if something was migrated.
    /// </summary>
    public static bool MigrateLegacy(string legacyDir, string newDir)
    {
        try
        {
            string legacyBackups = Path.Combine(legacyDir, "backups.json");
            string newBackups = Path.Combine(newDir, "backups.json");
            if (!File.Exists(legacyBackups) || File.Exists(newBackups)) return false;

            Directory.CreateDirectory(newDir);
            File.Copy(legacyBackups, newBackups);
            File.Move(legacyBackups, Path.Combine(legacyDir, MigratedMarker), overwrite: true);
            File.WriteAllText(Path.Combine(legacyDir, "README - used by EasyStart.txt"),
                "Win11 Icon Studio is now part of EasyStart (Icon Studio).\r\n" +
                "Icons you patched before the merge still use the .ico files in PatchedIcons here,\r\n" +
                "so do not delete this folder while those patches are active.\r\n" +
                $"The backup history moved to {newDir}.\r\n" +
                "Reverting those patches in Icon Studio, or uninstalling EasyStart, cleans this up.\r\n");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never block Icon Studio from opening. The old backups.json is only renamed after the copy
            // succeeded, so no history is lost; if the copy is missing the move is retried next time.
            IconStudioLog.Error($"Moving Icon Studio's backup list from {legacyDir} to {newDir} failed", ex);
            return false;
        }
    }

    /// <summary>The previous good version of backups.json, kept by every save (P2).</summary>
    public string BakFilePath => BackupFilePath + ".bak";

    /// <summary>What went wrong while loading, for the user; null when backups.json was fine.</summary>
    public string? LoadProblem { get; private set; }

    /// <summary>
    /// True while saving is refused: no readable copy was found and the user has not acknowledged it yet,
    /// or the damaged file could not be moved aside (then for the whole session, so it is never overwritten).
    /// </summary>
    public bool IsBlocked => _awaitingAcknowledge || _damagedFileInPlace;

    private bool _awaitingAcknowledge;
    private bool _damagedFileInPlace;

    /// <summary>The user has read <see cref="LoadProblem"/>; new patches may start a fresh history.</summary>
    public void AcknowledgeLoadProblem() => _awaitingAcknowledge = false;

    public void Load()
    {
        LoadProblem = null;
        _awaitingAcknowledge = false;
        _damagedFileInPlace = false;

        if (!File.Exists(BackupFilePath))
        {
            // Normally only the first run. backups.json missing next to a .bak means it was lost; use the copy.
            if (File.Exists(BakFilePath) && TryRead(BakFilePath, out var fromBak, out _))
            {
                Entries = fromBak;
                LoadProblem = $"Icon Studio's backup list ({BackupFilePath}) was missing, so its previous copy " +
                              "(backups.json.bak) was loaded. Patches made after that copy was saved may be missing from Backups.";
                WriteBackRecovered();
            }
            else
            {
                Entries = new();
            }
            return;
        }

        if (TryRead(BackupFilePath, out var entries, out string error))
        {
            Entries = entries;
            return;
        }

        // P1: never start empty over a damaged file. Move it aside so no save can overwrite it.
        string? keptAs = MoveAside(BackupFilePath, "backups.corrupt");
        if (keptAs == null)
        {
            Entries = new();
            _damagedFileInPlace = true;
            LoadProblem = $"Icon Studio's backup list ({BackupFilePath}) could not be read ({error}) and could not be moved aside. " +
                          "Icon Studio will not patch anything in this session, so the file is not overwritten. " +
                          "Close Icon Studio and EasyStart, then copy that file somewhere safe before trying again.";
            return;
        }

        if (File.Exists(BakFilePath) && TryRead(BakFilePath, out var fromCopy, out _))
        {
            Entries = fromCopy;
            LoadProblem = $"Icon Studio's backup list could not be read ({error}). It was kept as {keptAs}, and the previous copy " +
                          "(backups.json.bak) was loaded instead. Patches made after that copy was saved may be missing from Backups.";
            WriteBackRecovered();
            return;
        }

        // The copy is unusable too: move it aside as well, or the next save would replace it.
        string? bakKeptAs = File.Exists(BakFilePath) ? MoveAside(BakFilePath, "backups.bak.corrupt") : null;
        Entries = new();
        _awaitingAcknowledge = true;
        _damagedFileInPlace = File.Exists(BakFilePath) && bakKeptAs == null;
        LoadProblem = $"Icon Studio's backup list could not be read ({error}), and there is no usable previous copy. " +
                      $"The damaged file was kept as {keptAs}" + (bakKeptAs != null ? $" and its copy as {bakKeptAs}" : "") + ". " +
                      "Icons patched before cannot be restored from Icon Studio until that file is repaired. " +
                      "New patches are blocked until you press OK; after that, Backups starts a new list.";
    }

    /// <summary>Puts the list loaded from the .bak back as backups.json, so the next start loads it normally.</summary>
    private void WriteBackRecovered()
    {
        try
        {
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The list is in memory and the .bak is untouched; the next successful save writes backups.json.
            LoadProblem += $" (Writing it back as backups.json failed: {ex.Message})";
        }
    }

    private static bool TryRead(string path, out List<PatchBackupEntry> entries, out string error)
    {
        try
        {
            var read = JsonSerializer.Deserialize<List<PatchBackupEntry>>(File.ReadAllText(path), JsonOptions);
            entries = read ?? new();
            error = read == null ? "the file is empty" : "";
            return read != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            entries = new();
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Renames a damaged file to &lt;prefix&gt;-&lt;date&gt;.json in the same folder; null if that failed.</summary>
    private string? MoveAside(string path, string prefix)
    {
        string target = Path.Combine(BaseDataDirectory, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        try
        {
            File.Move(path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// P2: writes a temp file, flushes it to disk, then swaps it in with File.Replace, which keeps the
    /// previous version as backups.json.bak. A crash leaves either the old or the new list, never half of one.
    /// </summary>
    public void Save()
    {
        if (IsBlocked)
            throw new InvalidOperationException("Icon Studio's backup list could not be read, so nothing is changed until that is resolved. " + LoadProblem);

        Directory.CreateDirectory(BaseDataDirectory);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(Entries, JsonOptions);
        string temp = BackupFilePath + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(json);
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(BackupFilePath))
            File.Replace(temp, BackupFilePath, BakFilePath, ignoreMetadataErrors: true);
        else
            File.Move(temp, BackupFilePath);
    }

    /// <summary>A deep copy of the entries, to put back with <see cref="RevertTo"/> if a patch fails.</summary>
    public List<PatchBackupEntry> Snapshot()
        => JsonSerializer.Deserialize<List<PatchBackupEntry>>(JsonSerializer.SerializeToUtf8Bytes(Entries, JsonOptions), JsonOptions)!;

    public void RevertTo(List<PatchBackupEntry> snapshot)
    {
        Entries = snapshot;
        Save();
    }

    public PatchBackupEntry? FindActiveBackup(PatchTargetType type, string targetKey)
        => Entries.FirstOrDefault(e =>
            e.TargetType == type &&
            (string.Equals(e.TargetKey, targetKey, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(e.SourceShortcutPath, targetKey, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Adds or updates the entry and saves. If the save fails, the list in memory is left as it was.</summary>
    public void UpsertPreservingOriginal(PatchBackupEntry newEntry)
    {
        var before = Snapshot();
        var existing = FindActiveBackup(newEntry.TargetType, newEntry.TargetKey);
        if (existing != null)
        {
            // Keep the *original* pre-patch state from the very first time we patched this target!
            existing.TimestampUtc = DateTime.UtcNow;
            existing.ActionGroupId = newEntry.ActionGroupId;
            existing.ActionLabel = newEntry.ActionLabel;
            existing.IconId = newEntry.IconId;
            existing.PackStyleName = newEntry.PackStyleName;
            existing.AppliedIconPath = newEntry.AppliedIconPath;
            existing.AppliedIconRef = newEntry.AppliedIconRef;
            existing.Look = newEntry.Look;
            existing.CustomImagePath = newEntry.CustomImagePath;
            existing.TintCustomImage = newEntry.TintCustomImage;
            existing.RawIconSourcePath = newEntry.RawIconSourcePath;
            existing.LocalPortableIconPath = newEntry.LocalPortableIconPath;
            existing.SourceShortcutPath ??= newEntry.SourceShortcutPath;
            Entries.Remove(existing);
            Entries.Insert(0, existing);
        }
        else
        {
            Entries.Insert(0, newEntry);
        }

        try
        {
            Save();
        }
        catch
        {
            Entries = before;
            throw;
        }
    }

    /// <summary>Replaces the entry with the same Id and saves; if the save fails, the list in memory is left as it was.</summary>
    public void Replace(PatchBackupEntry entry)
    {
        var before = Snapshot();
        int i = Entries.FindIndex(e => e.Id == entry.Id);
        if (i < 0) throw new InvalidOperationException($"'{entry.TargetDisplayName}' is no longer in the backup list.");
        Entries[i] = entry;
        try
        {
            Save();
        }
        catch
        {
            Entries = before;
            throw;
        }
    }

    public void Remove(PatchBackupEntry entry)
    {
        Entries.RemoveAll(e => e.Id == entry.Id);
        Save();
    }
}
