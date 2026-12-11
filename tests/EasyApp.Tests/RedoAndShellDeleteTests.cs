using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Undo;
using EasyFile.ViewModels;

namespace EasyApp.Tests;

/// <summary>Redo (Ctrl+Y) for rename, move, delete and new folder; Del / Shift+Del / rename through the shell.</summary>
public class RedoAndShellDeleteTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly FakeRecycleBin _bin;
    private readonly RealFileSystem _fs;
    private readonly UndoManager _undo;

    public RedoAndShellDeleteTests()
    {
        ShellFileOperation.ShowUi = false;
        _bin = new FakeRecycleBin(Path.Combine(_t.Path, "_bin"));
        _fs = new RealFileSystem(_bin);
        _undo = new UndoManager(_fs);
    }

    public void Dispose() => _t.Dispose();

    private static void Ok(UndoResult r) => Assert.True(r.Success && r.Problems.Count == 0, r.Message + " " + string.Join(";", r.Problems));

    // ---- redo -------------------------------------------------------------------------------

    [Fact]
    public void Rename_undo_redo_undo()
    {
        string a = _t.File("a.txt", "x");
        _fs.Move(a, _t["b.txt"]);
        _undo.Push(new RenameUndo(a, _t["b.txt"]));
        Ok(_undo.Undo());
        Assert.True(File.Exists(a));
        Assert.True(_undo.CanRedo);
        Assert.Contains("rename", _undo.NextRedoDescription);
        Ok(_undo.Redo());
        Assert.True(File.Exists(_t["b.txt"]) && !File.Exists(a));
        Assert.False(_undo.CanRedo);
        Ok(_undo.Undo());
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void Move_redo_recycles_what_it_had_replaced_again()
    {
        _t.File("src\\a.txt", "new");
        _t.File("dst\\a.txt", "old");
        var job = ShellFileOperationTests.RunJob(ShellCopyJob.Create(new[] { _t["src\\a.txt"] }, _t["dst"],
            new CopyOptions { Move = true }, new FixedResolver(ConflictChoice.Replace), _fs));
        _undo.Push(job.UndoEntry!);
        Ok(_undo.Undo());
        Assert.Equal("new", File.ReadAllText(_t["src\\a.txt"]));
        Assert.Equal("old", File.ReadAllText(_t["dst\\a.txt"]));

        Ok(_undo.Redo());
        Assert.False(File.Exists(_t["src\\a.txt"]));
        Assert.Equal("new", File.ReadAllText(_t["dst\\a.txt"]));

        Ok(_undo.Undo());
        Assert.Equal("old", File.ReadAllText(_t["dst\\a.txt"]));
        Assert.Equal("new", File.ReadAllText(_t["src\\a.txt"]));
    }

    [Fact]
    public void Delete_redo_sends_the_items_to_the_bin_again()
    {
        string a = _t.File("a.txt");
        var job = ShellFileOperationTests.RunJob(DeleteJobs.Recycle(new[] { a }, _fs));
        _undo.Push(job.UndoEntry!);
        Ok(_undo.Undo());
        Assert.True(File.Exists(a));
        Ok(_undo.Redo());
        Assert.False(File.Exists(a));
        Ok(_undo.Undo());
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void New_folder_redo_makes_it_again_and_one_with_content_comes_back_from_the_bin()
    {
        string empty = _t.Dir("New folder");
        _undo.Push(new CreateUndo(empty, true));
        Ok(_undo.Undo());
        Assert.False(Directory.Exists(empty));
        Ok(_undo.Redo());
        Assert.True(Directory.Exists(empty));

        string full = _t.Dir("Full");
        _undo.Push(new CreateUndo(full, true));
        _t.File("Full\\inside.txt", "keep");
        Ok(_undo.Undo());
        Assert.False(Directory.Exists(full));
        Ok(_undo.Redo());
        Assert.Equal("keep", File.ReadAllText(_t["Full\\inside.txt"]));
    }

    [Fact]
    public void A_new_action_ends_redo_and_a_partial_undo_gives_none()
    {
        string a = _t.File("a.txt");
        _fs.Move(a, _t["b.txt"]);
        _undo.Push(new RenameUndo(a, _t["b.txt"]));
        Ok(_undo.Undo());
        Assert.True(_undo.CanRedo);
        _undo.Push(new CreateUndo(_t.Dir("x"), true));
        Assert.False(_undo.CanRedo);

        // Undo of a delete where one item is not in the bin: partly done, nothing to redo.
        string c = _t.File("c.txt");
        _bin.Recycle(new[] { c }, out _);
        _undo.Push(new RecycleUndo(new[] { c, _t["never.txt"] }, DateTime.UtcNow.AddSeconds(-1)));
        var r = _undo.Undo();
        Assert.NotEmpty(r.Problems);
        Assert.False(_undo.CanRedo);
        Assert.Equal("Nothing to redo.", _undo.Redo().Message);
    }

    [Fact]
    public void Redo_refuses_to_overwrite()
    {
        string a = _t.File("a.txt");
        _fs.Move(a, _t["b.txt"]);
        _undo.Push(new RenameUndo(a, _t["b.txt"]));
        Ok(_undo.Undo());
        _t.File("b.txt", "someone else's");
        var r = _undo.Redo();
        Assert.False(r.Success);
        Assert.Equal("someone else's", File.ReadAllText(_t["b.txt"]));
        Assert.True(File.Exists(a));
    }

    // ---- shell delete and rename ------------------------------------------------------------

    [Fact]
    public void Shift_delete_removes_read_only_files_and_keeps_a_junctions_target()
    {
        _t.File("target\\keep.txt", "keep");
        _t.File("del\\ro.txt", "ro");
        File.SetAttributes(_t["del\\ro.txt"], FileAttributes.ReadOnly);
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{_t["del\\junc"]}\" \"{_t["target"]}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(_t["del\\junc"]));

        var job = ShellFileOperationTests.RunJob(DeleteJobs.Permanent(new[] { _t["del"] }));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.False(Directory.Exists(_t["del"]));
        Assert.Equal("keep", File.ReadAllText(_t["target\\keep.txt"]));
    }

    [Fact]
    public void Del_with_the_real_bin_goes_through_the_shell_and_undo_restores()
    {
        if (!WindowsRecycleBin.DriveHasRecycleBin(_t.Path, out _)) return; // temp on a drive with no bin
        string f = _t.File($"nf-shell-bin-{Guid.NewGuid():N}.txt", "restore me");
        try
        {
            var job = ShellFileOperationTests.RunJob(DeleteJobs.Recycle(new[] { f }));
            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.False(File.Exists(f));
            Assert.Contains(WindowsRecycleBin.Instance.List(), i => string.Equals(i.OriginalPath, f, StringComparison.OrdinalIgnoreCase));
            var undo = new UndoManager(RealFileSystem.Instance);
            undo.Push(job.UndoEntry!);
            Ok(undo.Undo());
            Assert.Equal("restore me", File.ReadAllText(f));
        }
        finally
        {
            foreach (var i in WindowsRecycleBin.Instance.List().Where(i => string.Equals(i.OriginalPath, f, StringComparison.OrdinalIgnoreCase)))
                WindowsRecycleBin.DeletePermanently(i, out _);
        }
    }

    [Fact]
    public void Del_refuses_an_item_the_bin_cant_take()
    {
        string deep = _t.Dir(string.Join("\\", Enumerable.Repeat(new string('d', 60), 4)));
        string f = Path.Combine(deep, "long-enough-to-pass-260.txt");
        File.WriteAllText(PathParser.ToLongPath(f), "x");
        var job = ShellFileOperationTests.RunJob(DeleteJobs.Recycle(new[] { f }));
        Assert.True(File.Exists(PathParser.ToLongPath(f)));
        Assert.Contains(job.Errors, e => e.Message.Contains("260"));
    }

    [Fact]
    public void Rename_through_the_shell_with_unicode_and_case_only_and_undo()
    {
        string a = _t.File("a.txt", "x");
        var job = ShellFileOperationTests.RunJob(MainViewModel.RenameJob(a, "Ünïcode ✓.txt"));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.True(File.Exists(_t["Ünïcode ✓.txt"]));

        var caseOnly = ShellFileOperationTests.RunJob(MainViewModel.RenameJob(_t["Ünïcode ✓.txt"], "ÜNÏCODE ✓.txt"));
        Assert.Equal(JobStatus.Completed, caseOnly.Status);
        Assert.Contains("ÜNÏCODE ✓.txt", Directory.GetFiles(_t.Path).Select(Path.GetFileName));

        _undo.Push(job.UndoEntry!);
        _undo.Push(caseOnly.UndoEntry!);
        Ok(_undo.Undo());
        Ok(_undo.Undo());
        Assert.Contains("a.txt", Directory.GetFiles(_t.Path).Select(Path.GetFileName));
    }

    [Fact]
    public void Rename_of_a_file_in_use_says_so()
    {
        string a = _t.File("busy.txt", "x");
        using var hold = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None);
        var job = ShellFileOperationTests.RunJob(MainViewModel.RenameJob(a, "other.txt"));
        Assert.NotEqual(JobStatus.Completed, job.Status);
        Assert.Contains(job.Errors, e => e.Message.Contains("in use", StringComparison.OrdinalIgnoreCase));
        Assert.Null(job.UndoEntry);
    }
}
