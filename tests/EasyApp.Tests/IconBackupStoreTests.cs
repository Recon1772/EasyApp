using System.IO;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Patching;

namespace EasyApp.Tests;

/// <summary>Icon Studio's backups.json: a damaged file never silently becomes an empty history (P1), saves are atomic (P2).</summary>
public class IconBackupStoreTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static PatchBackupEntry Entry(string key) => new() { TargetType = PatchTargetType.Drive, TargetKey = key, TargetDisplayName = key };

    private string MainFile => Path.Combine(_t.Path, "backups.json");
    private string[] Corrupt(string prefix) => Directory.GetFiles(_t.Path, prefix + "-*.json");

    [Fact]
    public void Save_KeepsPreviousVersionAsBak_AndLeavesNoTempFile()
    {
        var store = new BackupStore(_t.Path);
        store.UpsertPreservingOriginal(Entry("C"));
        store.UpsertPreservingOriginal(Entry("D"));

        Assert.Equal(2, new BackupStore(_t.Path).Entries.Count);
        Assert.Contains("\"C\"", File.ReadAllText(store.BakFilePath));
        Assert.DoesNotContain("\"D\"", File.ReadAllText(store.BakFilePath));
        Assert.False(File.Exists(MainFile + ".tmp"));
    }

    [Fact]
    public void DamagedFile_IsKeptAside_AndTheBakCopyIsLoaded()
    {
        var store = new BackupStore(_t.Path);
        store.UpsertPreservingOriginal(Entry("C"));
        store.UpsertPreservingOriginal(Entry("D")); // .bak now holds [C]
        File.WriteAllText(MainFile, "[{\"TargetKey\": \"D\", ");  // cut off mid-write

        var reloaded = new BackupStore(_t.Path);

        Assert.Single(Corrupt("backups.corrupt"));
        Assert.Equal("C", Assert.Single(reloaded.Entries).TargetKey);
        Assert.NotNull(reloaded.LoadProblem);
        Assert.False(reloaded.IsBlocked);
        Assert.Equal("C", Assert.Single(new BackupStore(_t.Path).Entries).TargetKey); // written back as backups.json
    }

    [Fact]
    public void DamagedFile_WithNoUsableCopy_BlocksSavingUntilAcknowledged()
    {
        File.WriteAllText(MainFile, "not json");
        File.WriteAllText(MainFile + ".bak", "null");

        var store = new BackupStore(_t.Path);

        Assert.Empty(store.Entries);
        Assert.True(store.IsBlocked);
        Assert.NotNull(store.LoadProblem);
        Assert.Single(Corrupt("backups.corrupt"));
        Assert.Single(Corrupt("backups.bak.corrupt"));
        Assert.Throws<InvalidOperationException>(() => store.UpsertPreservingOriginal(Entry("C")));
        Assert.Empty(store.Entries); // a refused save leaves the list as it was
        Assert.False(File.Exists(MainFile));

        store.AcknowledgeLoadProblem();
        store.UpsertPreservingOriginal(Entry("C"));
        Assert.Single(new BackupStore(_t.Path).Entries);
        Assert.Single(Corrupt("backups.corrupt")); // the damaged file is still there for repair
    }

    [Fact]
    public void DamagedFile_ThatCannotBeMoved_StaysBlockedAfterAcknowledge()
    {
        File.WriteAllText(MainFile, "not json");
        BackupStore store;
        using (new FileStream(MainFile, FileMode.Open, FileAccess.Read, FileShare.Read)) // blocks rename, allows read
            store = new BackupStore(_t.Path);

        store.AcknowledgeLoadProblem();
        Assert.True(store.IsBlocked);
        Assert.Throws<InvalidOperationException>(() => store.Save());
        Assert.Equal("not json", File.ReadAllText(MainFile));
    }

    [Fact]
    public void RevertTo_PutsTheListBackOnDisk()
    {
        var store = new BackupStore(_t.Path);
        store.UpsertPreservingOriginal(Entry("C"));
        var before = store.Snapshot();
        store.UpsertPreservingOriginal(Entry("D"));

        store.RevertTo(before);

        Assert.Equal("C", Assert.Single(new BackupStore(_t.Path).Entries).TargetKey);
    }
}

/// <summary>Patching a folder (only inside a temp folder): backup first, full rollback on failure (P3), old icon kept until success (P4).</summary>
public class IconFolderPatchRollbackTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private (IconPatchService Service, string Folder, RawIconSource Raw) Setup()
    {
        var service = new IconPatchService(new BackupStore(Path.Combine(_t.Path, "data")));
        string folder = Path.Combine(_t.Path, "target");
        Directory.CreateDirectory(folder);
        return (service, folder, new RawIconSource(_t.File("pick.ico", "not really an icon"), 0));
    }

    private static PatchResult Patch(IconPatchService s, string folder, RawIconSource raw, bool portable = false) =>
        s.PatchFolder(folder, EasyStart.IconStudio.Rendering.IconCatalog.All[0], new EasyStart.IconStudio.Models.IconLookOptions(), portable, raw: raw);

    [Fact]
    public void FailedPatch_UndoesEverything_AndKeepsNoBackupOrIcon()
    {
        var (service, folder, raw) = Setup();
        Directory.CreateDirectory(Path.Combine(folder, "desktop.ini")); // writing desktop.ini will fail

        var result = Patch(service, folder, raw, portable: true);

        Assert.False(result.Success);
        Assert.Empty(service.Backups.Entries);
        Assert.Empty(new BackupStore(service.Backups.BaseDataDirectory).Entries);
        Assert.False(File.Exists(Path.Combine(folder, ".win11icon.ico")));        // the portable copy was undone
        Assert.Empty(Directory.GetFiles(service.Backups.PatchedIconsDirectory, "*.ico", SearchOption.AllDirectories));
    }

    [Fact]
    public void Repatch_DeletesTheOldIconOnlyAfterSuccess()
    {
        var (service, folder, raw) = Setup();
        Assert.True(Patch(service, folder, raw).Success);
        string first = service.Backups.Entries[0].AppliedIconPath!;

        // A failing re-patch keeps the old icon, the backup and desktop.ini as they were.
        string ini = Path.Combine(folder, "desktop.ini");
        string iniBefore = File.ReadAllText(ini);
        File.SetAttributes(ini, FileAttributes.Normal);
        File.Delete(ini);
        Directory.CreateDirectory(ini);
        Assert.False(Patch(service, folder, raw).Success);
        Assert.True(File.Exists(first));
        Assert.Equal(first, new BackupStore(service.Backups.BaseDataDirectory).Entries[0].AppliedIconPath);

        Directory.Delete(ini);
        File.WriteAllText(ini, iniBefore);
        Thread.Sleep(5); // new icon names carry a millisecond stamp
        Assert.True(Patch(service, folder, raw).Success);
        string second = service.Backups.Entries[0].AppliedIconPath!;
        Assert.NotEqual(first, second);
        Assert.True(File.Exists(second));
        Assert.False(File.Exists(first));
    }
}

