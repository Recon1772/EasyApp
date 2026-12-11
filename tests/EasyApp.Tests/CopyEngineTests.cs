using EasyFile.Core.IO;
using EasyFile.Core.Operations;

namespace EasyApp.Tests;

public class CopyEngineTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly RealFileSystem _fs;

    public CopyEngineTests() { _fs = new RealFileSystem(new FakeRecycleBin(Path.Combine(_t.Path, "_bin"))); }
    public void Dispose() => _t.Dispose();

    private FileJob Run(IReadOnlyList<string> src, string dst, CopyOptions o, IConflictResolver r)
    {
        var job = CopyEngine.CreateJob(src, dst, o, r, _fs);
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)));
        return job;
    }

    [Fact]
    public void Copies_tree_with_progress_and_verify()
    {
        _t.File("src\\a.txt", "aaa");
        _t.Dir("src\\sub");
        File.WriteAllBytes(_t["src\\sub\\big.bin"], new byte[3_000_000]);
        _t.Dir("dst");
        var job = Run(new[] { _t["src"] }, _t["dst"], new CopyOptions { Verify = true }, new FixedResolver(ConflictChoice.Cancel));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("aaa", File.ReadAllText(_t["dst\\src\\a.txt"]));
        Assert.Equal(3_000_000, new FileInfo(_t["dst\\src\\sub\\big.bin"]).Length);
        Assert.Equal(job.TotalBytes, job.DoneBytes);
        Assert.Empty(Directory.GetFiles(_t["dst"], "*.nfpart", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(ConflictChoice.Skip, "old", false)]
    [InlineData(ConflictChoice.Replace, "new", false)]
    [InlineData(ConflictChoice.KeepBoth, "old", true)]
    public void Conflict_choices(ConflictChoice choice, string expectedContent, bool expectCopy)
    {
        _t.File("src\\f.txt", "new");
        _t.File("dst\\f.txt", "old");
        var resolver = new FixedResolver(choice);
        var job = Run(new[] { _t["src\\f.txt"] }, _t["dst"], new CopyOptions(), resolver);
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(expectedContent, File.ReadAllText(_t["dst\\f.txt"]));
        Assert.Equal(expectCopy, File.Exists(_t["dst\\f (2).txt"]));
        Assert.True(job.Status is JobStatus.Completed);
    }

    [Fact]
    public void Apply_to_all_asks_once()
    {
        for (int i = 0; i < 5; i++) { _t.File($"src\\{i}.txt", "n"); _t.File($"dst\\{i}.txt", "o"); }
        var resolver = new CountingResolver(new ConflictResolution(ConflictChoice.Skip, ApplyToAll: true));
        Run(Enumerable.Range(0, 5).Select(i => _t[$"src\\{i}.txt"]).ToList(), _t["dst"], new CopyOptions(), resolver);
        Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Cancel_choice_stops_the_job()
    {
        _t.File("src\\f.txt", "new");
        _t.File("dst\\f.txt", "old");
        var job = Run(new[] { _t["src\\f.txt"] }, _t["dst"], new CopyOptions(), new FixedResolver(ConflictChoice.Cancel));
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal("old", File.ReadAllText(_t["dst\\f.txt"]));
    }

    [Fact]
    public void Copy_into_same_folder_makes_a_copy()
    {
        _t.File("f.txt", "x");
        Run(new[] { _t["f.txt"] }, _t.Path, new CopyOptions(), new FixedResolver(ConflictChoice.Cancel));
        Assert.True(File.Exists(_t["f (2).txt"]));
    }

    [Fact]
    public void Refuses_copying_folder_into_itself()
    {
        _t.File("a\\x.txt");
        var job = Run(new[] { _t["a"] }, _t.Dir("a\\inner"), new CopyOptions(), new FixedResolver(ConflictChoice.Cancel));
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.False(Directory.Exists(_t["a\\inner\\a"]));
    }

    [Fact]
    public void Missing_source_is_an_error_not_a_crash()
    {
        _t.Dir("dst");
        var job = Run(new[] { _t["nope.txt"] }, _t["dst"], new CopyOptions(), new FixedResolver(ConflictChoice.Cancel));
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Single(job.Errors);
    }

    [Fact]
    public void Locked_file_reports_clear_message()
    {
        _t.File("src\\locked.txt", "x");
        _t.Dir("dst");
        using (new FileStream(_t["src\\locked.txt"], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var job = Run(new[] { _t["src\\locked.txt"] }, _t["dst"], new CopyOptions(), new FixedResolver(ConflictChoice.Cancel));
            Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
            Assert.Contains("in use", job.Errors[0].Message);
        }
    }

    [Fact]
    public void Pause_and_resume()
    {
        _t.Dir("dst");
        File.WriteAllBytes(_t["big.bin"], new byte[40_000_000]);
        var job = CopyEngine.CreateJob(new[] { _t["big.bin"] }, _t["dst"], new CopyOptions(), new FixedResolver(ConflictChoice.Cancel), _fs);
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        job.Pause(); // not running yet: no effect
        q.Enqueue(job);
        SpinWait.SpinUntil(() => job.Status == JobStatus.Running || job.IsFinished, 5000);
        job.Pause();
        Thread.Sleep(200);
        if (!job.IsFinished) Assert.Equal(JobStatus.Paused, job.Status);
        job.Resume();
        Assert.True(done.Wait(30000));
        Assert.Equal(JobStatus.Completed, job.Status);
    }

    [Fact]
    public void Pause_during_scan_sticks_and_resume_works()
    {
        var scanning = new ManualResetEventSlim();
        var paused = new ManualResetEventSlim();
        var job = new FileJob("t", j =>
        {
            j.Status = JobStatus.Scanning;
            scanning.Set();
            paused.Wait();
            j.Status = JobStatus.Running; // must not overwrite the pause
            j.Checkpoint();
        });
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        new FileOperationQueue(1).Enqueue(job);

        Assert.True(scanning.Wait(5000));
        job.Pause();
        paused.Set();
        Assert.False(done.Wait(300)); // still held at the checkpoint
        Assert.Equal(JobStatus.Paused, job.Status);
        job.Resume();
        Assert.True(done.Wait(5000));
        Assert.Equal(JobStatus.Completed, job.Status);
    }

    private sealed class CountingResolver : IConflictResolver
    {
        private readonly ConflictResolution _r;
        public CountingResolver(ConflictResolution r) { _r = r; }
        public int Calls;
        public ConflictResolution Resolve(ConflictInfo info, CancellationToken ct) { Calls++; return _r; }
    }
}
