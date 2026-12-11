using EasyFile.Core;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Undo;

namespace EasyApp.Tests;

/// <summary>
/// Copy / move / delete / rename through Windows' file operation engine, on real temp folders, with Windows'
/// windows turned off (errors come back as results, never as a dialog that would hang the test).
/// </summary>
public class ShellFileOperationTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly FakeRecycleBin _bin;
    private readonly RealFileSystem _fs;

    public ShellFileOperationTests()
    {
        ShellFileOperation.ShowUi = false;
        _bin = new FakeRecycleBin(Path.Combine(_t.Path, "_bin"));
        _fs = new RealFileSystem(_bin);
    }

    public void Dispose() => _t.Dispose();

    internal static FileJob RunJob(FileJob job)
    {
        var q = new FileOperationQueue(1); // STA worker, like the app's
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "job did not finish");
        q.Shutdown();
        return job;
    }

    private FileJob Copy(string[] src, string dst, bool move = false, ConflictChoice choice = ConflictChoice.Cancel, bool verify = false) =>
        RunJob(ShellCopyJob.Create(src, dst, new CopyOptions { Move = move, Verify = verify }, new FixedResolver(choice), _fs));

    private static string Errors(FileJob j) => string.Join(" | ", j.Errors.Select(e => e.Path + ": " + e.Message));

    [Fact]
    public void Copies_a_file_and_a_folder_with_unicode_names_and_verify()
    {
        _t.File("src\\日本語 ✓ ñ.txt", "uni");
        _t.File("src\\folder ü\\inner €.txt", "in");
        _t.Dir("dst");
        var job = Copy(new[] { _t["src\\日本語 ✓ ñ.txt"], _t["src\\folder ü"] }, _t["dst"], verify: true);
        Assert.True(job.Status == JobStatus.Completed, Errors(job));
        Assert.Equal("uni", File.ReadAllText(_t["dst\\日本語 ✓ ñ.txt"]));
        Assert.Equal("in", File.ReadAllText(_t["dst\\folder ü\\inner €.txt"]));
        Assert.True(File.Exists(_t["src\\日本語 ✓ ñ.txt"]));
        Assert.IsType<CopyUndo>(job.UndoEntry);
    }

    [Fact]
    public void Move_then_undo_puts_everything_back()
    {
        _t.File("src\\a.txt", "a");
        _t.File("src\\d\\b.txt", "b");
        _t.Dir("dst");
        var job = Copy(new[] { _t["src\\a.txt"], _t["src\\d"] }, _t["dst"], move: true);
        Assert.True(job.Status == JobStatus.Completed, Errors(job));
        Assert.False(File.Exists(_t["src\\a.txt"]));
        Assert.Equal("b", File.ReadAllText(_t["dst\\d\\b.txt"]));

        var undo = new UndoManager(_fs);
        undo.Push(job.UndoEntry!);
        var r = undo.Undo();
        Assert.True(r.Success, r.Message + string.Join(";", r.Problems));
        Assert.Equal("a", File.ReadAllText(_t["src\\a.txt"]));
        Assert.Equal("b", File.ReadAllText(_t["src\\d\\b.txt"]));
    }

    [Fact]
    public void Copy_into_the_same_folder_makes_a_copy_with_a_new_name()
    {
        string f = _t.File("a.txt", "a");
        var job = Copy(new[] { f }, _t.Path);
        Assert.True(job.Status == JobStatus.Completed, Errors(job));
        Assert.Equal(2, Directory.GetFiles(_t.Path, "a*.txt").Length);
    }

    [Fact]
    public void Replace_sends_the_old_file_to_the_bin_and_undo_brings_it_back()
    {
        _t.File("src\\a.txt", "new");
        _t.File("dst\\a.txt", "old");
        var job = Copy(new[] { _t["src\\a.txt"] }, _t["dst"], choice: ConflictChoice.Replace);
        Assert.True(job.Status == JobStatus.Completed, Errors(job));
        Assert.Equal("new", File.ReadAllText(_t["dst\\a.txt"]));
        Assert.Equal(1, _bin.Count);

        var undo = new UndoManager(_fs);
        undo.Push(job.UndoEntry!);
        var r = undo.Undo();
        Assert.True(r.Success, r.Message + string.Join(";", r.Problems));
        Assert.Equal("old", File.ReadAllText(_t["dst\\a.txt"]));
    }

    [Fact]
    public void Skip_and_keep_both()
    {
        _t.File("src\\a.txt", "new");
        _t.File("dst\\a.txt", "old");
        var skip = Copy(new[] { _t["src\\a.txt"] }, _t["dst"], choice: ConflictChoice.Skip);
        Assert.Equal(JobStatus.Completed, skip.Status);
        Assert.Equal("old", File.ReadAllText(_t["dst\\a.txt"]));
        Assert.Single(Directory.GetFiles(_t["dst"]));

        var both = Copy(new[] { _t["src\\a.txt"] }, _t["dst"], choice: ConflictChoice.KeepBoth);
        Assert.True(both.Status == JobStatus.Completed, Errors(both));
        Assert.Equal("old", File.ReadAllText(_t["dst\\a.txt"]));
        Assert.Equal(2, Directory.GetFiles(_t["dst"]).Length);
        Assert.Equal(0, _bin.Count);
    }

    [Fact]
    public void Folder_merge_asks_only_about_the_clash_inside()
    {
        _t.File("src\\d\\same.txt", "new");
        _t.File("src\\d\\only-new.txt", "n");
        _t.File("dst\\d\\same.txt", "old");
        _t.File("dst\\d\\only-old.txt", "o");
        var resolver = new FixedResolver(ConflictChoice.Skip);
        var job = RunJob(ShellCopyJob.Create(new[] { _t["src\\d"] }, _t["dst"], new CopyOptions(), resolver, _fs));
        Assert.True(job.Status == JobStatus.Completed, Errors(job));
        Assert.Equal(1, resolver.Calls);
        Assert.Equal("old", File.ReadAllText(_t["dst\\d\\same.txt"]));
        Assert.Equal("n", File.ReadAllText(_t["dst\\d\\only-new.txt"]));
        Assert.True(File.Exists(_t["dst\\d\\only-old.txt"]));
    }

    [Fact]
    public void Merge_move_removes_the_emptied_source_folder()
    {
        _t.File("src\\d\\x.txt", "x");
        _t.File("dst\\d\\y.txt", "y");
        var job = Copy(new[] { _t["src\\d"] }, _t["dst"], move: true);
        Assert.True(job.Status == JobStatus.Completed, Errors(job));
        Assert.False(Directory.Exists(_t["src\\d"]));
        Assert.Equal("x", File.ReadAllText(_t["dst\\d\\x.txt"]));
    }

    [Fact]
    public void A_file_in_use_gives_a_clear_message_and_stays()
    {
        string f = _t.File("src\\locked.txt", "l");
        _t.Dir("dst");
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var job = Copy(new[] { f }, _t["dst"], move: true);
            Assert.NotEqual(JobStatus.Completed, job.Status);
            Assert.Contains(job.Errors, e => e.Message.Contains("in use", StringComparison.OrdinalIgnoreCase));
        }
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void A_path_over_260_characters_copies_or_says_why()
    {
        string deep = _t.Dir(string.Join("\\", Enumerable.Repeat(new string('d', 50), 5)));
        string f = Path.Combine(deep, "long-name-file.txt");
        File.WriteAllText(PathParser.ToLongPath(f), "deep");
        Assert.True(f.Length > 260);
        _t.Dir("dst");
        var job = Copy(new[] { f }, _t["dst"]);
        if (job.Status == JobStatus.Completed) Assert.Equal("deep", File.ReadAllText(_t["dst\\long-name-file.txt"]));
        else Assert.Contains(job.Errors, e => e.Message.Length > 0 && !e.Message.StartsWith("Exception"));
    }

    [Fact]
    public void Cancel_before_the_copy_stops_and_keeps_the_target_empty()
    {
        _t.File("src\\a.txt", "a");
        _t.File("dst\\a.txt", "old");
        var job = Copy(new[] { _t["src\\a.txt"] }, _t["dst"], choice: ConflictChoice.Cancel);
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal("old", File.ReadAllText(_t["dst\\a.txt"]));
    }

    [Fact]
    public void Missing_destination_fails_with_a_message()
    {
        string f = _t.File("a.txt");
        var job = Copy(new[] { f }, _t["nope"]);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("does not exist", job.Errors[0].Message);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070005), "Access denied")]
    [InlineData(unchecked((int)0x80070020), "in use")]
    [InlineData(unchecked((int)0x800700CE), "too long")]
    [InlineData(unchecked((int)0x8007016A), "not running")]
    [InlineData(unchecked((int)0x80070184), "no network")]
    [InlineData(unchecked((int)0x80070187), "cloud sync app is using")]
    [InlineData(unchecked((int)0x80270028), "in use")]
    [InlineData(unchecked((int)0x80270002), "Administrator")]
    public void Error_codes_read_like_sentences(int hr, string expected)
    {
        string text = ErrorText.FromHResult(hr, @"C:\x\file.txt");
        Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("file.txt", text);
    }

    [Fact]
    public void Unknown_codes_still_get_windows_text_and_the_code() =>
        Assert.Contains("0x80070057", ErrorText.FromHResult(unchecked((int)0x80070057), null));
}