/// <summary>POLISH_Settings P6-P8: per-entry restore results, desktop.ini attributes, missing icon files.</summary>
public class IconRestoreAndStoreTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private (IconPatchService Service, string Folder, RawIconSource Raw) Setup()
    {
        var service = new IconPatchService(new BackupStore(Path.Combine(_t.Path, "data")));
        string folder = Path.Combine(_t.Path, "target");
        Directory.CreateDirectory(folder);
        return (service, folder, new RawIconSource(_t.File("pick.ico", "not really an icon"), 0));
    }

    private static PatchResult Patch(IconPatchService s, string folder, RawIconSource raw) =>
        s.PatchFolder(folder, EasyStart.IconStudio.Rendering.IconCatalog.All[0], new IconLookOptions(), raw: raw);

    [Fact]
    public void Restore_PutsBackDesktopIniOriginalAttributes()
    {
        var (service, folder, raw) = Setup();
        string ini = Path.Combine(folder, "desktop.ini");
        File.WriteAllText(ini, "[.ShellClassInfo]\r\nInfoTip=hello\r\n");
        var original = FileAttributes.Hidden | FileAttributes.Archive; // not System
        File.SetAttributes(ini, original);

        Assert.True(Patch(service, folder, raw).Success);
        Assert.True(File.GetAttributes(ini).HasFlag(FileAttributes.System));

        Assert.True(service.RestoreEntry(service.Backups.Entries[0]).Success);
        Assert.Equal(original, File.GetAttributes(ini));
    }

    [Fact]
    public void RestoreAll_ReportsEveryEntryWithItsResult()
    {
        var (service, folder, raw) = Setup();
        Assert.True(Patch(service, folder, raw).Success);
        // A folder whose desktop.ini cannot be written back (it is a directory now): that restore fails.
        string broken = Path.Combine(_t.Path, "gone");
        Directory.CreateDirectory(Path.Combine(broken, "desktop.ini"));
        var gone = new PatchBackupEntry { TargetType = PatchTargetType.Folder, TargetKey = broken, TargetDisplayName = "gone",
                                          HadDesktopIni = true, OriginalDesktopIniBase64 = Convert.ToBase64String(new byte[] { 1 }) };
        service.Backups.Entries.Add(gone);
        service.Backups.Save(); // every change reloads backups.json first (2.20.0), so the entry must be on disk

        var outcomes = service.RestoreAll();

        Assert.Equal(2, outcomes.Count);
        Assert.True(outcomes.Single(o => o.Entry.TargetKey == folder).Result.Success);
        var failed = outcomes.Single(o => o.Entry.Id == gone.Id);
        Assert.False(failed.Result.Success);
        Assert.False(string.IsNullOrWhiteSpace(failed.Result.Message));
        Assert.Contains("gone", EasyStart.IconStudio.RestoreFlow.Report(outcomes));
    }

    [Fact]
    public void MissingStoredIcon_IsFound_AndRecreatedFromTheRecordedSource()
    {
        var (service, folder, raw) = Setup();
        Assert.True(Patch(service, folder, raw).Success);
        var entry = service.Backups.Entries[0];
        Assert.Equal(raw.Path, entry.RawIconSourcePath);
        Assert.Equal(raw.Path, new BackupStore(service.Backups.BaseDataDirectory).Entries[0].RawIconSourcePath); // saved
        Assert.Empty(service.FindMissingStoredIcons());

        Directory.Delete(service.Backups.PatchedIconsDirectory, recursive: true);
        Assert.Single(service.FindMissingStoredIcons());

        Assert.True(service.RecreateStoredIcon(entry).Success);
        Assert.Equal(File.ReadAllText(raw.Path), File.ReadAllText(entry.AppliedIconPath));
        Assert.Empty(service.FindMissingStoredIcons());
    }

    [Fact]
    public void MissingStoredIcon_WithItsSourceGone_FailsWithAReason()
    {
        var (service, folder, raw) = Setup();
        Assert.True(Patch(service, folder, raw).Success);
        var entry = service.Backups.Entries[0];
        File.Delete(entry.AppliedIconPath);
        File.Delete(raw.Path);

        var result = service.RecreateStoredIcon(entry);

        Assert.False(result.Success);
        Assert.Contains(raw.Path, result.Message);
    }
}
