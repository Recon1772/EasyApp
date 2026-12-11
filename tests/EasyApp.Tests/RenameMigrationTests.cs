using System.IO;
using System.Text.Json;
using EasyStart.IconStudio.Models;
using IconRename = EasyStart.IconStudio.Patching.RenameMigration;
using AppRename = EasyApp.Common.RenameMigration;

namespace EasyApp.Tests;

/// <summary>The one-time move from NothingStart/NothingFiles to EasyStart/EasyFile (files only; no real registry or tasks).</summary>
public class RenameMigrationTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private string Dir(string name) { string d = Path.Combine(_t.Path, name); Directory.CreateDirectory(d); return d; }

    [Fact]
    public void RewriteExes_PointsOurOldExeAtTheNewOne()
    {
        string app = Dir("app");
        File.WriteAllText(Path.Combine(app, "EasyFile.exe"), "");
        string result = AppRename.RewriteExes($"\"{app}\\NothingFiles.exe\" \"%V\"", app)!;
        Assert.Equal($"\"{Path.Combine(app, "EasyFile.exe")}\" \"%V\"", result);
    }

    [Fact]
    public void RewriteExes_LeavesAnotherCopyAlone()
    {
        string app = Dir("app"), other = Dir("other");
        File.WriteAllText(Path.Combine(app, "EasyStart.exe"), "");
        File.WriteAllText(Path.Combine(other, "NothingStart.exe"), ""); // that copy is still installed
        Assert.Null(AppRename.RewriteExes($"{other}\\NothingStart.exe --show", app));
    }

    [Fact]
    public void RewriteExes_RepointsAnOldExeThatIsGone()
    {
        string app = Dir("app"), old = Dir("old");
        File.WriteAllText(Path.Combine(app, "EasyStart.exe"), "");
        Assert.Equal(Path.Combine(app, "EasyStart.exe") + " --show", AppRename.RewriteExes($"{old}\\NothingStart.exe --show", app));
    }

    [Fact]
    public void RewriteExes_NeedsTheNewExe()
    {
        string app = Dir("app");
        Assert.Null(AppRename.RewriteExes($"{app}\\NothingStart.exe", app));
    }

    [Theory]
    [InlineData(@"C:\Program Files\NothingStart\EasyStart.exe", true)]
    [InlineData(@"""C:\Program Files\NothingStart\easystart.EXE""", true)]
    [InlineData(@"C:\Program Files\NothingStart\NothingStart.exe", false)] // the old app
    [InlineData(@"D:\Portable\EasyStart.exe", false)]                      // another copy
    public void TaskStarts_OnlyForThisExe(string command, bool expected) =>
        Assert.Equal(expected, AppRename.TaskStarts($"<Task>\r\n<Actions><Exec>\r\n  <Command>{command}</Command>\r\n</Exec></Actions></Task>",
            @"C:\Program Files\NothingStart\EasyStart.exe"));

    [Fact]
    public void TaskStarts_ReadsEscapedPaths() =>
        Assert.True(AppRename.TaskStarts(@"<Command>D:\Tools &amp; Apps\EasyFile.exe</Command>", @"D:\Tools & Apps\EasyFile.exe"));

    [Fact]
    public void IconStudioList_MovesOnce_KeepsIconPaths_AndRemovesTheSafetyCopy()
    {
        string oldDir = Dir("NothingStart-IconStudio"), newDir = Path.Combine(_t.Path, "EasyStart-IconStudio");
        string ico = Path.Combine(oldDir, "PatchedIcons", "drives", "C.ico");
        var entries = new List<PatchBackupEntry> { new() { TargetType = PatchTargetType.Drive, TargetKey = "C", AppliedIconPath = ico } };
        File.WriteAllText(Path.Combine(oldDir, "backups.json"), JsonSerializer.Serialize(entries));

        Assert.True(IconRename.Run(oldDir, newDir));

        var moved = JsonSerializer.Deserialize<List<PatchBackupEntry>>(File.ReadAllText(Path.Combine(newDir, "backups.json")))!;
        Assert.Equal(ico, Assert.Single(moved).AppliedIconPath);
        Assert.False(File.Exists(Path.Combine(oldDir, "backups.json")));
        Assert.True(File.Exists(Path.Combine(oldDir, IconRename.DoneMarker)));
        Assert.False(File.Exists(Path.Combine(oldDir, IconRename.SafetyCopy)));
        Assert.False(IconRename.Run(oldDir, newDir)); // nothing left to move
    }

    [Fact]
    public void IconStudioList_UnreadableList_IsPutBackAndKept()
    {
        string oldDir = Dir("NothingStart-IconStudio"), newDir = Path.Combine(_t.Path, "EasyStart-IconStudio");
        File.WriteAllText(Path.Combine(oldDir, "backups.json"), "{ not json");

        Assert.False(IconRename.Run(oldDir, newDir));

        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(oldDir, "backups.json")));
        Assert.False(File.Exists(Path.Combine(newDir, "backups.json")));
        Assert.True(File.Exists(Path.Combine(oldDir, IconRename.SafetyCopy))); // kept until a move works
    }
}
