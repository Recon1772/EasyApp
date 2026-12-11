using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Rendering;

namespace EasyStart.IconStudio.Patching;

/// <param name="NeedsAdmin">The change failed only because it needs administrator rights;
/// Icon Studio can then offer to do just this change through an elevated helper.</param>
public sealed record PatchResult(bool Success, string Message, string? AppliedIcoPath = null, bool NeedsAdmin = false);

/// <summary>One backup entry and what happened when it was restored.</summary>
public sealed record RestoreOutcome(PatchBackupEntry Entry, PatchResult Result);

/// <summary>An existing Windows icon used as-is: an .ico file, or an icon inside an .exe/.dll.</summary>
public sealed record RawIconSource(string Path, int Index);

public sealed class IconPatchService
{
    public BackupStore Backups { get; }

    public IconPatchService(BackupStore? store = null)
    {
        Backups = store ?? new BackupStore();
    }

    /// <summary>How long a change waits for another one (another window, the uninstaller) to finish.</summary>
    public TimeSpan LockWait { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Takes the patch lock; null (with <paramref name="busy"/> set) if something else is changing icons. The
    /// outermost hold reloads backups.json, so this process never saves over what another one wrote.
    /// </summary>
    private PatcherLock? EnterLock(out PatchResult busy)
    {
        busy = new PatchResult(false, PatcherLock.BusyMessage);
        var held = PatcherLock.TryEnter(Backups.BaseDataDirectory, LockWait);
        if (held is { IsOutermost: true }) Backups.Load();
        return held;
    }

    /// <summary>The same entry as now in backups.json (another process may have changed or restored it).</summary>
    private PatchBackupEntry? Current(PatchBackupEntry entry) => Backups.Entries.FirstOrDefault(e => e.Id == entry.Id);

    // ==================== BATCHES (all or nothing) ====================

    /// <summary>What a running batch has changed, so it can be undone as a whole.</summary>
    private sealed class Batch
    {
        public readonly List<(PatchBackupEntry Entry, Stack<Action> Undo, string? Ico)> Applied = new();
        public readonly List<(string Bucket, string Key, string Keep)> Cleanups = new();
    }

    private Batch? _batch;

    /// <summary>
    /// Patches every item as one action (one action group). If any item fails, every item already patched is put
    /// back exactly as it was before the batch, and the backup list too. A journal on disk marks the batch as
    /// running, so a crash halfway is found at the next start (<see cref="FindUnfinishedBatch"/>).
    /// </summary>
    public PatchResult RunBatch<T>(string label, IReadOnlyList<T> items, Func<T, string, PatchResult> patch)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        if (_batch != null) throw new InvalidOperationException("A batch is already running.");

        string groupId = Guid.NewGuid().ToString("N");
        var before = Backups.Snapshot();
        var journal = new BatchJournal
        {
            GroupId = groupId,
            Label = label,
            PatchedBefore = before.Select(e => BatchJournal.Key(e.TargetType, e.TargetKey)).ToList()
        };
        try
        {
            journal.Save(Backups.BaseDataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PatchResult(false, $"Nothing was changed: the batch could not be started ({ex.Message}).");
        }

        var batch = _batch = new Batch();
        bool done = false;
        try
        {
            foreach (var item in items)
            {
                var result = patch(item, groupId);
                if (!result.Success) return RollBack(batch, before, result.Message);
            }
            done = true;
        }
        finally
        {
            _batch = null;
            if (!done && batch.Applied.Count > 0 && Backups.Entries.Any(e => e.ActionGroupId == groupId))
            {
                // Only reached when a patch threw instead of returning a result: still never leave half a batch.
                RollBack(batch, before, "the batch stopped unexpectedly.");
            }
            BatchJournal.Delete(Backups.BaseDataDirectory);
        }

        foreach (var (bucket, key, keep) in batch.Cleanups) DeleteOlderStoredIcons(bucket, key, keep);
        return new PatchResult(true, $"{label}: patched all {items.Count}.");
    }

    /// <summary>Undoes every item of a failed batch in reverse order and puts the backup list back.</summary>
    private PatchResult RollBack(Batch batch, List<PatchBackupEntry> before, string why)
    {
        var stillLive = new List<PatchBackupEntry>();
        for (int i = batch.Applied.Count - 1; i >= 0; i--)
        {
            var (entry, undo, ico) = batch.Applied[i];
            try
            {
                while (undo.Count > 0) undo.Pop()();
                DeleteIfInIconStore(ico);
            }
            catch (Exception ex)
            {
                IconStudioLog.Error($"Undoing batch item {entry.TargetKey} failed", ex);
                var live = Backups.FindActiveBackup(entry.TargetType, entry.TargetKey);
                if (live != null) stillLive.Add(live);
            }
        }
        batch.Applied.Clear();

        // The list as before the batch, plus the entries of items that could not be put back (Restore undoes them).
        var list = before.Where(b => !stillLive.Any(l => l.TargetType == b.TargetType &&
                                                          string.Equals(l.TargetKey, b.TargetKey, StringComparison.OrdinalIgnoreCase)))
                         .ToList();
        list.InsertRange(0, stillLive);
        Backups.RevertTo(list);

        string message = $"Stopped: {why} Nothing from this batch was kept; everything it had changed was put back.";
        if (stillLive.Count > 0)
            message = $"Stopped: {why} {stillLive.Count} item(s) could not be put back and are listed in Backups, where Restore undoes them " +
                      $"(details in {IconStudioLog.LogPath}). The rest of the batch was put back.";
        return new PatchResult(false, message);
    }

    /// <summary>A batch journal left by a process that ended halfway; null when there is none or a batch is running.</summary>
    public BatchJournal? FindUnfinishedBatch()
    {
        // A zero wait: if anything holds the lock, the batch may still be running.
        var saved = LockWait;
        LockWait = TimeSpan.Zero;
        try
        {
            using var held = EnterLock(out _);
            if (held == null) return null;
            var journal = BatchJournal.Load(Backups.BaseDataDirectory);
            if (journal == null) return null;
            if (!Backups.Entries.Any(e => e.ActionGroupId == journal.GroupId))
            {
                BatchJournal.Delete(Backups.BaseDataDirectory); // nothing of it was applied
                return null;
            }
            return journal;
        }
        finally
        {
            LockWait = saved;
        }
    }

    /// <summary>
    /// Undoes what an unfinished batch patched for the first time. Items that were already patched before the batch
    /// keep the batch's icon (their backup still holds the original Windows icon).
    /// </summary>
    public List<RestoreOutcome> UndoUnfinishedBatch(BatchJournal journal)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return new();
        var outcomes = Backups.Entries
            .Where(e => e.ActionGroupId == journal.GroupId && !journal.PatchedBefore.Contains(BatchJournal.Key(e.TargetType, e.TargetKey)))
            .ToList()
            .Select(e => new RestoreOutcome(e, RestoreEntry(e)))
            .ToList();
        if (outcomes.All(o => o.Result.Success)) BatchJournal.Delete(Backups.BaseDataDirectory);
        return outcomes;
    }

    /// <summary>Keeps what an unfinished batch did (it stays in Backups as one action) and forgets the journal.</summary>
    public void KeepUnfinishedBatch() => BatchJournal.Delete(Backups.BaseDataDirectory);

    /// <summary>True when patching this folder needs administrator rights (checked before a batch starts).</summary>
    public static bool FolderNeedsAdmin(string folderPath)
    {
        try
        {
            using (File.Create(Path.Combine(folderPath, $".easystart-write-check-{Guid.NewGuid():N}.tmp"), 1, FileOptions.DeleteOnClose)) { }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            return false; // missing, in use, ...: the patch itself reports it
        }
    }

