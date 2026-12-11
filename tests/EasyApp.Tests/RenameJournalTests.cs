using System.Diagnostics;
using System.Runtime.CompilerServices;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Rename;
using EasyFile.Core.Tools;
using EasyFile.Core.Undo;

namespace EasyApp.Tests;

internal static class RenameJournalSetup
{
    // Every rename on the real file system writes a journal: keep the tests' journals out of the real data folder.
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void UseTempJournalFolder() =>
        RenameJournal.FolderOverride = Path.Combine(Path.GetTempPath(), "nf-tests", "rename-journal");
}

public class RenameJournalTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    /// <summary>Journals of this test only (other tests rename in parallel).</summary>
    private List<RenameLeftover> Mine() =>
        RenameJournal.FindLeftovers().Where(l => l.Items[0].Old.StartsWith(_t.Path, StringComparison.OrdinalIgnoreCase)).ToList();

    private List<string> Names() => Directory.GetFileSystemEntries(_t.Path).Select(Path.GetFileName).OrderBy(n => n).ToList()!;

    /// <summary>Starts a swap a.txt ↔ b.txt by hand, the way Apply does, and returns its journal and temp names.</summary>
    private (RenameJournal J, string TempA, string TempB) StartSwap()
    {
        string a = _t.File("a.txt", "A"), b = _t.File("b.txt", "B");
        string ta = _t["~nf-aaaa.tmp"], tb = _t["~nf-bbbb.tmp"];
        var j = RenameJournal.Begin(new[] { new RenameJournalItem(a, ta, b), new RenameJournalItem(b, tb, a) });
        return (j, ta, tb);
    }

    [Fact]
    public void Finished_batch_leaves_no_journal()
    {
        string a = _t.File("a.txt", "A"), b = _t.File("b.txt", "B");
        BatchRename.Apply(new List<RenamePreview> { new(a, "a.txt", "b.txt", null), new(b, "b.txt", "a.txt", null) });
        Assert.Equal("B", File.ReadAllText(a));
        Assert.Empty(Mine());
    }

    [Fact]
    public void Journal_in_use_is_not_a_leftover()
    {
        var (j, _, _) = StartSwap();
        Assert.Empty(Mine());
        j.Dispose();
        File.Delete(Assert.Single(Mine()).File);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Crash_during_first_step_can_be_finished_or_undone(bool finish)
    {
        var (j, ta, _) = StartSwap();
        File.Move(_t["a.txt"], ta); // killed after one of the moves to temp names
        j.Dispose();

        var left = Assert.Single(Mine());
        Assert.Equal(2, left.Items.Count);
        var r = RenameJournal.Recover(left.File, finish);
        Assert.Empty(r.Problems);
        Assert.Equal(finish ? "B" : "A", File.ReadAllText(_t["a.txt"]));
        Assert.Equal(finish ? "A" : "B", File.ReadAllText(_t["b.txt"]));
        Assert.Equal(new[] { "a.txt", "b.txt" }, Names());
        Assert.Empty(Mine());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Crash_during_second_step_can_be_finished_or_undone(bool finish)
    {
        var (j, ta, tb) = StartSwap();
        File.Move(_t["a.txt"], ta);
        File.Move(_t["b.txt"], tb);
        j.MarkPhase2();
        File.Move(ta, _t["b.txt"]); // killed before the last move
        j.Dispose();

        var r = RenameJournal.Recover(Assert.Single(Mine()).File, finish);
        Assert.Empty(r.Problems);
        Assert.Equal(finish ? "B" : "A", File.ReadAllText(_t["a.txt"]));
        Assert.Equal(finish ? "A" : "B", File.ReadAllText(_t["b.txt"]));
        Assert.Equal(new[] { "a.txt", "b.txt" }, Names());
    }

    [Fact]
    public void Taken_name_is_reported_and_the_item_keeps_a_name()
    {
        var (j, ta, _) = StartSwap();
        File.Move(_t["a.txt"], ta);
        j.Dispose();
        _t.File("a.txt", "someone else"); // the old name was taken meanwhile

        var r = RenameJournal.Recover(Assert.Single(Mine()).File, finish: false);
        Assert.Single(r.Problems);
        Assert.Equal("someone else", File.ReadAllText(_t["a.txt"]));
        Assert.Equal("B", File.ReadAllText(_t["b.txt"]));
        Assert.Equal("A", File.ReadAllText(_t["~nf-aaaa.tmp"]));
    }

    /// <summary>Real moves, except the ones listed, which fail.</summary>
    private sealed class FailingFs(params string[] failTo) : IFileSystem
    {
        private readonly IFileSystem _real = RealFileSystem.Instance;
        public bool FileExists(string path) => _real.FileExists(path);
        public bool DirectoryExists(string path) => _real.DirectoryExists(path);
        public void Move(string from, string to)
        {
            if (failTo.Contains(to, StringComparer.OrdinalIgnoreCase)) throw new IOException("refused " + to);
            _real.Move(from, to);
        }
        public void DeleteEmptyDirectory(string path) => _real.DeleteEmptyDirectory(path);
        public void CreateDirectory(string path) => _real.CreateDirectory(path);
        public IRecycleBin RecycleBin => _real.RecycleBin;
    }

    [Fact]
    public void Failed_rollback_keeps_the_journal_and_undo_recovers()
    {
        string a = _t.File("a.txt", "A"), b = _t.File("b.txt", "B");
        var previews = new List<RenamePreview> { new(a, "a.txt", "a2.txt", null), new(b, "b.txt", "b2.txt", null) };
        // b → b2 fails, and so does putting a2 back to a.
        var fs = new FailingFs(_t["b2.txt"], a);
        Assert.Throws<RenameIncompleteException>(() => BatchRename.Apply(previews, fs, journal: true));
        Assert.Equal(new[] { "a2.txt", "b.txt" }, Names());

        var r = RenameJournal.Recover(Assert.Single(Mine()).File, finish: false);
        Assert.Empty(r.Problems);
        Assert.Equal(new[] { "a.txt", "b.txt" }, Names());
        Assert.Empty(Mine());
    }

    [Fact]
    public void Full_rollback_leaves_no_journal()
    {
        string a = _t.File("a.txt"), b = _t.File("b.txt");
        var previews = new List<RenamePreview> { new(a, "a.txt", "a2.txt", null), new(b, "b.txt", "b2.txt", null) };
        Assert.Throws<IOException>(() => BatchRename.Apply(previews, new FailingFs(_t["b2.txt"]), journal: true));
        Assert.Equal(new[] { "a.txt", "b.txt" }, Names());
        Assert.Empty(Mine());
    }
}

public class DuplicateSameFileTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private string Junction(string name, string target)
    {
        string link = _t[name];
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link));
        return link;
    }

    [Fact]
    public void One_file_seen_through_two_paths_is_not_its_own_duplicate()
    {
        string d = _t.Dir("d");
        _t.File("d\\one.txt", "same content");
        string link = Junction("link", d);

        Assert.Empty(DuplicateFinder.Find(new[] { d, link }, 1, false, null, CancellationToken.None));

        _t.File("d\\two.txt", "same content"); // a real copy
        var g = Assert.Single(DuplicateFinder.Find(new[] { d, link }, 1, false, null, CancellationToken.None));
        Assert.Equal(2, g.Files.Count);
    }

    [Fact]
    public void Delete_is_skipped_when_the_kept_copy_changed_or_is_gone()
    {
        string one = _t.File("one.txt", "same content"), two = _t.File("two.txt", "same content");
        var groups = DuplicateFinder.Find(new[] { _t.Path }, 1, false, null, CancellationToken.None);

        var ok = DuplicateFinder.CheckBeforeDelete(groups, new[] { two });
        Assert.Equal(new[] { two }, ok.Delete);
        Assert.Empty(ok.Problems);

        File.WriteAllText(one, "edited content"); // same size, different bytes
        var changed = DuplicateFinder.CheckBeforeDelete(groups, new[] { two });
        Assert.Empty(changed.Delete);
        Assert.Single(changed.Problems);

        File.Delete(one);
        Assert.Empty(DuplicateFinder.CheckBeforeDelete(groups, new[] { two }).Delete);
    }

    [Fact]
    public void Kept_copy_through_another_path_does_not_count()
    {
        string d = _t.Dir("d");
        string one = _t.File("d\\one.txt", "same content");
        _t.File("e\\copy.txt", "same content");
        string link = Junction("link", d);
        string hash = Assert.Single(DuplicateFinder.Find(new[] { d, _t["e"] }, 1, false, null, CancellationToken.None)).Hash;
        // An old scan that listed the same file twice: "keeping" it through the junction must not allow deleting it.
        var g = new DuplicateGroup(hash, 12, new[] { new DuplicateFile(one, 12, DateTime.Now), new DuplicateFile(Path.Combine(link, "one.txt"), 12, DateTime.Now) });
        var r = DuplicateFinder.CheckBeforeDelete(new[] { g }, new[] { one });
        Assert.Empty(r.Delete);
    }
}

public class PartialRecycleTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public void Items_moved_before_the_bin_failed_are_in_the_undo_step()
    {
        var bin = new FakeRecycleBin(Path.Combine(_t.Path, "_bin"));
        var fs = new RealFileSystem(bin);
        string a = _t.File("a.txt", "A"), c = _t.File("c.txt", "C");
        // The fake bin moves items in order and fails at the missing one: a is already in the bin then.
        var job = DeleteJobs.Recycle(new[] { a, _t["missing.txt"], c }, fs);
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)));

        var undo = Assert.IsType<RecycleUndo>(job.UndoEntry);
        Assert.Equal(new[] { a }, undo.Paths);
        Assert.True(undo.Undo(fs).Success);
        Assert.Equal("A", File.ReadAllText(a));
    }
}
