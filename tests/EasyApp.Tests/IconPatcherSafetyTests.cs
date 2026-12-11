using System.IO;
using Microsoft.Win32;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Patching;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>
/// 2.20.0 patcher safety: one change at a time, all-or-nothing batches with crash recovery, restore that never
/// overwrites a newer icon, Desktop show/hide backed up, files in use retried, icons put back by Windows found.
/// Everything runs on folders and shortcuts inside a temp folder; the show/hide test uses a made-up CLSID.
/// </summary>
public class IconPatcherSafetyTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private string DataDir => Path.Combine(_t.Path, "data");
    private IconPatchService NewService() => new(new BackupStore(DataDir));
    private RawIconSource Raw => new(_t.File("pick.ico", "not really an icon"), 0);
    private string Folder(string name) => _t.Dir(name);

    private PatchResult Patch(IconPatchService s, string folder, string? group = null) =>
        s.PatchFolder(folder, EasyStart.IconStudio.Rendering.IconCatalog.All[0], new IconLookOptions(), raw: Raw, actionGroupId: group);

    private static string Ini(string folder) => Path.Combine(folder, "desktop.ini");

    [Fact]
    public void Lock_RefusesAChangeWhileAnotherHoldsIt()
    {
        var service = NewService();
        service.LockWait = TimeSpan.Zero;
        string folder = Folder("a");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var other = new Thread(() =>
        {
            using var l = PatcherLock.TryEnter(DataDir, TimeSpan.Zero);
            held.Set();
            release.Wait();
        });
        other.Start();
        held.Wait();

        var result = Patch(service, folder);
        release.Set();
        other.Join();

        Assert.False(result.Success);
        Assert.Equal(PatcherLock.BusyMessage, result.Message);
        Assert.False(File.Exists(Ini(folder)));
        Assert.True(Patch(service, folder).Success); // free again
    }

    [Fact]
    public void Lock_ReloadsTheList_SoTwoWindowsNeverLoseEachOthersBackups()
    {
        var first = NewService();
        var second = NewService(); // loaded before the first one patches
        Assert.True(Patch(first, Folder("a")).Success);
        Assert.True(Patch(second, Folder("b")).Success);
        Assert.Equal(2, new BackupStore(DataDir).Entries.Count);
    }

    [Fact]
    public void Batch_FailingItem_PutsEveryItemBack()
    {
        var service = NewService();
        string a = Folder("a"), b = Folder("b"), broken = Folder("c");
        Directory.CreateDirectory(Ini(broken)); // writing its desktop.ini fails

        var result = service.RunBatch("test", new[] { a, b, broken }, (f, g) => Patch(service, f, g));

        Assert.False(result.Success);
        Assert.Contains("Nothing from this batch was kept", result.Message);
        Assert.False(File.Exists(Ini(a)));
        Assert.False(File.Exists(Ini(b)));
        Assert.False(new DirectoryInfo(a).Attributes.HasFlag(FileAttributes.ReadOnly));
        Assert.Empty(new BackupStore(DataDir).Entries);
        Assert.Empty(Directory.GetFiles(service.Backups.PatchedIconsDirectory, "*.ico", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(DataDir, BatchJournal.FileName)));
    }

    [Fact]
    public void Batch_FailingItem_GivesAnAlreadyPatchedItemItsPreviousIconBack()
    {
        var service = NewService();
        string a = Folder("a"), broken = Folder("c");
        Assert.True(Patch(service, a).Success);
        string firstIcon = service.Backups.Entries[0].AppliedIconPath;
        string iniAfterFirst = File.ReadAllText(Ini(a));
        Directory.CreateDirectory(Ini(broken));
        Thread.Sleep(5); // new icon names carry a millisecond stamp

        Assert.False(service.RunBatch("test", new[] { a, broken }, (f, g) => Patch(service, f, g)).Success);

        Assert.Equal(iniAfterFirst, File.ReadAllText(Ini(a)));
        Assert.True(File.Exists(firstIcon));
        Assert.Equal(firstIcon, Assert.Single(new BackupStore(DataDir).Entries).AppliedIconPath);
    }

    [Fact]
    public void Batch_Success_IsOneActionAndDeletesTheJournal()
    {
        var service = NewService();
        var result = service.RunBatch("test", new[] { Folder("a"), Folder("b") }, (f, g) => Patch(service, f, g));

        Assert.True(result.Success);
        var entries = new BackupStore(DataDir).Entries;
        Assert.Equal(2, entries.Count);
        Assert.Single(entries.Select(e => e.ActionGroupId).Distinct());
        Assert.False(File.Exists(Path.Combine(DataDir, BatchJournal.FileName)));
    }

    [Fact]
    public void UnfinishedBatch_AfterACrash_IsFoundAndUndone_KeepingEarlierPatches()
    {
        var service = NewService();
        string before = Folder("before"), during = Folder("during");
        Assert.True(Patch(service, before).Success);

        // What a crash halfway leaves: the journal, and entries carrying its group id.
        var journal = new BatchJournal
        {
            GroupId = Guid.NewGuid().ToString("N"),
            Label = "crashed batch",
            PatchedBefore = { BatchJournal.Key(PatchTargetType.Folder, before) }
        };
        journal.Save(DataDir);
        Assert.True(Patch(service, before, journal.GroupId).Success);
        Assert.True(Patch(service, during, journal.GroupId).Success);

        var found = NewService().FindUnfinishedBatch();
        Assert.NotNull(found);
        var outcomes = service.UndoUnfinishedBatch(found!);

        Assert.True(Assert.Single(outcomes).Result.Success);
        Assert.False(File.Exists(Ini(during)));
        Assert.True(File.Exists(Ini(before)));
        Assert.Equal(before, Assert.Single(new BackupStore(DataDir).Entries).TargetKey);
        Assert.Null(service.FindUnfinishedBatch());
    }

    [Fact]
    public void UnfinishedBatch_ThatChangedNothing_IsQuietlyForgotten()
    {
        Directory.CreateDirectory(DataDir);
        new BatchJournal { GroupId = "nothing-applied", Label = "x" }.Save(DataDir);
        Assert.Null(NewService().FindUnfinishedBatch());
        Assert.False(File.Exists(Path.Combine(DataDir, BatchJournal.FileName)));
        Assert.True(IconStudioLauncher.NeedsFullCheck(DataDir) == false);
    }

    [Fact]
    public void StartupCheck_LoadsIconStudio_ForALeftOverJournal()
    {
        Directory.CreateDirectory(DataDir);
        new BatchJournal { GroupId = "g", Label = "x" }.Save(DataDir);
        Assert.True(IconStudioLauncher.NeedsFullCheck(DataDir));
    }

    [Fact]
    public void Restore_LeavesAnIconThatWindowsChangedSince()
    {
        var service = NewService();
        string folder = Folder("a");
        Assert.True(Patch(service, folder).Success);
        string ini = Ini(folder);
        File.SetAttributes(ini, FileAttributes.Normal);
        File.WriteAllText(ini, "[.ShellClassInfo]\r\nIconResource=C:\\Windows\\new.dll,3\r\n");

        var result = service.RestoreEntry(service.Backups.Entries[0]);

        Assert.True(result.Success);
        Assert.Contains("changed by Windows", result.Message);
        Assert.Contains("new.dll,3", File.ReadAllText(ini));
        Assert.Empty(new BackupStore(DataDir).Entries);
    }

    [Fact]
    public void Reverted_IsFound_ReappliedOverTheNewOriginal_AndRestoreGoesBackToIt()
    {
        var service = NewService();
        string folder = Folder("a");
        Assert.True(Patch(service, folder).Success);
        string ini = Ini(folder);
        string windowsVersion = "[.ShellClassInfo]\r\nIconResource=C:\\Windows\\new.dll,3\r\n";
        File.SetAttributes(ini, FileAttributes.Normal);
        File.WriteAllText(ini, windowsVersion);

        var reverted = Assert.Single(NewService().FindRevertedPatches());
        Assert.True(service.ReapplyEntry(reverted).Success);
        Assert.Equal(true, service.IsStillApplied(service.Backups.Entries[0]));
        Assert.Empty(service.FindRevertedPatches());

        Assert.True(service.RestoreEntry(service.Backups.Entries[0]).Success);
        Assert.Equal(windowsVersion, File.ReadAllText(ini));
    }

    [Fact]
    public void Reverted_UrlShortcutRewrittenByAnUpdate_IsFound()
    {
        var service = NewService();
        string url = _t.File(@"links\site.url", "[InternetShortcut]\r\nURL=https://example.com/\r\n");
        var item = new AppShortcutTargetItem { Name = "site", ShortcutPath = url, LocationGroup = "Custom" };
        Assert.True(service.PatchAppShortcut(item, EasyStart.IconStudio.Rendering.IconCatalog.All[0], new IconLookOptions(), raw: Raw).Success);
        Assert.Empty(service.FindRevertedPatches());

        File.WriteAllText(url, "[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile=C:\\app\\new.ico\r\nIconIndex=0\r\n");

        Assert.Single(service.FindRevertedPatches());
    }

    [Fact]
    public void LnkShortcut_ReadsBackAsStillOurs_SoRestoreUndoesIt()
    {
        // Icons live under %LOCALAPPDATA% (here %TEMP%); a .lnk may store such paths differently than they were set.
        string lnk = _t["app.lnk"];
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link = shell.CreateShortcut(lnk);
        link.TargetPath = Environment.GetFolderPath(Environment.SpecialFolder.System) + @"\notepad.exe";
        link.Save();
        var service = NewService();
        var item = new AppShortcutTargetItem { Name = "app", ShortcutPath = lnk, LocationGroup = "Custom" };

        Assert.True(service.PatchAppShortcut(item, EasyStart.IconStudio.Rendering.IconCatalog.All[0], new IconLookOptions(), raw: Raw).Success);

        Assert.Equal(true, service.IsStillApplied(service.Backups.Entries[0]));
        var result = service.RestoreEntry(service.Backups.Entries[0]);
        Assert.DoesNotContain("changed by Windows", result.Message);
    }

    [Fact]
    public void FileInUse_IsRetried_ThenSucceeds()
    {
        var service = NewService();
        string folder = Folder("a");
        File.WriteAllText(Ini(folder), "[.ShellClassInfo]\r\n");
        var holder = new FileStream(Ini(folder), FileMode.Open, FileAccess.Read, FileShare.Read); // like Explorer reading it
        // Its own thread, not a thread-pool timer: on a busy CI runner the pool can start it after the retries ran out.
        var releaser = new Thread(() => { Thread.Sleep(300); holder.Dispose(); });
        releaser.Start();

        var result = Patch(service, folder);
        releaser.Join();

        Assert.True(result.Success, result.Message);
        Assert.Contains("IconResource=", File.ReadAllText(Ini(folder)));
    }

    [Fact]
    public void FileInUse_TheWholeTime_NamesTheFile_AndChangesNothing()
    {
        var service = NewService();
        string folder = Folder("a");
        File.WriteAllText(Ini(folder), "[.ShellClassInfo]\r\n");
        using (new FileStream(Ini(folder), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = Patch(service, folder);
            Assert.False(result.Success);
            Assert.Contains("in use by another program", result.Message);
        }
        Assert.Equal("[.ShellClassInfo]\r\n", File.ReadAllText(Ini(folder)));
        Assert.Empty(new BackupStore(DataDir).Entries);
    }

    [Fact]
    public void FolderNeedsAdmin_IsFalseForAWritableFolder_AndLeavesNoFile()
    {
        string folder = Folder("a");
        Assert.False(IconPatchService.FolderNeedsAdmin(folder));
        Assert.Empty(Directory.GetFileSystemEntries(folder));
    }

    [Fact]
    public void DesktopShowHide_IsBackedUp_AndRestoreAllPutsItBack()
    {
        // A made-up CLSID: Windows has no such Desktop icon, so only this test's own value is written and removed.
        string clsid = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
        var service = NewService();
        try
        {
            Assert.True(service.SetDesktopIconVisibility(clsid, visible: false, "Test icon").Success);
            Assert.True(service.SetDesktopIconVisibility(clsid, visible: true, "Test icon").Success);
            using (var k = Registry.CurrentUser.OpenSubKey(key))
                Assert.Equal(0, k!.GetValue(clsid));
            var entry = Assert.Single(new BackupStore(DataDir).Entries);
            Assert.Equal(PatchTargetType.DesktopVisibility, entry.TargetType);
            Assert.False(entry.HadRegistryValue); // the original before the first change: not set

            Assert.All(service.RestoreAll(), o => Assert.True(o.Result.Success, o.Result.Message));
            using (var k = Registry.CurrentUser.OpenSubKey(key))
                Assert.Null(k?.GetValue(clsid));
        }
        finally
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, writable: true);
            k?.DeleteValue(clsid, throwOnMissingValue: false);
        }
    }
}