    /// <summary>True when patching this shortcut needs administrator rights (protected and not mirrored to the user's Start menu).</summary>
    public static bool ShortcutNeedsAdmin(string shortcutPath)
    {
        try
        {
            using (File.Open(shortcutPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) { }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return GetUserStartMenuMirrorPath(shortcutPath) == null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // ==================== DISCOVERY ====================

    public List<FolderTargetItem> GetStandardUserFolders()
    {
        var specs = new (string Name, Environment.SpecialFolder Folder, string IconId)[]
        {
            ("Desktop", Environment.SpecialFolder.DesktopDirectory, "folder_desktop"),
            ("Documents", Environment.SpecialFolder.MyDocuments, "folder_documents"),
            ("Downloads", Environment.SpecialFolder.UserProfile, "folder_downloads"),
            ("Pictures", Environment.SpecialFolder.MyPictures, "folder_pictures"),
            ("Music", Environment.SpecialFolder.MyMusic, "folder_music"),
            ("Videos", Environment.SpecialFolder.MyVideos, "folder_videos"),
        };

        var result = new List<FolderTargetItem>();
        foreach (var (name, folder, iconId) in specs)
        {
            string path = name == "Downloads"
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                : Environment.GetFolderPath(folder);

            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
            path = NormalizeFolderPath(path);

            result.Add(new FolderTargetItem
            {
                Name = name,
                Path = path,
                SuggestedIconId = iconId,
                IsPatched = Backups.FindActiveBackup(PatchTargetType.Folder, path) != null,
                CurrentIcon = ShellInterop.ExtractIconFromPath(path, isDirectory: true)
            });
        }
        return result;
    }

    public List<DesktopTargetItem> GetDesktopSystemIcons()
    {
        var specs = new (string Name, string Clsid, string ValueName, string IconId, string FallbackRes)[]
        {
            ("This PC", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "", "desktop_thispc", @"%SystemRoot%\System32\imageres.dll,-109"),
            ("Recycle Bin (Empty)", "{645FF040-5081-101B-9F08-00AA002F954E}", "empty", "desktop_recycle_empty", @"%SystemRoot%\System32\imageres.dll,-55"),
            ("Recycle Bin (Full)", "{645FF040-5081-101B-9F08-00AA002F954E}", "full", "desktop_recycle_full", @"%SystemRoot%\System32\imageres.dll,-54"),
            ("User Files", "{59031A47-3F72-44A7-89C5-5595FE6B30EE}", "", "desktop_user", @"%SystemRoot%\System32\imageres.dll,-123"),
            ("Network", "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "", "desktop_network", @"%SystemRoot%\System32\imageres.dll,-25"),
            ("Control Panel", "{5399E694-6CE5-4D6C-8FCE-1D8870FDFA75}", "", "desktop_control", @"%SystemRoot%\System32\imageres.dll,-27"),
        };

        var list = new List<DesktopTargetItem>();
        foreach (var (name, clsid, valName, iconId, fallbackRes) in specs)
        {
            string? currentLoc = ReadDesktopIconLocation(clsid, valName);
            bool visible = IsDesktopIconVisible(clsid);
            string targetKey = $"{clsid}|{valName}";

            list.Add(new DesktopTargetItem
            {
                Name = name,
                Clsid = clsid,
                RegistryValueName = valName,
                SuggestedIconId = iconId,
                CurrentIconLocation = currentLoc ?? "(Windows Default)",
                IsVisibleOnDesktop = visible,
                IsPatched = Backups.FindActiveBackup(PatchTargetType.DesktopIcon, targetKey) != null,
                CurrentIcon = ShellInterop.ExtractIconFromResourceString(currentLoc ?? fallbackRes)
            });
        }
        return list;
    }

    public List<FileExtensionTargetItem> GetCommonFileExtensions(IEnumerable<string>? extraExtensions = null)
    {
        var defaults = new (string Ext, string Desc, string IconId)[]
        {
            (".txt", "Plain Text", "file_text"),
            (".md", "Markdown Document", "file_text"),
            (".json", "JSON Data", "file_json"),
            (".yaml", "YAML Config", "file_json"),
            (".py", "Python Script", "file_code"),
            (".cs", "C# Source", "file_code"),
            (".js", "JavaScript", "file_code"),
            (".ts", "TypeScript", "file_code"),
            (".html", "HTML Webpage", "file_code"),
            (".pdf", "PDF Document", "file_pdf"),
            (".docx", "Word Document", "file_pdf"),
            (".xlsx", "Excel Spreadsheet", "file_sheet"),
            (".csv", "CSV Table", "file_sheet"),
            (".png", "PNG Image", "file_image"),
            (".jpg", "JPEG Image", "file_image"),
            (".svg", "SVG Vector", "file_image"),
            (".mp3", "MP3 Audio", "file_audio"),
            (".wav", "WAV Audio", "file_audio"),
            (".mp4", "MP4 Video", "file_video"),
            (".mkv", "MKV Video", "file_video"),
            (".zip", "ZIP Archive", "file_archive"),
            (".7z", "7-Zip Archive", "file_archive"),
            (".rar", "RAR Archive", "file_archive"),
            (".bat", "Batch Script", "file_exe"),
            (".ttf", "TrueType Font", "file_font"),
        };

        var items = new List<FileExtensionTargetItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (ext, desc, iconId) in defaults)
        {
            seen.Add(ext);
            items.Add(BuildFileExtItem(ext, desc, iconId));
        }

        if (extraExtensions != null)
        {
            foreach (var raw in extraExtensions)
            {
                string ext = NormalizeExtension(raw);
                if (string.IsNullOrEmpty(ext) || !seen.Add(ext)) continue;
                items.Add(BuildFileExtItem(ext, "Custom Extension", "file_generic"));
            }
        }

        return items;
    }

    public FileExtensionTargetItem BuildFileExtItem(string rawExt, string description, string suggestedIconId)
    {
        string ext = NormalizeExtension(rawExt);
        string progId = ResolveProgId(ext);
        string iconLoc = ReadProgIdDefaultIcon(progId);
        return new FileExtensionTargetItem
        {
            Extension = ext,
            Description = description,
            SuggestedIconId = suggestedIconId,
            ResolvedProgId = progId,
            CurrentIconLocation = string.IsNullOrEmpty(iconLoc) ? "(Default / App-Managed)" : iconLoc,
            IsPatched = Backups.FindActiveBackup(PatchTargetType.FileExtension, ext) != null,
            CurrentIcon = ShellInterop.ExtractIconFromPath($"dummy{ext}", isDirectory: false, useAttributes: true)
        };
    }

    public List<DriveTargetItem> GetDrives()
    {
        var list = new List<DriveTargetItem>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
            string letter = drive.Name.Substring(0, 1).ToUpperInvariant();

            string volumeLabel = "";
            try { if (drive.IsReady) volumeLabel = drive.VolumeLabel; } catch { }
            string type = drive.DriveType == DriveType.Fixed ? "Local Disk" : drive.DriveType.ToString();
            string label = string.IsNullOrWhiteSpace(volumeLabel) ? $"{letter}:  {type}" : $"{letter}:  {volumeLabel}  ({type})";

            using var key = Registry.CurrentUser.OpenSubKey(DriveIconSubKey(letter));
            string? loc = key?.GetValue("")?.ToString();

            list.Add(new DriveTargetItem
            {
                Letter = letter,
                Label = label,
                CurrentIconLocation = string.IsNullOrWhiteSpace(loc) ? "(Windows Default)" : loc,
                IsPatched = Backups.FindActiveBackup(PatchTargetType.Drive, letter) != null,
                CurrentIcon = ShellInterop.ExtractIconFromPath(drive.Name, isDirectory: true)
            });
        }
        return list;
    }

    public List<AppShortcutTargetItem> DiscoverAppShortcuts()
    {
        var roots = new (string Group, string Dir, bool RequiresAdmin)[]
        {
            ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), false),
            ("Public Desktop", Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), true),
            ("Taskbar", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), false),
            ("Start Menu", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Start Menu\Programs"), false),
            ("All Users Start Menu", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\Windows\Start Menu\Programs"), true),
        };

        var results = new List<AppShortcutTargetItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (group, dir, reqAdmin) in roots)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            // IgnoreInaccessible: a locked subfolder must not abort the whole (lazy) scan.
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*", options)
                    .Where(IsShortcutFile)
                    .ToList();
            }
            catch
            {
                continue;
            }

            foreach (string lnk in files)
            {
                if (!seenPaths.Add(lnk)) continue;
                string name = Path.GetFileNameWithoutExtension(lnk);
                if (name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;

                string target = "";
                string iconLoc = "";
                try
                {
                    var info = ReadAnyShortcut(lnk);
                    target = info.TargetPath;
                    iconLoc = string.IsNullOrWhiteSpace(info.IconPath)
                        ? info.TargetPath
                        : $"{info.IconPath},{info.IconIndex}";
                }
                catch { }

                results.Add(new AppShortcutTargetItem
                {
                    Name = name,
                    ShortcutPath = lnk,
                    LocationGroup = group,
                    TargetExePath = target,
                    CurrentIconLocation = string.IsNullOrWhiteSpace(iconLoc) ? "(Inherited)" : iconLoc,
                    SuggestedIconId = IconCatalog.SuggestIconForAppName(name),
                    RequiresElevation = reqAdmin && !HasWritePermission(lnk),
                    IsPatched = Backups.FindActiveBackup(PatchTargetType.AppShortcut, lnk) != null,
                    CurrentIcon = ShellInterop.ExtractIconFromPath(lnk)
                });
            }
        }

        return results
            .OrderBy(a => a.LocationGroup switch
            {
                "Desktop" => 0,
                "Public Desktop" => 1,
                "Taskbar" => 2,
                "Start Menu" => 3,
                _ => 4
            })
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ==================== PATCHING ====================

    public PatchResult PatchFolder(
        string folderPath,
        IconDefinition icon,
        IconLookOptions look,
        bool portableInsideFolder = false,
        ImageSource? customImage = null,
        bool tintCustomImage = false,
        string? actionGroupId = null,
        string? actionLabel = null,
        RawIconSource? raw = null)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        try
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return new PatchResult(false, $"Folder not found: {folderPath}");

            folderPath = NormalizeFolderPath(folderPath);

            // Read everything the patch will change before anything is touched.
            string desktopIniPath = Path.Combine(folderPath, "desktop.ini");
            bool hadIni = File.Exists(desktopIniPath);
            byte[]? origIniBytes = hadIni ? File.ReadAllBytes(desktopIniPath) : null;
            FileAttributes origIniAttrs = hadIni ? File.GetAttributes(desktopIniPath) : FileAttributes.Normal;
            string existingIniContent = hadIni ? File.ReadAllText(desktopIniPath) : string.Empty;
            int origAttrs = (int)new DirectoryInfo(folderPath).Attributes;

            string portablePath = Path.Combine(folderPath, ".win11icon.ico");
            bool hadPortable = File.Exists(portablePath);
            byte[]? origPortableBytes = hadPortable ? File.ReadAllBytes(portablePath) : null;
            FileAttributes origPortableAttrs = hadPortable ? File.GetAttributes(portablePath) : FileAttributes.Normal;

            var (icoPath, iconIndex) = ResolveIcon("folders", folderPath, icon, look, customImage, tintCustomImage, raw);
            // Portable mode only applies to .ico files we own; an .exe/.dll icon is referenced in place.
            bool portable = portableInsideFolder && IsInIconStore(icoPath);
            string targetIconRef = portable ? ".win11icon.ico,0" : $"{icoPath},{iconIndex}";

            string folderName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var entry = new PatchBackupEntry
            {
                ActionGroupId = actionGroupId ?? Guid.NewGuid().ToString("N"),
                ActionLabel = actionLabel ?? $"Patch Folder '{folderName}'",
                TargetType = PatchTargetType.Folder,
                TargetKey = folderPath,
                TargetDisplayName = folderName,
                IconId = icon.Id,
                PackStyleName = look.PresetName,
                AppliedIconPath = icoPath,
                AppliedIconRef = targetIconRef,
                HadDesktopIni = hadIni,
                OriginalDesktopIniBase64 = origIniBytes != null ? Convert.ToBase64String(origIniBytes) : null,
                OriginalDesktopIniAttributes = hadIni ? (int)origIniAttrs : null,
                OriginalFolderAttributes = origAttrs,
                LocalPortableIconPath = portable ? portablePath : null
            };
            RecordIconSource(entry, look, customImage, tintCustomImage, raw);

            ApplyWithBackup(entry, icoPath, undo =>
            {
                if (portable || hadPortable)
                {
                    if (hadPortable) File.SetAttributes(portablePath, FileAttributes.Normal);
                    undo.Push(() =>
                    {
                        if (File.Exists(portablePath)) File.SetAttributes(portablePath, FileAttributes.Normal);
                        if (origPortableBytes != null)
                        {
                            InUse.Retry(portablePath, () => File.WriteAllBytes(portablePath, origPortableBytes));
                            File.SetAttributes(portablePath, origPortableAttrs);
                        }
                        else if (File.Exists(portablePath))
                        {
                            File.Delete(portablePath);
                        }
                    });
                    if (portable)
                    {
                        InUse.Retry(portablePath, () => File.Copy(icoPath, portablePath, overwrite: true));
                        File.SetAttributes(portablePath, FileAttributes.Hidden | FileAttributes.System);
                    }
                    else
                    {
                        File.Delete(portablePath); // left over from an earlier portable patch
                    }
                }

                if (hadIni) File.SetAttributes(desktopIniPath, FileAttributes.Normal);
                undo.Push(() =>
                {
                    if (File.Exists(desktopIniPath)) File.SetAttributes(desktopIniPath, FileAttributes.Normal);
                    if (origIniBytes != null)
                    {
                        // The write may never have happened (file in use): then only the attributes go back.
                        if (!File.ReadAllBytes(desktopIniPath).AsSpan().SequenceEqual(origIniBytes))
                            InUse.Retry(desktopIniPath, () => File.WriteAllBytes(desktopIniPath, origIniBytes));
                        File.SetAttributes(desktopIniPath, origIniAttrs);
                    }
                    else if (File.Exists(desktopIniPath))
                    {
                        File.Delete(desktopIniPath);
                    }
                });
                InUse.Retry(desktopIniPath, () => File.WriteAllText(desktopIniPath, UpsertDesktopIniIconResource(existingIniContent, targetIconRef), Encoding.Unicode));
                File.SetAttributes(desktopIniPath, FileAttributes.Hidden | FileAttributes.System);

                var folderInfo = new DirectoryInfo(folderPath);
                folderInfo.Attributes |= FileAttributes.ReadOnly;
                undo.Push(() => new DirectoryInfo(folderPath).Attributes = (FileAttributes)origAttrs);
            });
            DeleteOlderStoredIcons("folders", folderPath, icoPath);

            ShellInterop.NotifyDirectoryUpdated(folderPath);
            return new PatchResult(true, $"Patched folder '{folderName}' with {DescribeIcon(icon, raw)}.", icoPath);
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            return new PatchResult(false, $"'{folderPath}' is protected, so changing its icon needs administrator rights.", NeedsAdmin: true);
        }
        catch (Exception ex)
        {
            return new PatchResult(false, $"Failed to patch folder: {ex.Message}");
        }
    }

    public PatchResult PatchDesktopIcon(
        DesktopTargetItem target,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage = null,
        bool tintCustomImage = false,
        string? actionGroupId = null,
        string? actionLabel = null,
        RawIconSource? raw = null)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        try
        {
            string targetKey = $"{target.Clsid}|{target.RegistryValueName}";
            var (icoPath, iconIndex) = ResolveIcon("desktop", targetKey, icon, look, customImage, tintCustomImage, raw);

            string subKey = $@"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\{target.Clsid}\DefaultIcon";
            var entry = ReadRegistryState(subKey, target.RegistryValueName);
            entry.ActionGroupId = actionGroupId ?? Guid.NewGuid().ToString("N");
            entry.ActionLabel = actionLabel ?? $"Patch Desktop '{target.Name}'";
            entry.TargetType = PatchTargetType.DesktopIcon;
            entry.TargetKey = targetKey;
            entry.TargetDisplayName = target.Name;
            entry.IconId = icon.Id;
            entry.PackStyleName = look.PresetName;
            RecordIconSource(entry, look, customImage, tintCustomImage, raw);
            entry.AppliedIconPath = icoPath;
            entry.AppliedIconRef = $"{icoPath},{iconIndex}";

            if (IsRecycleBinStateKey(targetKey))
            {
                // Windows shows the DefaultIcon default value and only copies empty/full into it when the
                // bin changes state. Set it now so the new icon shows at once. The first recycle entry
                // owns the backup of the original default value.
                var owner = Backups.Entries.FirstOrDefault(e => e.PatchedRecycleDefaultValue);
                if (owner == null)
                {
                    using var k = Registry.CurrentUser.OpenSubKey(subKey);
                    object? origDefault = k?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    entry.PatchedRecycleDefaultValue = true;
                    entry.HadRecycleDefaultValue = origDefault != null;
                    entry.OriginalRecycleDefaultValue = origDefault?.ToString();
                    owner = entry;
                }
                var defaultBefore = ReadRegistryState(subKey, "");
                ApplyWithBackup(entry, icoPath, undo =>
                {
                    undo.Push(() => RestoreRegistryEntry(entry));
                    SetRegistryIcon(subKey, target.RegistryValueName, $"{icoPath},{iconIndex}");
                    undo.Push(() => RestoreRegistryEntry(defaultBefore));
                    ApplyRecycleDefault(Backups.FindActiveBackup(PatchTargetType.DesktopIcon, owner.TargetKey) ?? owner);
                });
            }
            else
            {
                ApplyWithBackup(entry, icoPath, undo =>
                {
                    undo.Push(() => RestoreRegistryEntry(entry));
                    SetRegistryIcon(subKey, target.RegistryValueName, $"{icoPath},{iconIndex}");
                });
            }
            DeleteOlderStoredIcons("desktop", targetKey, icoPath);

            ShellInterop.NotifyShellAssociationsChanged();
            return new PatchResult(true, $"Patched Desktop icon '{target.Name}' with {DescribeIcon(icon, raw)}.", icoPath);
        }
        catch (Exception ex)
        {
            return new PatchResult(false, $"Failed to patch Desktop icon: {ex.Message}");
        }
    }

    public PatchResult PatchDrive(
        DriveTargetItem drive,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage = null,
        bool tintCustomImage = false,
        string? actionGroupId = null,
        string? actionLabel = null,
        RawIconSource? raw = null)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        try
        {
            var (icoPath, iconIndex) = ResolveIcon("drives", drive.Letter, icon, look, customImage, tintCustomImage, raw);
            var entry = ReadRegistryState(DriveIconSubKey(drive.Letter), "");
            entry.ActionGroupId = actionGroupId ?? Guid.NewGuid().ToString("N");
            entry.ActionLabel = actionLabel ?? $"Patch Drive {drive.Letter}:";
            entry.TargetType = PatchTargetType.Drive;
            entry.TargetKey = drive.Letter;
            entry.TargetDisplayName = $"Drive {drive.Letter}:";
            entry.IconId = icon.Id;
            entry.PackStyleName = look.PresetName;
            RecordIconSource(entry, look, customImage, tintCustomImage, raw);
            entry.AppliedIconPath = icoPath;
            entry.AppliedIconRef = $"{icoPath},{iconIndex}";
            ApplyWithBackup(entry, icoPath, undo =>
            {
                undo.Push(() => RestoreRegistryEntry(entry));
                SetRegistryIcon(DriveIconSubKey(drive.Letter), "", $"{icoPath},{iconIndex}");
            });
            DeleteOlderStoredIcons("drives", drive.Letter, icoPath);

            ShellInterop.NotifyShellAssociationsChanged();
            return new PatchResult(true, $"Patched drive {drive.Letter}: with {DescribeIcon(icon, raw)}.", icoPath);
        }
        catch (Exception ex)
        {
            return new PatchResult(false, $"Failed to patch drive {drive.Letter}: {ex.Message}");
        }
    }

    private const string HideDesktopIconsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

    /// <summary>Shows or hides a Desktop icon. The first change backs up the original setting, so Restore puts it back.</summary>
    public PatchResult SetDesktopIconVisibility(string clsid, bool visible, string? displayName = null)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        try
        {
            var entry = ReadRegistryState(HideDesktopIconsKey, clsid);
            entry.TargetType = PatchTargetType.DesktopVisibility;
            entry.TargetKey = clsid;
            entry.TargetDisplayName = $"{displayName ?? clsid} (shown on Desktop)";
            entry.ActionLabel = $"{(visible ? "Show" : "Hide")} '{displayName ?? clsid}' on Desktop";
            ApplyWithBackup(entry, icoPath: null, undo =>
            {
                undo.Push(() => RestoreRegistryEntry(entry));
                using var key = Registry.CurrentUser.CreateSubKey(HideDesktopIconsKey, writable: true);
                key.SetValue(clsid, visible ? 0 : 1, RegistryValueKind.DWord);
            });
            ShellInterop.NotifyShellAssociationsChanged();
            return new PatchResult(true, $"'{displayName ?? clsid}' is now {(visible ? "shown on" : "hidden from")} the Desktop.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            return new PatchResult(false, $"Could not change Desktop icon visibility: {ex.Message}");
        }
    }

    public PatchResult PatchFileExtension(
        string rawExtension,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage = null,
        bool tintCustomImage = false,
        string? actionGroupId = null,
        string? actionLabel = null,
        RawIconSource? raw = null)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        try
        {
            string ext = NormalizeExtension(rawExtension);
            if (string.IsNullOrEmpty(ext))
                return new PatchResult(false, "Please enter a valid file extension (e.g. .txt or .py).");

            var (icoPath, iconIndex) = ResolveIcon("filetypes", ext, icon, look, customImage, tintCustomImage, raw);
            string progId = ResolveProgId(ext);
            string? createdExtKey = null;
            string? createdProgIdRoot = null;
            bool extKeyExisted = false;

            if (string.IsNullOrWhiteSpace(progId))
            {
                // Bind extension in HKCU\Software\Classes to a dedicated ProgID if none exists.
                // The ext key may already exist (e.g. holding OpenWithProgids); remember that so
                // restore only removes what we added.
                progId = RenameMigration.ProgIdPrefix + ext.TrimStart('.');
                createdExtKey = $@"Software\Classes\{ext}";
                createdProgIdRoot = $@"Software\Classes\{progId}";
                using (var existing = Registry.CurrentUser.OpenSubKey(createdExtKey))
                    extKeyExisted = existing != null;
            }

            string subKey = $@"Software\Classes\{progId}\DefaultIcon";
            var entry = ReadRegistryState(subKey, "");
            entry.ActionGroupId = actionGroupId ?? Guid.NewGuid().ToString("N");
            entry.ActionLabel = actionLabel ?? $"Patch File Type '{ext}'";
            entry.TargetType = PatchTargetType.FileExtension;
            entry.TargetKey = ext;
            entry.TargetDisplayName = $"{ext} ({progId})";
            entry.IconId = icon.Id;
            entry.PackStyleName = look.PresetName;
            RecordIconSource(entry, look, customImage, tintCustomImage, raw);
            entry.AppliedIconPath = icoPath;
            entry.AppliedIconRef = $"{icoPath},{iconIndex}";
            entry.CreatedCustomExtKey = createdExtKey;
            entry.CreatedCustomProgIdRootKey = createdProgIdRoot;
            entry.ExtKeyExistedBefore = extKeyExisted;

            // P5: the .ext binding and the icon are one unit. RestoreRegistryEntry undoes both, and only
            // what was added, so it is safe to run whether one, both or neither were written.
            ApplyWithBackup(entry, icoPath, undo =>
            {
                undo.Push(() => RestoreRegistryEntry(entry));
                if (createdExtKey != null)
                {
                    using var extKey = Registry.CurrentUser.CreateSubKey(createdExtKey, writable: true);
                    extKey.SetValue("", progId, RegistryValueKind.String);
                }
                SetRegistryIcon(subKey, "", $"{icoPath},{iconIndex}");
            });
            DeleteOlderStoredIcons("filetypes", ext, icoPath);

            ShellInterop.NotifyShellAssociationsChanged();
            string note = progId.StartsWith("AppX", StringComparison.OrdinalIgnoreCase)
                ? $" (Note: {ext} uses Store AppX ProgID '{progId}'; Windows 11 may override Store app icons until a classic default app is set.)"
                : "";
            return new PatchResult(true, $"Patched {ext} with {DescribeIcon(icon, raw)} via HKCU\\{subKey}.{note}", icoPath);
        }
        catch (Exception ex)
        {
            return new PatchResult(false, $"Failed to patch file extension: {ex.Message}");
        }
    }

    public PatchResult PatchAppShortcut(
        AppShortcutTargetItem shortcut,
        IconDefinition icon,
        IconLookOptions look,
        bool copyToUserStartMenuIfProtected = true,
        ImageSource? customImage = null,
        bool tintCustomImage = false,
        string? actionGroupId = null,
        string? actionLabel = null,
        RawIconSource? raw = null)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        try
        {
            if (!File.Exists(shortcut.ShortcutPath))
                return new PatchResult(false, $"Shortcut not found: {shortcut.ShortcutPath}");

            string targetLnk = shortcut.ShortcutPath;
            string? sourceLnk = null;

            // An All-Users shortcut we already copied earlier: keep patching that copy.
            var prior = Backups.FindActiveBackup(PatchTargetType.AppShortcut, targetLnk);
            if (prior?.SourceShortcutPath != null && File.Exists(prior.TargetKey))
            {
                sourceLnk = prior.SourceShortcutPath;
                targetLnk = prior.TargetKey;
            }

            var origInfo = ReadAnyShortcut(targetLnk);
            var (icoPath, iconIndex) = ResolveIcon("apps", targetLnk, icon, look, customImage, tintCustomImage, raw);
            PatchBackupEntry ShortcutEntry(string lnk, ShellInterop.ShortcutInfo orig, string ico, bool createdCopy, string? source) => RecordIconSource(new()
            {
                ActionGroupId = actionGroupId ?? Guid.NewGuid().ToString("N"),
                ActionLabel = actionLabel ?? $"Patch App '{shortcut.Name}'",
                TargetType = PatchTargetType.AppShortcut,
                TargetKey = lnk,
                TargetDisplayName = shortcut.Name,
                IconId = icon.Id,
                PackStyleName = look.PresetName,
                AppliedIconPath = ico,
                AppliedIconRef = $"{ico},{iconIndex}",
                OriginalShortcutIconPath = orig.IconPath,
                OriginalShortcutIconIndex = orig.IconIndex,
                CreatedUserShortcutCopy = createdCopy,
                SourceShortcutPath = source
            }, look, customImage, tintCustomImage, raw);

            try
            {
                string lnk = targetLnk;
                var orig = origInfo;
                ApplyWithBackup(ShortcutEntry(lnk, orig, icoPath, false, sourceLnk), icoPath, undo =>
                {
                    SetAnyShortcutIcon(lnk, icoPath, iconIndex);
                    undo.Push(() => SetAnyShortcutIcon(lnk, orig.IconPath ?? string.Empty, orig.IconIndex));
                });
            }
            catch (Exception ex) when (IsAccessDenied(ex))
            {
                // Nothing was changed and the new .ico is gone (ApplyWithBackup cleaned up).
                // Only All-Users Start Menu shortcuts can be mirrored per-user. Copying a Public Desktop
                // shortcut to the user's Desktop would just show it twice.
                string? userLnk = copyToUserStartMenuIfProtected ? GetUserStartMenuMirrorPath(targetLnk) : null;
                if (userLnk == null)
                {
                    return new PatchResult(false,
                        $"'{shortcut.Name}' is protected, so changing its icon needs administrator rights.", NeedsAdmin: true);
                }

                bool createCopy = !File.Exists(userLnk);
                var userOrig = createCopy ? origInfo : ReadAnyShortcut(userLnk);
                (icoPath, iconIndex) = ResolveIcon("apps", userLnk, icon, look, customImage, tintCustomImage, raw);
                string source = targetLnk;
                ApplyWithBackup(ShortcutEntry(userLnk, userOrig, icoPath, createCopy, source), icoPath, undo =>
                {
                    if (createCopy)
                    {
                        // Keep the same subfolder so Start doesn't list the app twice.
                        Directory.CreateDirectory(Path.GetDirectoryName(userLnk)!);
                        File.Copy(source, userLnk, overwrite: false);
                        undo.Push(() => File.Delete(userLnk));
                    }
                    SetAnyShortcutIcon(userLnk, icoPath, iconIndex);
                    if (!createCopy)
                        undo.Push(() => SetAnyShortcutIcon(userLnk, userOrig.IconPath ?? string.Empty, userOrig.IconIndex));
                });
                sourceLnk = source;
                targetLnk = userLnk;
            }
            DeleteOlderStoredIcons("apps", targetLnk, icoPath);

            ShellInterop.NotifyItemUpdated(targetLnk);
            ShellInterop.NotifyShellAssociationsChanged();
            return new PatchResult(true, $"Patched app shortcut '{shortcut.Name}' with {DescribeIcon(icon, raw)}.", icoPath);
        }
        catch (Exception ex)
        {
            return new PatchResult(false, $"Failed to patch app shortcut: {ex.Message}");
        }
    }

    // ==================== RESTORE & CACHE ====================

    public PatchResult RestoreEntry(PatchBackupEntry entry)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        var current = Current(entry);
        if (current == null)
            return new PatchResult(true, $"'{entry.TargetDisplayName}' was already restored.");
        entry = current;
        try
        {
            if (IsStillApplied(entry) == false)
            {
                // Windows, an app update or the user changed it since: that newer icon is not ours to overwrite.
                RemovePortableCopyIfUnused(entry);
                Backups.Remove(entry);
                CleanupOrphanedAppliedIcon(entry.AppliedIconPath);
                return new PatchResult(true, $"'{entry.TargetDisplayName}' had been changed by Windows or another program since it was patched, " +
                                             "so it was left as it is; its backup was removed.");
            }

            switch (entry.TargetType)
            {
                case PatchTargetType.Folder:
                    RestoreFolder(entry);
                    break;
                case PatchTargetType.DesktopIcon when IsRecycleBinStateKey(entry.TargetKey):
                    RestoreRecycleBinEntry(entry);
                    break;
                case PatchTargetType.DesktopIcon:
                case PatchTargetType.FileExtension:
                case PatchTargetType.Drive:
                case PatchTargetType.DesktopVisibility:
                    RestoreRegistryEntry(entry);
                    break;
                case PatchTargetType.AppShortcut:
                    RestoreShortcut(entry);
                    break;
            }

            Backups.Remove(entry);
            CleanupOrphanedAppliedIcon(entry.AppliedIconPath);
            ShellInterop.NotifyShellAssociationsChanged();
            return new PatchResult(true, $"Restored '{entry.TargetDisplayName}' to original icon.");
        }
        catch (Exception ex) when (IsAccessDenied(ex))
        {
            return new PatchResult(false, $"'{entry.TargetDisplayName}' is protected, so restoring it needs administrator rights.", NeedsAdmin: true);
        }
        catch (Exception ex)
        {
            return new PatchResult(false, $"Restore failed for '{entry.TargetDisplayName}': {ex.Message}");
        }
    }

    public PatchResult RevertSingleTarget(PatchTargetType type, string targetKey)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        string normalizedKey = type == PatchTargetType.Folder ? NormalizeFolderPath(targetKey) : targetKey;
        var entry = Backups.FindActiveBackup(type, normalizedKey);
        if (entry == null)
            return new PatchResult(false, "No active patch backup found for this item.");
        return RestoreEntry(entry);
    }

    public PatchResult RevertLastSingleAction()
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        if (Backups.Entries.Count == 0)
            return new PatchResult(false, "Nothing to revert.");
        return RestoreEntry(Backups.Entries[0]);
    }

    public PatchResult RevertLastWholeAction()
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        if (Backups.Entries.Count == 0)
            return new PatchResult(false, "Nothing to revert.");

        var latest = Backups.Entries[0];
        string groupId = latest.ActionGroupId;
        string label = latest.ActionLabel;
        int count = RevertBatchGroup(groupId);
        return count > 0
            ? new PatchResult(true, $"Reverted whole action '{label}' ({count} item{(count == 1 ? "" : "s")}).")
            : new PatchResult(false, "Failed to revert the last action.");
    }

    /// <summary>Restores one action group; returns how many were restored, or -1 if another change was running.</summary>
    public int RevertBatchGroup(string actionGroupId)
    {
        using var held = EnterLock(out _);
        if (held == null) return -1;
        int restored = 0;
        foreach (var entry in Backups.Entries
            .Where(e => string.Equals(e.ActionGroupId, actionGroupId, StringComparison.OrdinalIgnoreCase))
            .ToList())
        {
            if (RestoreEntry(entry).Success) restored++;
        }
        return restored;
    }

    /// <summary>Restores one category; returns how many were restored, or -1 if another change was running.</summary>
    public int RevertCategory(PatchTargetType targetType)
    {
        using var held = EnterLock(out _);
        if (held == null) return -1;
        int restored = 0;
        foreach (var entry in Backups.Entries.Where(e => e.TargetType == targetType).ToList())
        {
            if (RestoreEntry(entry).Success) restored++;
        }
        return restored;
    }

    /// <summary>Restores every entry; returns each one's result (NeedsAdmin marks the protected ones).</summary>
    public List<RestoreOutcome> RestoreAll()
    {
        using var held = EnterLock(out var busy);
        if (held == null) return new() { new RestoreOutcome(new PatchBackupEntry { TargetDisplayName = "Restore all" }, busy) };
        return RestoreEntries(Backups.Entries.ToList());
    }

    public List<RestoreOutcome> RestoreEntries(IEnumerable<PatchBackupEntry> entries)
        => entries.Select(e => new RestoreOutcome(e, RestoreEntry(e))).ToList();

    /// <summary>
    /// Whether the live icon is still exactly what Icon Studio wrote. Null when it can't be told: the target is gone,
    /// a backup from before 2.20.0 that is not an .ico in the store, the Recycle Bin, Desktop show/hide, or our own
    /// file-type ProgID (always ours to remove).
    /// </summary>
    public bool? IsStillApplied(PatchBackupEntry entry)
    {
        string? live;
        switch (entry.TargetType)
        {
            case PatchTargetType.Folder:
                if (!Directory.Exists(entry.TargetKey)) return null;
                live = ReadDesktopIniIconResource(Path.Combine(entry.TargetKey, "desktop.ini"));
                break;
            case PatchTargetType.DesktopIcon when IsRecycleBinStateKey(entry.TargetKey):
                return null;
            case PatchTargetType.FileExtension when entry.CreatedCustomProgIdRootKey != null:
                return null;
            case PatchTargetType.DesktopIcon:
            case PatchTargetType.FileExtension:
            case PatchTargetType.Drive:
                if (string.IsNullOrEmpty(entry.RegistrySubKey)) return null;
                using (var key = Registry.CurrentUser.OpenSubKey(entry.RegistrySubKey))
                    live = key?.GetValue(entry.RegistryValueName ?? "", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
                break;
            case PatchTargetType.AppShortcut:
                if (!File.Exists(entry.TargetKey)) return null;
                var info = ReadAnyShortcut(entry.TargetKey);
                live = string.IsNullOrEmpty(info.IconPath) ? null : $"{info.IconPath},{info.IconIndex}";
                break;
            default:
                return null;
        }

        string? ours = entry.AppliedIconRef;
        if (ours == null)
        {
            // Before 2.20.0 only the file was recorded; our store .ico files always use index 0.
            if (!IsInIconStore(entry.AppliedIconPath)) return null;
            ours = entry.LocalPortableIconPath != null ? ".win11icon.ico,0" : $"{entry.AppliedIconPath},0";
        }
        return live != null && string.Equals(live.Trim().Trim('"'), ours, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>IconResource= of [.ShellClassInfo], or null.</summary>
    private static string? ReadDesktopIniIconResource(string desktopIniPath)
    {
        if (!File.Exists(desktopIniPath)) return null;
        bool inSection = false;
        foreach (string raw in File.ReadAllLines(desktopIniPath))
        {
            string line = raw.Trim();
            if (line.StartsWith('[')) inSection = line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
            else if (inSection && line.StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase))
                return line["IconResource=".Length..].Trim();
        }
        return null;
    }

    /// <summary>A portable folder patch's hidden .win11icon.ico, when desktop.ini no longer points at it.</summary>
    private static void RemovePortableCopyIfUnused(PatchBackupEntry entry)
    {
        string? portable = entry.LocalPortableIconPath;
        if (portable == null || !File.Exists(portable)) return;
        // backups.json is user-writable: only ever delete the folder's own .win11icon.ico.
        if (!string.Equals(Path.GetFullPath(portable), Path.GetFullPath(Path.Combine(entry.TargetKey, ".win11icon.ico")), StringComparison.OrdinalIgnoreCase) ||
            (PathSafety.Strict && PathSafety.GoesThroughLink(portable)))
            throw new InvalidDataException("The backup names an unexpected icon file; nothing was changed.");
        string? live = ReadDesktopIniIconResource(Path.Combine(entry.TargetKey, "desktop.ini"));
        if (live != null && live.Contains(".win11icon.ico", StringComparison.OrdinalIgnoreCase)) return;
        File.SetAttributes(portable, FileAttributes.Normal);
        File.Delete(portable);
    }

    /// <summary>
    /// Tells Windows the icons changed and waits for ie4uinit -show (up to 10 s). With <paramref name="restartExplorer"/>,
    /// Explorer is closed cleanly through Restart Manager, iconcache_*.db is deleted while it is down, and Explorer
    /// is started again with its folder windows.
    /// </summary>
    public string RefreshWindowsIconCache(bool restartExplorer = false)
    {
        ShellInterop.NotifyShellAssociationsChanged();
        string ie4 = RunIe4uinit();

        if (!restartExplorer)
            return "Windows was told the icons changed" + ie4 + ".";

        int locked = 0;
        string? problem;
        try
        {
            problem = ExplorerRestart.Run(() => locked = DeleteIconCacheFiles());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            IconStudioLog.Error("Restarting Explorer failed", ex);
            return $"Explorer restart failed ({ex.Message}). If the taskbar is gone, press Ctrl+Shift+Esc, choose 'Run new task' and type explorer.";
        }

        if (problem != null)
        {
            IconStudioLog.Warn("Explorer restart: " + problem);
            return problem;
        }
        return locked == 0
            ? "Explorer restarted and the icon cache was cleared" + ie4 + "."
            : $"Explorer restarted; {locked} icon cache file(s) were still in use and were left (see {IconStudioLog.LogPath}).";
    }

    /// <summary>Runs ie4uinit.exe -show and waits for it; returns "" or a note for the status line.</summary>
    private static string RunIe4uinit()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "ie4uinit.exe",
                Arguments = "-show",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p == null) return " (ie4uinit.exe did not start)";
            if (!p.WaitForExit(10_000)) return " (ie4uinit.exe is still running)";
            return p.ExitCode == 0 ? "" : $" (ie4uinit.exe ended with code {p.ExitCode})";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // Only an extra nudge; the shell notification already went out.
            IconStudioLog.Error("Starting ie4uinit.exe -show failed", ex);
            return $" (ie4uinit.exe could not run: {ex.Message})";
        }
    }

    /// <summary>Deletes iconcache_*.db (Explorer is stopped); returns how many were still in use.</summary>
    private static int DeleteIconCacheFiles()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
        if (!Directory.Exists(dir)) return 0;
        int locked = 0;
        foreach (var db in Directory.EnumerateFiles(dir, "iconcache_*.db"))
        {
            try { File.Delete(db); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held by another program; Windows rebuilds the cache over time.
                IconStudioLog.Warn($"Could not delete icon cache {db}: {ex.Message}");
                locked++;
            }
        }
        return locked;
    }

    // ==================== PRIVATE HELPERS ====================

    private string GenerateStoredIcon(
        string bucket,
        string targetKey,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage,
        bool tintCustomImage)
    {
        string path = NewStoredIconPath(bucket, targetKey, icon.Id);
        IcoEncoder.SaveIco(path, icon, look, customImage, tintCustomImage);
        return path;
    }

    private string NewStoredIconPath(string bucket, string targetKey, string prefix)
    {
        string dir = Path.Combine(Backups.PatchedIconsDirectory, bucket);
        Directory.CreateDirectory(dir);
        string hash = ComputeShortHash(targetKey);
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");

        // Unique filename per patch busts Windows' aggressive path-based icon cache immediately!
        // Older icons for this target stay until the new patch has succeeded (DeleteOlderStoredIcons).
        return Path.Combine(dir, $"{prefix}_{hash}_{stamp}.ico");
    }

    /// <summary>
    /// P4: after a patch fully succeeded, deletes the target's earlier .ico files in the store, keeping
    /// the new one and any file another backup entry still uses.
    /// </summary>
    private void DeleteOlderStoredIcons(string bucket, string targetKey, string keep)
    {
        if (_batch != null)
        {
            // Inside a batch the older icon must survive until the whole batch has worked: a rollback puts it back.
            _batch.Cleanups.Add((bucket, targetKey, keep));
            return;
        }
        string dir = Path.Combine(Backups.PatchedIconsDirectory, bucket);
        if (!Directory.Exists(dir)) return;
        foreach (var old in Directory.EnumerateFiles(dir, $"*_{ComputeShortHash(targetKey)}_*.ico"))
        {
            if (string.Equals(old, keep, StringComparison.OrdinalIgnoreCase)) continue;
            if (Backups.Entries.Any(e => string.Equals(e.AppliedIconPath, old, StringComparison.OrdinalIgnoreCase))) continue;
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still in use (e.g. Explorer has it open); harmless, it is retried on the next patch of this target.
                IconStudioLog.Warn($"Could not delete old icon {old}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// P3: saves the backup entry to disk before anything on the system changes, then runs
    /// <paramref name="apply"/>. Each step of apply pushes its own undo once it has changed something.
    /// If a step fails, the done steps are undone in reverse, the backup list goes back to how it was,
    /// the new .ico is deleted, and the original error is rethrown (so "needs admin" still works).
    /// </summary>
    private void ApplyWithBackup(PatchBackupEntry entry, string? icoPath, Action<Stack<Action>> apply)
    {
        var before = Backups.Snapshot();
        try
        {
            Backups.UpsertPreservingOriginal(entry);
        }
        catch
        {
            DeleteIfInIconStore(icoPath); // backup not saved: nothing was changed
            throw;
        }

        var undo = new Stack<Action>();
        try
        {
            apply(undo);
            _batch?.Applied.Add((entry, undo, icoPath));
        }
        catch (Exception ex)
        {
            try
            {
                while (undo.Count > 0) undo.Pop()();
            }
            catch (Exception undoEx)
            {
                // Part of the change may still be live: keep its backup (and its icon) so Restore can undo it.
                throw new IOException($"{ex.Message} Undoing the partial change also failed ({undoEx.Message}); " +
                                      "its backup was kept, so Restore in Backups can undo it.", ex);
            }
            Backups.RevertTo(before);
            DeleteIfInIconStore(icoPath);
            throw;
        }
    }

    /// <summary>
    /// Returns the icon file + index to apply: a freshly rendered .ico, a private copy of a
    /// user-picked .ico, or an icon inside an .exe/.dll referenced in place.
    /// </summary>
    private (string Path, int Index) ResolveIcon(
        string bucket,
        string targetKey,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage,
        bool tintCustomImage,
        RawIconSource? raw)
    {
        if (raw == null)
            return (GenerateStoredIcon(bucket, targetKey, icon, look, customImage, tintCustomImage), 0);

        if (!File.Exists(raw.Path))
            throw new FileNotFoundException($"Icon file not found: {raw.Path}");

        if (raw.Path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            // Copy so the patch keeps working if the user moves or deletes their .ico.
            string dest = NewStoredIconPath(bucket, targetKey, "raw");
            File.Copy(raw.Path, dest, overwrite: true);
            return (dest, 0);
        }

        return (raw.Path, raw.Index);
    }

    /// <summary>P8: records how the stored icon was made, so <see cref="RecreateStoredIcon"/> can make it again.</summary>
    private static PatchBackupEntry RecordIconSource(PatchBackupEntry entry, IconLookOptions look, ImageSource? customImage, bool tint, RawIconSource? raw)
    {
        entry.Look = raw == null ? look.Clone() : null;
        entry.CustomImagePath = raw == null && customImage is BitmapImage { UriSource: { IsFile: true } uri } ? uri.LocalPath : null;
        entry.TintCustomImage = raw == null && tint;
        entry.RawIconSourcePath = raw != null && raw.Path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? raw.Path : null;
        return entry;
    }

    /// <summary>
    /// P8: patches whose icon file in the store is gone, so Windows shows them blank. Portable folder
    /// patches use their own copy inside the folder, and icons inside an .exe/.dll are not ours to check.
    /// </summary>
    public List<PatchBackupEntry> FindMissingStoredIcons()
        => Backups.Entries.Where(e =>
                !string.IsNullOrEmpty(e.AppliedIconPath) && IsInIconStore(e.AppliedIconPath) && !File.Exists(e.AppliedIconPath) &&
                !(e.LocalPortableIconPath != null && File.Exists(e.LocalPortableIconPath)))
            .ToList();

    /// <summary>
    /// P8: makes the missing store file again at the same path, so the live patch (desktop.ini, registry,
    /// shortcut) works again without touching the target. Uses what the backup recorded about the icon.
    /// </summary>
    public PatchResult RecreateStoredIcon(PatchBackupEntry entry)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        string name = entry.TargetDisplayName;
        string path = entry.AppliedIconPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (entry.RawIconSourcePath != null)
            {
                if (!File.Exists(entry.RawIconSourcePath))
                    return new PatchResult(false, $"'{name}': the .ico it was copied from ({entry.RawIconSourcePath}) is gone too. Restore it or patch it again.");
                File.Copy(entry.RawIconSourcePath, path, overwrite: false);
                return new PatchResult(true, $"'{name}': icon copied again from {entry.RawIconSourcePath}.");
            }

            // Before 2.13.8 the source of a copied .ico was not recorded; those copies are named raw_*.
            if (entry.Look == null && Path.GetFileName(path).StartsWith("raw_", StringComparison.OrdinalIgnoreCase))
                return new PatchResult(false, $"'{name}': it was made from an .ico file whose location was not recorded. Restore it or patch it again.");

            ImageSource? image = null;
            if (entry.CustomImagePath != null)
            {
                if (!File.Exists(entry.CustomImagePath))
                    return new PatchResult(false, $"'{name}': the picture it was made from ({entry.CustomImagePath}) is gone. Restore it or patch it again.");
                image = LoadImageFile(entry.CustomImagePath);
            }

            var look = entry.Look ?? IconLookOptions.CreatePreset(entry.PackStyleName);
            IcoEncoder.SaveIco(path, IconCatalog.GetById(entry.IconId), look, image, entry.TintCustomImage);
            return new PatchResult(true, entry.Look != null
                ? $"'{name}': icon re-created."
                : $"'{name}': icon re-created with the '{look.PresetName}' look (patched before 2.13.8, so custom colours or a custom picture were not recorded).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            IconStudioLog.Error($"Re-creating icon {path} for '{name}' failed", ex);
            return new PatchResult(false, $"'{name}': could not re-create {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Patches whose live icon is no longer ours although the target still exists: reset by a Windows update, an app
    /// update that rewrote its shortcut or file type, or changed by hand. Entries whose store file is missing are left
    /// to <see cref="FindMissingStoredIcons"/>.
    /// </summary>
    public List<PatchBackupEntry> FindRevertedPatches()
    {
        using var held = EnterLock(out _);
        if (held == null) return new();
        var missing = FindMissingStoredIcons().Select(e => e.Id).ToHashSet();
        var reverted = new List<PatchBackupEntry>();
        foreach (var e in Backups.Entries.Where(e => !missing.Contains(e.Id)))
        {
            try
            {
                if (IsStillApplied(e) == false) reverted.Add(e);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or System.Security.SecurityException)
            {
                IconStudioLog.Warn($"Could not check whether '{e.TargetKey}' is still patched: {ex.Message}");
            }
        }
        return reverted;
    }

    /// <summary>
    /// Puts a reverted patch back. What Windows shows now becomes the entry's "original", so a later Restore goes back
    /// to the current Windows icon, not to the one from before the update. Backup first, undone if a step fails.
    /// </summary>
    public PatchResult ReapplyEntry(PatchBackupEntry entry)
    {
        using var held = EnterLock(out var busy);
        if (held == null) return busy;
        var current = Current(entry);
        if (current == null) return new PatchResult(false, $"'{entry.TargetDisplayName}' is no longer in Backups.");
        entry = current;
        string name = entry.TargetDisplayName;

        string? ours = entry.AppliedIconRef;
        if (ours == null && IsInIconStore(entry.AppliedIconPath))
            ours = entry.LocalPortableIconPath != null ? ".win11icon.ico,0" : $"{entry.AppliedIconPath},0";
        if (ours == null)
            return new PatchResult(false, $"'{name}' was patched before 2.20.0 with an icon from an .exe or .dll; patch it again in Icon Studio.");
        if (!File.Exists(entry.AppliedIconPath))
            return new PatchResult(false, $"'{name}': its icon file {entry.AppliedIconPath} is missing; re-create it first.");

        var before = Backups.Snapshot();
        var updated = System.Text.Json.JsonSerializer.Deserialize<PatchBackupEntry>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entry))!;
        updated.TimestampUtc = DateTime.UtcNow;
        var undo = new Stack<Action>();
        try
        {
            switch (entry.TargetType)
            {
                case PatchTargetType.Folder:
                {
                    string folder = entry.TargetKey;
                    string ini = Path.Combine(folder, "desktop.ini");
                    bool hadIni = File.Exists(ini);
                    byte[]? iniBytes = hadIni ? File.ReadAllBytes(ini) : null;
                    var iniAttrs = hadIni ? File.GetAttributes(ini) : FileAttributes.Normal;
                    string iniText = hadIni ? File.ReadAllText(ini) : "";
                    var folderAttrs = new DirectoryInfo(folder).Attributes;
                    updated.HadDesktopIni = hadIni;
                    updated.OriginalDesktopIniBase64 = iniBytes != null ? Convert.ToBase64String(iniBytes) : null;
                    updated.OriginalDesktopIniAttributes = hadIni ? (int)iniAttrs : null;
                    updated.OriginalFolderAttributes = (int)folderAttrs;
                    Backups.Replace(updated);

                    if (entry.LocalPortableIconPath is { } portable && !File.Exists(portable))
                    {
                        undo.Push(() => { if (File.Exists(portable)) { File.SetAttributes(portable, FileAttributes.Normal); File.Delete(portable); } });
                        InUse.Retry(portable, () => File.Copy(entry.AppliedIconPath, portable));
                        File.SetAttributes(portable, FileAttributes.Hidden | FileAttributes.System);
                    }
                    if (hadIni) File.SetAttributes(ini, FileAttributes.Normal);
                    undo.Push(() =>
                    {
                        if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
                        if (iniBytes != null)
                        {
                            InUse.Retry(ini, () => File.WriteAllBytes(ini, iniBytes));
                            File.SetAttributes(ini, iniAttrs);
                        }
                        else if (File.Exists(ini)) File.Delete(ini);
                    });
                    InUse.Retry(ini, () => File.WriteAllText(ini, UpsertDesktopIniIconResource(iniText, ours), Encoding.Unicode));
                    File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                    undo.Push(() => new DirectoryInfo(folder).Attributes = folderAttrs);
                    new DirectoryInfo(folder).Attributes = folderAttrs | FileAttributes.ReadOnly;
                    ShellInterop.NotifyDirectoryUpdated(folder);
                    break;
                }
                case PatchTargetType.DesktopIcon:
                case PatchTargetType.FileExtension:
                case PatchTargetType.Drive:
                {
                    var state = ReadRegistryState(entry.RegistrySubKey!, entry.RegistryValueName ?? "");
                    updated.HadRegistryKey = state.HadRegistryKey;
                    updated.HadRegistryValue = state.HadRegistryValue;
                    updated.OriginalRegistryValue = state.OriginalRegistryValue;
                    updated.OriginalRegistryValueKind = state.OriginalRegistryValueKind;
                    updated.CreatedRegistryRoot = state.CreatedRegistryRoot ?? entry.CreatedRegistryRoot;
                    Backups.Replace(updated);
                    undo.Push(() => RestoreRegistryEntry(state)); // only this value, never a ProgID or .ext binding

                    SetRegistryIcon(entry.RegistrySubKey!, entry.RegistryValueName ?? "", ours);
                    break;
                }
                case PatchTargetType.AppShortcut:
                {
                    var info = ReadAnyShortcut(entry.TargetKey);
                    updated.OriginalShortcutIconPath = info.IconPath;
                    updated.OriginalShortcutIconIndex = info.IconIndex;
                    Backups.Replace(updated);
                    int comma = ours.LastIndexOf(',');
                    SetAnyShortcutIcon(entry.TargetKey, ours[..comma], int.Parse(ours[(comma + 1)..], System.Globalization.CultureInfo.InvariantCulture));
                    undo.Push(() => SetAnyShortcutIcon(entry.TargetKey, info.IconPath ?? "", info.IconIndex));
                    ShellInterop.NotifyItemUpdated(entry.TargetKey);
                    break;
                }
                default:
                    return new PatchResult(false, $"'{name}' can't be re-applied; patch it again in Icon Studio.");
            }
        }
        catch (Exception ex)
        {
            try
            {
                while (undo.Count > 0) undo.Pop()();
                Backups.RevertTo(before);
            }
            catch (Exception undoEx)
            {
                IconStudioLog.Error($"Undoing the failed re-apply of {entry.TargetKey} failed", undoEx);
                return new PatchResult(false, $"'{name}': re-applying failed ({ex.Message}) and undoing it also failed ({undoEx.Message}). " +
                                              "Its backup is kept, so Restore in Backups can undo it.");
            }
            return IsAccessDenied(ex)
                ? new PatchResult(false, $"'{name}' is protected, so re-applying it needs administrator rights; patch it again in Icon Studio.", NeedsAdmin: true)
                : new PatchResult(false, $"'{name}': re-applying failed, nothing was changed: {ex.Message}");
        }

        ShellInterop.NotifyShellAssociationsChanged();
        return new PatchResult(true, $"'{name}': icon re-applied.");
    }

    /// <summary>Loads a picture fully into memory, so the file is not kept open.</summary>
    public static BitmapImage LoadImageFile(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static string DescribeIcon(IconDefinition icon, RawIconSource? raw)
        => raw == null ? icon.Name : $"{Path.GetFileName(raw.Path)},{raw.Index}";

    private bool IsInIconStore(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            // Icons made before the merge stay in the old Win11IconStudio store, and icons made before the rename in
            // NothingStart's; they are still ours.
            foreach (var dir in new[] { Backups.PatchedIconsDirectory, Path.Combine(BackupStore.LegacyDataDirectory, "PatchedIcons"),
                                        Path.Combine(BackupStore.PreviousDataDirectory, "PatchedIcons") })
            {
                string store = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                // A junction inside the store would make the text check pass for a file elsewhere.
                if (full.StartsWith(store, StringComparison.OrdinalIgnoreCase)) return !(PathSafety.Strict && PathSafety.GoesThroughLink(full));
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private void DeleteIfInIconStore(string? path)
    {
        if (!string.IsNullOrEmpty(path) && IsInIconStore(path) && File.Exists(path))
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing points at it any more; it only takes space in the icon store.
                IconStudioLog.Warn($"Could not delete unused icon {path}: {ex.Message}");
            }
        }
    }

    private static string DriveIconSubKey(string letter)
        => $@"Software\Classes\Applications\Explorer.exe\Drives\{letter}\DefaultIcon";

    private const string RecycleBinClsid = "{645FF040-5081-101B-9F08-00AA002F954E}";

    private static bool IsRecycleBinStateKey(string targetKey)
        => targetKey.StartsWith(RecycleBinClsid + "|", StringComparison.OrdinalIgnoreCase) &&
           targetKey.Length > RecycleBinClsid.Length + 1;

    /// <summary>Writes a REG_SZ icon value under HKCU, creating the key if needed.</summary>
    private static void SetRegistryIcon(string subKey, string valueName, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
        key.SetValue(valueName, value, RegistryValueKind.String);
    }

    /// <summary>
    /// Reads an HKCU value without changing anything and returns a backup entry holding its current
    /// value (unexpanded, with its value kind) and the first key a write would have to create.
    /// </summary>
    private static PatchBackupEntry ReadRegistryState(string subKey, string valueName)
    {
        string? createdRoot = FindFirstMissingKey(subKey);
        object? orig;
        string? origKind = null;
        bool hadKey;
        using (var existing = Registry.CurrentUser.OpenSubKey(subKey))
        {
            hadKey = existing != null;
            orig = existing?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (orig != null) origKind = existing!.GetValueKind(valueName).ToString();
        }

        return new PatchBackupEntry
        {
            RegistrySubKey = subKey,
            RegistryValueName = valueName,
            HadRegistryKey = hadKey,
            HadRegistryValue = orig != null,
            OriginalRegistryValue = orig?.ToString(),
            OriginalRegistryValueKind = origKind,
            CreatedRegistryRoot = createdRoot
        };
    }

    private static string? FindFirstMissingKey(string subKey)
    {
        string path = "";
        foreach (string part in subKey.Split('\\'))
        {
            path = path.Length == 0 ? part : $@"{path}\{part}";
            using var k = Registry.CurrentUser.OpenSubKey(path);
            if (k == null) return path;
        }
        return null;
    }

    /// <summary>Deletes subKey if empty, then its empty parents up to (and including) stopAt.</summary>
    private static void DeleteEmptyKeys(string subKey, string? stopAt)
    {
        string path = subKey;
        while (true)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(path))
            {
                if (k == null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
            }
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);

            if (stopAt == null || path.Equals(stopAt, StringComparison.OrdinalIgnoreCase)) return;
            int slash = path.LastIndexOf('\\');
            if (slash < 0 || path.Length <= stopAt.Length) return;
            path = path[..slash];
        }
    }

    private static void SetRegistryValue(RegistryKey key, string name, string value, string? kind)
    {
        if (Enum.TryParse(kind, out RegistryValueKind dword) && dword == RegistryValueKind.DWord)
        {
            key.SetValue(name, int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), RegistryValueKind.DWord);
            return;
        }
        var valueKind = Enum.TryParse(kind, out RegistryValueKind parsed) && parsed is RegistryValueKind.ExpandString
            ? RegistryValueKind.ExpandString
            : value.Contains('%') ? RegistryValueKind.ExpandString : RegistryValueKind.String;
        key.SetValue(name, value, valueKind);
    }

    /// <summary>Points the Recycle Bin default icon at the empty/full value that matches its current state.</summary>
    private static void ApplyRecycleDefault(PatchBackupEntry owner)
    {
        if (string.IsNullOrEmpty(owner.RegistrySubKey)) return;
        using var key = Registry.CurrentUser.OpenSubKey(owner.RegistrySubKey, writable: true);
        if (key == null) return;

        string stateName = ShellInterop.IsRecycleBinFull() ? "full" : "empty";
        object? stateVal = key.GetValue(stateName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (stateVal != null)
            SetRegistryValue(key, "", stateVal.ToString()!, key.GetValueKind(stateName).ToString());
        else if (owner.HadRecycleDefaultValue && owner.OriginalRecycleDefaultValue != null)
            SetRegistryValue(key, "", owner.OriginalRecycleDefaultValue, null);
        else
            key.DeleteValue("", throwOnMissingValue: false);
    }

    private void RestoreRecycleBinEntry(PatchBackupEntry entry)
    {
        var other = Backups.Entries.FirstOrDefault(e =>
            e.Id != entry.Id && e.TargetType == PatchTargetType.DesktopIcon && IsRecycleBinStateKey(e.TargetKey));

        if (entry.PatchedRecycleDefaultValue && other != null)
        {
            // Hand the original default value to the remaining recycle patch.
            other.PatchedRecycleDefaultValue = true;
            other.HadRecycleDefaultValue = entry.HadRecycleDefaultValue;
            other.OriginalRecycleDefaultValue = entry.OriginalRecycleDefaultValue;
        }

        if (other == null && entry.PatchedRecycleDefaultValue && !string.IsNullOrEmpty(entry.RegistrySubKey))
        {
            // Last recycle patch: put the original default value back before the key cleanup.
            using var key = Registry.CurrentUser.OpenSubKey(entry.RegistrySubKey, writable: true);
            if (key != null)
            {
                if (entry.HadRecycleDefaultValue && entry.OriginalRecycleDefaultValue != null)
                    SetRegistryValue(key, "", entry.OriginalRecycleDefaultValue, null);
                else
                    key.DeleteValue("", throwOnMissingValue: false);
            }
        }

        RestoreRegistryEntry(entry);

        var owner = Backups.Entries.FirstOrDefault(e => e.Id != entry.Id && e.PatchedRecycleDefaultValue);
        if (owner != null) ApplyRecycleDefault(owner);
    }

    private static void RestoreFolder(PatchBackupEntry entry)
    {
        if (!Directory.Exists(entry.TargetKey)) return;

        // backups.json is user-writable: only touch what a folder patch itself creates (POLISH_Security #3).
        string desktopIniPath = Path.Combine(entry.TargetKey, "desktop.ini");
        string portablePath = Path.Combine(entry.TargetKey, ".win11icon.ico");
        if (!string.IsNullOrEmpty(entry.LocalPortableIconPath) &&
            !string.Equals(Path.GetFullPath(entry.LocalPortableIconPath), Path.GetFullPath(portablePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The backup names an unexpected icon file; nothing was changed.");
        byte[]? origBytes = entry.HadDesktopIni && entry.OriginalDesktopIniBase64 != null ? Convert.FromBase64String(entry.OriginalDesktopIniBase64) : null;
        if (origBytes != null && !PathSafety.LooksLikeIni(origBytes))
            throw new InvalidDataException("The backed-up desktop.ini is not a settings file; nothing was changed.");
        if (PathSafety.Strict && (PathSafety.GoesThroughLink(desktopIniPath) || PathSafety.GoesThroughLink(portablePath)))
            throw new InvalidDataException("The folder is reached through a junction or symbolic link; nothing was changed.");

        if (File.Exists(desktopIniPath))
            File.SetAttributes(desktopIniPath, FileAttributes.Normal);

        if (origBytes != null)
        {
            InUse.Retry(desktopIniPath, () => File.WriteAllBytes(desktopIniPath, origBytes));
            // P7: put back exactly the attributes it had; backups from before 2.13.8 did not record them.
            File.SetAttributes(desktopIniPath, entry.OriginalDesktopIniAttributes is int attrs
                ? (FileAttributes)attrs
                : FileAttributes.Hidden | FileAttributes.System);
        }
        else if (File.Exists(desktopIniPath))
        {
            File.Delete(desktopIniPath);
        }

        if (!string.IsNullOrEmpty(entry.LocalPortableIconPath) && File.Exists(entry.LocalPortableIconPath))
        {
            File.SetAttributes(entry.LocalPortableIconPath, FileAttributes.Normal);
            File.Delete(entry.LocalPortableIconPath);
        }

        // Only the attributes a folder patch changes (it sets ReadOnly or System).
        const FileAttributes Restorable = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;
        var dirInfo = new DirectoryInfo(entry.TargetKey);
        dirInfo.Attributes = (dirInfo.Attributes & ~Restorable) | ((FileAttributes)entry.OriginalFolderAttributes & Restorable);
        ShellInterop.NotifyDirectoryUpdated(entry.TargetKey);
    }

    private static void RestoreRegistryEntry(PatchBackupEntry entry)
    {
        if (string.IsNullOrEmpty(entry.RegistrySubKey)) return;

        using (var key = Registry.CurrentUser.OpenSubKey(entry.RegistrySubKey, writable: true))
        {
            if (key != null)
            {
                string valName = entry.RegistryValueName ?? "";
                if (entry.HadRegistryValue && entry.OriginalRegistryValue != null)
                    SetRegistryValue(key, valName, entry.OriginalRegistryValue, entry.OriginalRegistryValueKind);
                else
                    key.DeleteValue(valName, throwOnMissingValue: false);
            }
        }

        // An empty HKCU DefaultIcon key would hide the machine-wide one, so remove it (and any
        // empty parents we created) whether or not it existed before.
        DeleteEmptyKeys(entry.RegistrySubKey, entry.CreatedRegistryRoot);

        if (!string.IsNullOrEmpty(entry.CreatedCustomProgIdRootKey))
        {
            // Our own IconStudio.<ext> (before the rename: Win11IconStudio.<ext>) ProgID: safe to remove entirely.
            Registry.CurrentUser.DeleteSubKeyTree(entry.CreatedCustomProgIdRootKey, throwOnMissingSubKey: false);
        }

        if (!string.IsNullOrEmpty(entry.CreatedCustomExtKey))
        {
            // Only undo the binding we added; keep anything else in the key (e.g. OpenWithProgids).
            using (var extKey = Registry.CurrentUser.OpenSubKey(entry.CreatedCustomExtKey, writable: true))
            {
                if (extKey != null && string.Equals(extKey.GetValue("")?.ToString(),
                        Path.GetFileName(entry.CreatedCustomProgIdRootKey), StringComparison.OrdinalIgnoreCase))
                {
                    extKey.DeleteValue("", throwOnMissingValue: false);
                }
            }
            if (!entry.ExtKeyExistedBefore)
                DeleteEmptyKeys(entry.CreatedCustomExtKey, entry.CreatedCustomExtKey);
        }
    }

    private static void RestoreShortcut(PatchBackupEntry entry)
    {
        if (!File.Exists(entry.TargetKey)) return;
        // backups.json is user-writable: only shortcuts, and only delete a copy Icon Studio could have made.
        if (!(entry.TargetKey.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || entry.TargetKey.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) ||
            (entry.CreatedUserShortcutCopy && !PathSafety.IsStartMenuShortcut(entry.TargetKey)) ||
            (PathSafety.Strict && PathSafety.GoesThroughLink(entry.TargetKey)))
            throw new InvalidDataException("The backup names an unexpected file; nothing was changed.");

        if (entry.CreatedUserShortcutCopy)
        {
            File.Delete(entry.TargetKey);
            ShellInterop.NotifyItemUpdated(entry.TargetKey);
            return;
        }

        SetAnyShortcutIcon(
            entry.TargetKey,
            entry.OriginalShortcutIconPath ?? string.Empty,
            entry.OriginalShortcutIconIndex);
        ShellInterop.NotifyItemUpdated(entry.TargetKey);
    }

    private void CleanupOrphanedAppliedIcon(string? icoPath)
    {
        // Never delete an .exe/.dll/.ico the user picked; only files in our own store.
        if (string.IsNullOrWhiteSpace(icoPath) || !IsInIconStore(icoPath)) return;
        bool stillReferenced = Backups.Entries.Any(e =>
            string.Equals(e.AppliedIconPath, icoPath, StringComparison.OrdinalIgnoreCase));
        if (!stillReferenced && File.Exists(icoPath))
        {
            try { File.Delete(icoPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The restore itself succeeded; the leftover file only takes space in the icon store.
                IconStudioLog.Warn($"Could not delete icon {icoPath} after restoring: {ex.Message}");
            }
        }
    }

    // ---- .lnk and .url shortcuts ----

    private static bool IsUrlShortcut(string path)
        => path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

    private static bool IsShortcutFile(string path)
        => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || IsUrlShortcut(path);

    private static ShellInterop.ShortcutInfo ReadAnyShortcut(string path)
        => IsUrlShortcut(path) ? ShellInterop.ReadUrlShortcut(path) : ShellInterop.ReadShortcut(path);

    private static void SetAnyShortcutIcon(string path, string iconPath, int iconIndex)
    {
        if (IsUrlShortcut(path))
            InUse.Retry(path, () => ShellInterop.SetUrlShortcutIcon(path, iconPath, iconIndex));
        else
            InUse.Retry(path, () => ShellInterop.SetShortcutIcon(path, iconPath, iconIndex));
    }

    /// <summary>For a shortcut under the All-Users Start Menu, the same relative path in the user's Start Menu.</summary>
    private static string? GetUserStartMenuMirrorPath(string shortcutPath)
    {
        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms).TrimEnd('\\');
        if (string.IsNullOrEmpty(common) ||
            !shortcutPath.StartsWith(common + "\\", StringComparison.OrdinalIgnoreCase))
            return null;
        string relative = Path.GetRelativePath(common, shortcutPath);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), relative);
    }

    public static string NormalizeFolderPath(string path)
    {
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsAccessDenied(Exception ex)
    {
        if (ex is UnauthorizedAccessException) return true;
        if (ex is System.ComponentModel.Win32Exception w32 && w32.NativeErrorCode == 5) return true;
        if (ex is COMException comEx)
        {
            int hr = comEx.HResult;
            return hr == unchecked((int)0x80070005) || hr == unchecked((int)0x80030005);
        }
        return false;
    }

    public static string UpsertDesktopIniIconResource(string existingContent, string iconResourceValue)
    {
        var lines = string.IsNullOrEmpty(existingContent)
            ? new List<string>()
            : existingContent.Replace("\r\n", "\n").Split('\n').ToList();

        // Remove trailing empty lines
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);

        int shellIdx = lines.FindIndex(l => l.Trim().Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase));
        if (shellIdx < 0)
        {
            if (lines.Count > 0) lines.Add(string.Empty);
            lines.Add("[.ShellClassInfo]");
            lines.Add($"IconResource={iconResourceValue}");
        }
        else
        {
            int nextSectionIdx = lines.FindIndex(shellIdx + 1, l => l.TrimStart().StartsWith("["));
            int endIdx = nextSectionIdx < 0 ? lines.Count : nextSectionIdx;

            for (int i = endIdx - 1; i > shellIdx; i--)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase))
                {
                    lines.RemoveAt(i);
                    endIdx--;
                }
            }

            lines.Insert(shellIdx + 1, $"IconResource={iconResourceValue}");
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    private static string? ReadDesktopIconLocation(string clsid, string valueName)
    {
        string hkcu = $@"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\{clsid}\DefaultIcon";
        using (var k = Registry.CurrentUser.OpenSubKey(hkcu))
        {
            var val = k?.GetValue(valueName)?.ToString();
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }

        string hkcr = $@"CLSID\{clsid}\DefaultIcon";
        using (var k = Registry.ClassesRoot.OpenSubKey(hkcr))
        {
            return k?.GetValue(valueName)?.ToString();
        }
    }

    private static bool IsDesktopIconVisible(string clsid)
    {
        const string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
        using var k = Registry.CurrentUser.OpenSubKey(keyPath);
        if (k?.GetValue(clsid) is int hidden)
            return hidden == 0;
        // Recycle bin defaults to visible (0), others default to hidden unless enabled
        return clsid.Equals("{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveProgId(string ext)
    {
        // 1. Windows 10/11 UserChoice
        using (var uc = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice"))
        {
            var p = uc?.GetValue("ProgId")?.ToString();
            if (!string.IsNullOrWhiteSpace(p)) return p;
        }

        // 2. HKCU\Software\Classes\<ext>
        using (var hkcu = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}"))
        {
            var p = hkcu?.GetValue("")?.ToString();
            if (!string.IsNullOrWhiteSpace(p)) return p;
        }

        // 3. HKLM\Software\Classes\<ext>
        using (var hklm = Registry.LocalMachine.OpenSubKey($@"Software\Classes\{ext}"))
        {
            var p = hklm?.GetValue("")?.ToString();
            if (!string.IsNullOrWhiteSpace(p)) return p;
        }

        return string.Empty;
    }

    private static string ReadProgIdDefaultIcon(string progId)
    {
        if (string.IsNullOrWhiteSpace(progId)) return string.Empty;

        using (var hkcu = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{progId}\DefaultIcon"))
        {
            var val = hkcu?.GetValue("")?.ToString();
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }

        using (var hkcr = Registry.ClassesRoot.OpenSubKey($@"{progId}\DefaultIcon"))
        {
            return hkcr?.GetValue("")?.ToString() ?? string.Empty;
        }
    }

    private static string NormalizeExtension(string raw)
    {
        string t = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(t)) return string.Empty;
        if (!t.StartsWith(".")) t = "." + t;
        return t.ToLowerInvariant();
    }

    private static bool HasWritePermission(string filePath)
    {
        try
        {
            using var fs = File.Open(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeShortHash(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input.ToLowerInvariant()));
        return Convert.ToHexString(bytes)[..10];
    }
}
