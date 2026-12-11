using EasyFile.Core.Archives;
using EasyFile.Core.Compare;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Search;

namespace EasyApp.Tests;

public class ArchiveSearchSyncTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static FileJob Run(FileJob job)
    {
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "job timed out");
        return job;
    }

    private string MakeTree()
    {
        _t.File("src\\docs\\readme.txt", "hello archive");
        _t.File("src\\docs\\deep\\notes.md", "# notes");
        _t.File("src\\data.csv", "a,b\n1,2");
        return _t["src"];
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip, "out.zip")]
    [InlineData(ArchiveFormat.TarGz, "out.tar.gz")]
    [InlineData(ArchiveFormat.SevenZip, "out.7z")]
    public void Create_list_extract_and_test(ArchiveFormat fmt, string name)
    {
        if (fmt == ArchiveFormat.SevenZip && ArchiveService.TarExe == null) return;
        string src = MakeTree();
        string arc = _t[name];
        var create = Run(ArchiveService.CreateJob(new[] { src }, arc, fmt, 6));
        Assert.True(create.Status == JobStatus.Completed, string.Join(";", create.Errors.Select(e => e.Message)));
        Assert.True(File.Exists(arc));

        var entries = ArchiveService.ReadEntries(arc);
        Assert.Contains(entries, e => e.Key == "src/docs/readme.txt" && !e.IsDirectory);
        Assert.Contains(entries, e => e.Key == "src/docs/deep" && e.IsDirectory); // implicit or explicit folder
        Assert.Equal(new[] { "deep", "readme.txt" }, ArchiveService.Children(entries, "src/docs").Select(e => e.Name).OrderBy(n => n));

        // Extract just one folder, relative to where the user is browsing inside the archive.
        string dest = _t.Dir("dest");
        var ex = Run(ArchiveService.ExtractJob(arc, new[] { "src/docs" }, "src", dest, new FixedResolver(ConflictChoice.Skip)));
        Assert.Equal(JobStatus.Completed, ex.Status);
        Assert.Equal("hello archive", File.ReadAllText(Path.Combine(dest, "docs", "readme.txt")));
        Assert.True(File.Exists(Path.Combine(dest, "docs", "deep", "notes.md")));
        Assert.False(File.Exists(Path.Combine(dest, "data.csv")));

        var test = Run(ArchiveService.TestJob(arc));
        Assert.Equal(JobStatus.Completed, test.Status);
    }

    [Fact]
    public void Add_to_existing_zip_with_conflict_choice()
    {
        string src = MakeTree();
        string zip = _t["a.zip"];
        Run(ArchiveService.CreateJob(new[] { Path.Combine(src, "data.csv") }, zip, ArchiveFormat.Zip, 6));
        string extra = _t.File("extra.txt", "more");
        string dup = _t.File("dup\\data.csv", "replacement");
        Run(ArchiveService.AddToZipJob(zip, new[] { extra, dup }, "", new FixedResolver(ConflictChoice.KeepBoth)));
        var keys = ArchiveService.ReadEntries(zip).Select(e => e.Key).ToList();
        Assert.Contains("extra.txt", keys);
        Assert.Contains("data.csv", keys);
        Assert.Contains("data (2).csv", keys);
    }

    [Fact]
    public void Zip_slip_entries_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => ArchiveService.SafeTarget(_t.Path, "../../evil.txt"));
        Assert.Throws<InvalidDataException>(() => ArchiveService.SafeTarget(_t.Path, "C:/Windows/evil.txt"));
        Assert.StartsWith(_t.Path, ArchiveService.SafeTarget(_t.Path, "ok/inner.txt"));
    }

    [Fact]
    public void Archive_paths_split()
    {
        string src = MakeTree();
        string zip = _t["s.zip"];
        Run(ArchiveService.CreateJob(new[] { src }, zip, ArchiveFormat.Zip, 1));
        var s = ArchiveService.Split(zip + "\\src\\docs");
        Assert.NotNull(s);
        Assert.Equal(zip, s!.Value.Archive);
        Assert.Equal("src/docs", s.Value.Inner);
        Assert.Null(ArchiveService.Split(src));
    }

    [Fact]
    public void Search_by_name_content_size_and_skips_binary()
    {
        MakeTree();
        File.WriteAllBytes(_t["src\\blob.bin"], new byte[] { 0, 1, 2, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o' });
        var hits = new List<SearchHit>();
        SearchEngine.Run(new SearchOptions { Root = _t.Path, NamePattern = "*.txt;*.md" }, b => hits.AddRange(b), null, CancellationToken.None);
        Assert.Equal(new[] { "notes.md", "readme.txt" }, hits.Select(h => Path.GetFileName(h.FullPath)).OrderBy(x => x));

        hits.Clear();
        SearchEngine.Run(new SearchOptions { Root = _t.Path, ContentText = "HELLO" }, b => hits.AddRange(b), null, CancellationToken.None);
        var only = Assert.Single(hits);
        Assert.EndsWith("readme.txt", only.FullPath);
        Assert.Equal(1, only.Line);

        hits.Clear();
        SearchEngine.Run(new SearchOptions { Root = _t.Path, NamePattern = @"^data\.\w+$", NameIsRegex = true, MinSize = 3 }, b => hits.AddRange(b), null, CancellationToken.None);
        Assert.Single(hits);
    }

    [Fact]
    public void Sync_applies_plan_and_recycles_overwritten_files()
    {
        var bin = new FakeRecycleBin(_t["_bin"]);
        var fs = new RealFileSystem(bin);
        var old = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _t.File("L\\new.txt", "n");
        _t.File("L\\changed.txt", "v2"); File.SetLastWriteTimeUtc(_t["L\\changed.txt"], old.AddDays(1));
        _t.File("R\\changed.txt", "v1"); File.SetLastWriteTimeUtc(_t["R\\changed.txt"], old);
        _t.File("R\\extra.txt", "x");
        _t.File("L\\folder\\inner.txt", "i");
        var entries = FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions());
        var plan = FolderCompare.PlanSync(entries, _t["L"], _t["R"], SyncDirection.LeftToRight, mirror: true);
        var job = Run(SyncJob.Create(plan, _t["L"], _t["R"], fs));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("v2", File.ReadAllText(_t["R\\changed.txt"]));
        Assert.True(File.Exists(_t["R\\new.txt"]));
        Assert.True(File.Exists(_t["R\\folder\\inner.txt"]));
        Assert.False(File.Exists(_t["R\\extra.txt"]));
        Assert.Equal(2, bin.Count); // old changed.txt + extra.txt went to the bin, not destroyed
    }
}
