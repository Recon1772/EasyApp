using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Undo;

namespace EasyApp.Tests;

public class UndoTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly FakeRecycleBin _bin;
    private readonly RealFileSystem _fs;
    private readonly UndoManager _undo;

    public UndoTests()
    {
        _bin = new FakeRecycleBin(Path.Combine(_t.Path, "_bin"));
        _fs = new RealFileSystem(_bin);
        _undo = new UndoManager(_fs);
    }

    public void Dispose() => _t.Dispose();

    private static void RunJob(FileJob job)
    {
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)), "job timed out");
    }

    [Fact]
    public void Next_shows_the_step_undo_would_reverse()
    {
        Assert.Null(_undo.Next);
        _undo.Push(new RenameUndo(_t["a"], _t["b"]));
        Assert.IsType<RenameUndo>(_undo.Next);
        _undo.Push(new CreateUndo(_t["c"], false));
        Assert.IsType<CreateUndo>(_undo.Next);
    }

    [Fact]
    public void Undo_rename()
    {
        string a = _t.File("a.txt", "A");
        _fs.Move(a, _t["b.txt"]);
        _undo.Push(new RenameUndo(a, _t["b.txt"]));
        var r = _undo.Undo();
        Assert.True(r.Success, r.Message);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(_t["b.txt"]));
        Assert.False(_undo.CanUndo);
    }

    [Fact]
    public void Undo_rename_refuses_to_overwrite()
    {
        string a = _t.File("a.txt", "A");
        _fs.Move(a, _t["b.txt"]);
        _undo.Push(new RenameUndo(a, _t["b.txt"]));
        _t.File("a.txt", "new file with the old name");
        var r = _undo.Undo();
        Assert.False(r.Success);
        Assert.Equal("new file with the old name", File.ReadAllText(a));
        Assert.True(File.Exists(_t["b.txt"]));
    }

    [Fact]
    public void Undo_new_folder_removes_only_if_empty_else_recycles()
    {
        string d = _t.Dir("New folder");
        _undo.Push(new CreateUndo(d, true));
        Assert.True(_undo.Undo().Success);
        Assert.False(Directory.Exists(d));

        string d2 = _t.Dir("New folder 2");
        File.WriteAllText(Path.Combine(d2, "keep.txt"), "x");
        _undo.Push(new CreateUndo(d2, true));
        Assert.True(_undo.Undo().Success);
        Assert.False(Directory.Exists(d2));
        Assert.Equal(1, _bin.Count); // content went to the bin, not destroyed
    }

    [Fact]
    public void Undo_recycle_delete_restores()
    {
        string a = _t.File("sub\\a.txt", "A");
        string d = _t.Dir("folder");
        _t.File("folder\\inner.txt", "I");
        var job = DeleteJobs.Recycle(new[] { a, d }, _fs);
        RunJob(job);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.False(File.Exists(a));
        Assert.False(Directory.Exists(d));
        _undo.Push(job.UndoEntry!);
        var r = _undo.Undo();
        Assert.True(r.Success, r.Message);
        Assert.Equal("A", File.ReadAllText(a));
        Assert.Equal("I", File.ReadAllText(Path.Combine(d, "inner.txt")));
    }

    [Fact]
    public void Undo_copy_recycles_copies_and_restores_replaced()
    {
        string src = _t.Dir("src");
        string dst = _t.Dir("dst");
        _t.File("src\\one.txt", "new one");
        _t.File("src\\two.txt", "two");
        _t.File("dst\\one.txt", "old one");
        var job = CopyEngine.CreateJob(new[] { Path.Combine(src, "one.txt"), Path.Combine(src, "two.txt") }, dst,
            new CopyOptions(), new FixedResolver(ConflictChoice.Replace), _fs);
        RunJob(job);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("new one", File.ReadAllText(Path.Combine(dst, "one.txt")));
        _undo.Push(job.UndoEntry!);
        var r = _undo.Undo();
        Assert.True(r.Success, r.Message + string.Join(";", r.Problems));
        Assert.Equal("old one", File.ReadAllText(Path.Combine(dst, "one.txt")));
        Assert.False(File.Exists(Path.Combine(dst, "two.txt")));
        Assert.True(File.Exists(Path.Combine(src, "two.txt"))); // sources untouched
    }

    [Fact]
    public void Undo_move_puts_everything_back_including_merged_folders()
    {
        _t.File("left\\data\\a.txt", "A");
        _t.File("left\\data\\deep\\b.txt", "B");
        _t.File("right\\data\\existing.txt", "E"); // forces a merge, not a fast rename
        var job = CopyEngine.CreateJob(new[] { _t["left\\data"] }, _t["right"], new CopyOptions { Move = true },
            new FixedResolver(ConflictChoice.Skip), _fs);
        RunJob(job);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.False(Directory.Exists(_t["left\\data"]));
        Assert.True(File.Exists(_t["right\\data\\deep\\b.txt"]));
        _undo.Push(job.UndoEntry!);
        var r = _undo.Undo();
        Assert.True(r.Success, r.Message + string.Join(";", r.Problems));
        Assert.Equal("A", File.ReadAllText(_t["left\\data\\a.txt"]));
        Assert.Equal("B", File.ReadAllText(_t["left\\data\\deep\\b.txt"]));
        Assert.True(File.Exists(_t["right\\data\\existing.txt"]));
        Assert.False(Directory.Exists(_t["right\\data\\deep"]));
    }

    [Fact]
    public void Undo_is_last_in_first_out()
    {
        string a = _t.File("a.txt");
        _fs.Move(a, _t["b.txt"]);
        _undo.Push(new RenameUndo(a, _t["b.txt"]));
        _fs.Move(_t["b.txt"], _t["c.txt"]);
        _undo.Push(new RenameUndo(_t["b.txt"], _t["c.txt"]));
        Assert.Contains("c.txt", _undo.NextDescription);
        _undo.Undo();
        Assert.True(File.Exists(_t["b.txt"]));
        _undo.Undo();
        Assert.True(File.Exists(a));
    }
}
