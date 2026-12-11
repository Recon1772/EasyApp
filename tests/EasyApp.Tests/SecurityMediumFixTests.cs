using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Views;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Patching;

namespace EasyApp.Tests;

/// <summary>
/// POLISH_Security.md Medium #3 (elevated Icon Studio helper trusts user-writable data), #5 (archives drop the
/// internet mark), #6 (Markdown preview runs HTML). Temp folders only.
/// </summary>
[Collection("PathSafetyStrict")]
public class SecurityMediumFixTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose()
    {
        PathSafety.Strict = Environment.IsPrivilegedProcess;
        // Junctions first, so deleting the temp folder never walks into their targets.
        foreach (var d in Directory.EnumerateDirectories(_t.Path, "*", SearchOption.AllDirectories).Where(d => new DirectoryInfo(d).LinkTarget != null).ToList())
        {
            File.SetAttributes(d, FileAttributes.Directory | FileAttributes.ReparsePoint); // a folder patch may have set ReadOnly
            Directory.Delete(d);
        }
        _t.Dispose();
    }

    private static void Junction(string link, string target)
    {
        var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{link}\" \"{target}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "junction not created");
    }

    // ---- #3 ---------------------------------------------------------------------------------

    private string DataDir => Path.Combine(_t.Path, "data");
    private IconPatchService NewService() => new(new BackupStore(DataDir));

    private PatchBackupEntry PatchFolder(IconPatchService s, string folder)
    {
        var raw = new RawIconSource(_t.File("pick.ico", "not really an icon"), 0);
        Assert.True(s.PatchFolder(folder, EasyStart.IconStudio.Rendering.IconCatalog.All[0], new IconLookOptions(), raw: raw).Success);
        return s.Backups.Entries[0];
    }

    private void Tamper(Action<PatchBackupEntry> change)
    {
        var store = new BackupStore(DataDir);
        change(store.Entries[0]);
        store.Save();
    }

    [Fact]
    public void Restore_RefusesToDeleteAPortableIconPathOutsideTheFolder()
    {
        var s = NewService();
        string folder = _t.Dir("a");
        PatchFolder(s, folder);
        string victim = _t.File("victim.txt", "keep me");
        Tamper(e => e.LocalPortableIconPath = victim);

        var result = NewService().RestoreEntry(new BackupStore(DataDir).Entries[0]);

        Assert.False(result.Success);
        Assert.True(File.Exists(victim));
        Assert.Single(new BackupStore(DataDir).Entries);
    }

    [Fact]
    public void Restore_RefusesDesktopIniBytesThatAreNotAnIniFile()
    {
        var s = NewService();
        string folder = _t.Dir("a");
        File.WriteAllText(Path.Combine(folder, "desktop.ini"), "[.ShellClassInfo]\r\nInfoTip=hi\r\n");
        PatchFolder(s, folder);
        string patched = File.ReadAllText(Path.Combine(folder, "desktop.ini"));
        Tamper(e => e.OriginalDesktopIniBase64 = Convert.ToBase64String(new byte[] { 0x4D, 0x5A, 0x90, 0, 3, 0 }));

        var result = NewService().RestoreEntry(new BackupStore(DataDir).Entries[0]);

        Assert.False(result.Success);
        Assert.Equal(patched, File.ReadAllText(Path.Combine(folder, "desktop.ini")));
    }

    [Fact]
    public void Restore_StillWorksForAnOrdinaryFolderPatch()
    {
        var s = NewService();
        string folder = _t.Dir("a");
        string original = "[.ShellClassInfo]\r\nInfoTip=hi\r\n";
        File.WriteAllText(Path.Combine(folder, "desktop.ini"), original);
        var entry = PatchFolder(s, folder);

        Assert.True(s.RestoreEntry(entry).Success);
        Assert.Equal(original, File.ReadAllText(Path.Combine(folder, "desktop.ini")));
    }

    [Fact]
    public void LooksLikeIni_AcceptsIniText_InAnyOfItsEncodings()
    {
        string ini = "; comment\r\n[.ShellClassInfo]\r\nIconResource=C:\\x.ico,0\r\n\r\n";
        Assert.True(PathSafety.LooksLikeIni(Encoding.Latin1.GetBytes(ini)));
        Assert.True(PathSafety.LooksLikeIni(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(ini)).ToArray()));
        Assert.True(PathSafety.LooksLikeIni(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(ini)).ToArray()));
        Assert.False(PathSafety.LooksLikeIni(Encoding.ASCII.GetBytes("@echo off\r\ndel C:\\x\r\n")));
    }

    [Fact]
    public void StartMenuShortcut_OnlyLnkInsideAStartMenuProgramsFolder()
    {
        Assert.True(PathSafety.IsStartMenuShortcut(@"C:\Users\x\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\App\App.lnk"));
        Assert.False(PathSafety.IsStartMenuShortcut(@"C:\Users\x\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\App\App.exe"));
        Assert.False(PathSafety.IsStartMenuShortcut(@"C:\Windows\System32\drivers\etc\hosts.lnk"));
    }

    [Fact]
    public void DataDir_OnlyIconStudiosFolderInAUserProfile()
    {
        Assert.True(PathSafety.IsIconStudioDataDir(BackupStore.DefaultDataDirectory));
        string users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!;
        Assert.True(PathSafety.IsIconStudioDataDir(Path.Combine(users, "Admin", @"AppData\Local\EasyStart\IconStudio")));
        Assert.False(PathSafety.IsIconStudioDataDir(_t.Path));
        Assert.False(PathSafety.IsIconStudioDataDir(@"C:\Windows\System32"));
        Assert.False(PathSafety.IsIconStudioDataDir(Path.Combine(users, @"a\b\AppData\Local\EasyStart\IconStudio")));
    }

    private static string Payload(ElevatedJob job) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(job)));

    [Fact]
    public void Helper_RefusesAnOtherDataFolder_AndCreatesNothingThere()
    {
        string other = _t.Dir("elsewhere");
        string result = Path.Combine(Path.GetTempPath(), $"EasyStart-IconStudio-{Guid.NewGuid():N}.txt");
        try
        {
            int code = Elevation.Execute(Payload(new ElevatedJob { Op = "RestoreMany", DataDir = other, ResultPath = result, Restores = new() }));
            Assert.Equal(1, code);
            Assert.Contains("Unexpected data folder", File.ReadAllText(result));
            Assert.Empty(Directory.EnumerateFileSystemEntries(other));
        }
        finally { File.Delete(result); }
    }

    [Fact]
    public void Helper_NeverWritesItsResultToAPathOfTheCallersChoosing()
    {
        string target = _t.File("important.txt", "keep");
        Assert.Equal(1, Elevation.Execute(Payload(new ElevatedJob { Op = "RestoreMany", DataDir = BackupStore.DefaultDataDirectory, ResultPath = target })));
        Assert.Equal("keep", File.ReadAllText(target));

        // Right name, but the file is already there (could be a link someone planted): not overwritten either.
        string planted = Path.Combine(_t.Path, $"EasyStart-IconStudio-{Guid.NewGuid():N}.txt");
        File.WriteAllText(planted, "planted");
        Elevation.Execute(Payload(new ElevatedJob { Op = "Nope", DataDir = _t.Path, ResultPath = planted }));
        Assert.Equal("planted", File.ReadAllText(planted));
    }

    [Fact]
    public void Links_InTheDataFolderAreFound()
    {
        string data = _t.Dir("linkdata");
        Directory.CreateDirectory(Path.Combine(data, "PatchedIcons"));
        Elevation.CheckNoLinks(data); // plain folders: fine

        Junction(Path.Combine(data, "PatchedIcons", "apps"), _t.Dir("outside"));
        Assert.True(PathSafety.GoesThroughLink(Path.Combine(data, "PatchedIcons", "apps", "x.ico")));
        Assert.Throws<InvalidDataException>(() => Elevation.CheckNoLinks(data));

        string viaLink = Path.Combine(_t.Path, "datalink");
        Junction(viaLink, _t.Dir("realdata"));
        Assert.True(PathSafety.FolderHasLink(viaLink));
        Assert.False(PathSafety.FolderHasLink(_t.Dir("realdata")));
    }

    [Fact]
    public void StrictMode_RestoreRefusesAFolderReachedThroughAJunction()
    {
        string real = _t.Dir("real");
        string link = Path.Combine(_t.Path, "link");
        Junction(link, real);
        var s = NewService();
        PatchFolder(s, link);

        PathSafety.Strict = true;
        var result = NewService().RestoreEntry(new BackupStore(DataDir).Entries[0]);

        Assert.False(result.Success);
        Assert.Contains("junction", result.Message);
    }

    // ---- #5 ---------------------------------------------------------------------------------

    private static FileJob Run(FileJob job)
    {
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "job timed out");
        return job;
    }

    private string MakeZip(bool marked)
    {
        _t.File("src\\macro.docm", "pretend macro document");
        string zip = _t[marked ? "marked.zip" : "plain.zip"];
        Assert.Equal(JobStatus.Completed, Run(ArchiveService.CreateJob(new[] { _t["src\\macro.docm"] }, zip, ArchiveFormat.Zip, 6)).Status);
        if (marked) File.WriteAllText(zip + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        return zip;
    }

    [Fact]
    public void Extract_CopiesTheArchivesInternetMark_ToEveryFile()
    {
        string zip = MakeZip(marked: true);
        string dest = _t.Dir("out");
        Assert.Equal(JobStatus.Completed, Run(ArchiveService.ExtractJob(zip, Array.Empty<string>(), "", dest, new FixedResolver(ConflictChoice.Skip))).Status);
        Assert.Contains("ZoneId=3", File.ReadAllText(Path.Combine(dest, "macro.docm") + ":Zone.Identifier"));

        string temp = ArchiveService.ExtractToTemp(zip, "macro.docm");
        Assert.Contains("ZoneId=3", File.ReadAllText(temp + ":Zone.Identifier"));
    }

    [Fact]
    public void Extract_FromAnUnmarkedArchive_AddsNoMark()
    {
        string zip = MakeZip(marked: false);
        string dest = _t.Dir("out");
        Run(ArchiveService.ExtractJob(zip, Array.Empty<string>(), "", dest, new FixedResolver(ConflictChoice.Skip)));
        Assert.False(File.Exists(Path.Combine(dest, "macro.docm") + ":Zone.Identifier"));
    }

    [Theory]
    [InlineData("a.chm")] [InlineData("a.docm")] [InlineData("a.iso")] [InlineData("a.vhdx")] [InlineData("a.search-ms")] [InlineData("a.settingcontent-ms")]
    public void RiskyTypes_AskBeforeOpening(string name) => Assert.True(FileTypes.IsExecutableOrScript(name));

    // ---- #6 ---------------------------------------------------------------------------------

    [Fact]
    public void Preview_RendersNoRawHtmlScriptsRemoteImagesOrScriptLinks()
    {
        string html = EditorWindow.SafePreviewBody(
            "# Hi\n\n<script>alert(1)</script>\n\n<img src=x onerror=alert(2)>\n\n" +
            "![remote](http://tracker.example/p.png)\n\n![data](data:image/png;base64,iVBORw0KGgo=)\n\n" +
            "[bad](javascript:alert(3)) [file](file:///C:/Windows/notepad.exe) [ok](https://example.com/)\n\n" +
            "![attr](data:image/png;base64,AA==){onerror=alert(4)}\n");

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror=\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tracker.example", html);
        Assert.DoesNotContain("href=\"javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("file:///", html);
        Assert.Contains("href=\"https://example.com/\"", html);
        Assert.Contains("src=\"data:image/png;base64,iVBORw0KGgo=\"", html);
        Assert.Contains("<h1", html);
    }
}

[CollectionDefinition("PathSafetyStrict", DisableParallelization = true)]
public class PathSafetyStrictCollection { }
