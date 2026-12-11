using EasyFile.Core.Git;
using EasyFile.Core.Operations;
using EasyFile.Core.Tools;

namespace EasyApp.Tests;

public class ToolTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static FileJob Run(FileJob job)
    {
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(30000));
        return job;
    }

    [Fact]
    public void Removing_a_folder_from_the_size_tree_updates_every_parent()
    {
        _t.File(@"a\big\one.bin", new string('x', 1000));
        _t.File(@"a\keep.bin", new string('x', 10));
        var root = FolderSizeAnalyzer.Scan(_t.Path, null, CancellationToken.None);
        var a = root.Children.Single(c => c.Name == "a");
        var big = a.Children.Single(c => c.Name == "big");
        FolderSizeAnalyzer.Remove(big);
        Assert.DoesNotContain(big, a.Children);
        Assert.Equal(10, a.Size);
        Assert.Equal(10, root.Size);
        Assert.Equal(1, root.Files);
    }

    [Fact]
    public void Usage_location_opens_only_existing_folders()
    {
        var loc = EasyFile.Services.LocationLoader.Resolve("usage:" + _t.Path, null, out var err);
        Assert.NotNull(loc);
        Assert.Equal(EasyFile.Services.LocationKind.DiskUsage, loc!.Kind);
        Assert.Equal("usage:" + _t.Path, loc.Path);
        Assert.StartsWith("Usage · ", loc.Title);
        Assert.Null(EasyFile.Services.LocationLoader.Resolve("usage:" + _t["missing"], null, out err));
        Assert.NotNull(err);
    }

    [Fact]
    public void Image_output_never_reuses_an_existing_name()
    {
        string src = _t.File("photo.jpg");
        Assert.Equal(_t["converted"], ImageOutput.FolderFor(src, ImageOutputMode.Subfolder, null));
        Assert.Equal(_t.Path, ImageOutput.FolderFor(src, ImageOutputMode.SameFolder, null));
        Assert.Equal(@"D:\out", ImageOutput.FolderFor(src, ImageOutputMode.Folder, @"D:\out"));
        Assert.Equal(_t.Path, ImageOutput.FolderFor(src, ImageOutputMode.Folder, null));

        // Same folder, same format, no resize: the original's own name is taken, so a new one is made.
        Assert.Equal(_t["photo (2).jpg"], ImageOutput.Target(src, _t.Path, ".jpg", resized: false));
        Assert.Equal(_t["photo-resized.png"], ImageOutput.Target(src, _t.Path, ".png", resized: true));
        _t.File("photo-resized.png");
        Assert.Equal(_t["photo-resized (2).png"], ImageOutput.Target(src, _t.Path, ".png", resized: true));
    }

    [Fact]
    public void Duplicates_need_a_full_match_not_just_the_same_start()
    {
        var head = new string('a', (int)DuplicateFinder.PartialBytes);
        _t.File("one.bin", head + "XXXX");
        _t.File("two.bin", head + "YYYY"); // same size, same first 64 KB, different end
        _t.File("three.bin", head + "XXXX");
        var groups = DuplicateFinder.Find(new[] { _t.Path }, 1, false, null, CancellationToken.None);
        var g = Assert.Single(groups);
        Assert.Equal(new[] { "one.bin", "three.bin" }, g.Files.Select(f => Path.GetFileName(f.Path)).ToArray());
        Assert.Equal(EasyFile.Core.Hashing.HashService.Compute(_t["one.bin"], EasyFile.Core.Hashing.HashAlgo.SHA256), g.Hash);
        Assert.Equal(EasyFile.Core.Hashing.HashService.ComputePrefix(_t["one.bin"], EasyFile.Core.Hashing.HashAlgo.SHA256, DuplicateFinder.PartialBytes),
                     EasyFile.Core.Hashing.HashService.ComputePrefix(_t["two.bin"], EasyFile.Core.Hashing.HashAlgo.SHA256, DuplicateFinder.PartialBytes));
    }

    [Fact]
    public void Duplicates_by_size_then_hash_and_keep_helpers()
    {
        var older = DateTime.Now.AddDays(-3);
        _t.File("a\\one.txt", "same content"); File.SetLastWriteTime(_t["a\\one.txt"], older);
        _t.File("b\\copy.txt", "same content");
        _t.File("b\\other.txt", "diff content"); // same size, different bytes
        _t.File("c\\unique.txt", "something else entirely");
        var groups = DuplicateFinder.Find(new[] { _t.Path }, 1, false, null, CancellationToken.None);
        var g = Assert.Single(groups);
        Assert.Equal(2, g.Files.Count);
        Assert.Equal(new[] { _t["b\\copy.txt"] }, DuplicateFinder.PickForRemoval(groups, keepNewest: false));
        Assert.Equal(new[] { _t["a\\one.txt"] }, DuplicateFinder.PickForRemoval(groups, keepNewest: true));
    }

    [Fact]
    public void Folder_sizes_and_treemap()
    {
        File.WriteAllBytes(_t["big.bin"], new byte[5000]);
        _t.Dir("sub");
        File.WriteAllBytes(_t["sub\\small.bin"], new byte[1000]);
        var root = FolderSizeAnalyzer.Scan(_t.Path, null, CancellationToken.None);
        Assert.Equal(6000, root.Size);
        Assert.Equal(2, root.Files);
        Assert.Equal(5000, root.Children[0].Size); // sorted largest first ("1 file in this folder")

        var rects = Treemap.Layout(new long[] { 60, 30, 10 }, 0, 0, 100, 100);
        Assert.Equal(3, rects.Count);
        Assert.Equal(10000, rects.Sum(r => r.W * r.H), 3);
        Assert.Equal(6000, rects.Single(r => r.Index == 0).W * rects.Single(r => r.Index == 0).H, 3);
    }

    [Fact]
    public void Treemap_gives_tiny_items_a_minimum_block()
    {
        var rects = Treemap.Layout(new long[] { 1_000_000_000, 500, 1 }, 0, 0, 1000, 500, minArea: 400);
        Assert.Equal(3, rects.Count);
        Assert.Equal(500_000, rects.Sum(r => r.W * r.H), 1);
        Assert.All(rects, r => Assert.True(r.W * r.H >= 399.9, $"item {r.Index} got {r.W * r.H}"));
        // More items than fit at the minimum: they share the space equally instead.
        var many = Treemap.Layout(Enumerable.Repeat(1L, 10).Prepend(1000).ToList(), 0, 0, 10, 10, minArea: 50);
        Assert.Equal(100, many.Sum(r => r.W * r.H), 3);
    }

    [Fact]
    public void Duplicate_groups_update_after_deleting_copies()
    {
        var a = new DuplicateFile(@"C:\x\a.txt", 10, DateTime.Now);
        var b = new DuplicateFile(@"C:\x\b.txt", 10, DateTime.Now);
        var c = new DuplicateFile(@"C:\x\c.txt", 10, DateTime.Now);
        var groups = new List<DuplicateGroup> { new("h1", 10, new[] { a, b, c }), new("h2", 10, new[] { new DuplicateFile(@"C:\y\1", 10, DateTime.Now), new DuplicateFile(@"C:\y\2", 10, DateTime.Now) }) };
        var left = DuplicateFinder.Without(groups, new[] { @"c:\X\C.TXT", @"C:\y\2" });
        var g = Assert.Single(left); // the second group is down to one copy, so no longer a duplicate
        Assert.Equal(new[] { a, b }, g.Files);
        Assert.Equal(10, g.Wasted);
    }

    [Fact]
    public void Split_and_join_round_trip()
    {
        var data = Enumerable.Range(0, 10_000).Select(i => (byte)(i * 7)).ToArray();
        File.WriteAllBytes(_t["file.bin"], data);
        string outDir = _t.Dir("parts");
        Assert.Equal(JobStatus.Completed, Run(SplitJoin.Split(_t["file.bin"], 4096, outDir)).Status);
        Assert.Equal(3, Directory.GetFiles(outDir).Length);
        Assert.Equal(3, SplitJoin.Parts(Path.Combine(outDir, "file.bin.001")).Count);
        Assert.Equal(JobStatus.Completed, Run(SplitJoin.Join(Path.Combine(outDir, "file.bin.001"), _t["joined.bin"])).Status);
        Assert.Equal(data, File.ReadAllBytes(_t["joined.bin"]));
    }

    [Fact]
    public void Merge_text_and_unblock()
    {
        _t.File("1.txt", "first");
        _t.File("2.txt", "second\n");
        TextTools.Merge(new[] { _t["1.txt"], _t["2.txt"] }, _t["all.txt"], headers: false);
        Assert.Equal("first\r\n\r\nsecond\n\r\n", File.ReadAllText(_t["all.txt"]));

        string f = _t.File("download.exe", "MZ");
        File.WriteAllText(f + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        Assert.True(TextTools.IsBlocked(f));
        Assert.True(TextTools.Unblock(f));
        Assert.False(TextTools.IsBlocked(f));
    }

    [Fact]
    public void Git_index_reader_and_ignore_rules()
    {
        // Minimal repo layout: HEAD + an index (v2) with one entry, written by hand.
        string root = _t.Dir("repo");
        string git = _t.Dir("repo\\.git");
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/feature/x\n");
        File.WriteAllText(Path.Combine(root, ".gitignore"), "*.log\nbuild/\n");
        _t.File("repo\\tracked.txt", "hello");
        _t.File("repo\\new.txt", "n");
        _t.File("repo\\debug.log", "l");
        _t.Dir("repo\\build");
        var fi = new FileInfo(_t["repo\\tracked.txt"]);
        WriteIndex(Path.Combine(git, "index"), "tracked.txt", (uint)new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds(), (uint)fi.Length,
            GitReader.BlobSha(File.ReadAllBytes(fi.FullName)));

        var repo = GitReader.FindRepo(_t["repo\\build"]);
        Assert.NotNull(repo);
        Assert.Equal("feature/x", repo!.Branch);
        var entries = GitReader.ReadIndex(git);
        Assert.Equal("tracked.txt", Assert.Single(entries).Path);

        if (GitReader.GitExe != null) return; // with git installed the git CLI path is used instead
        var st = GitReader.StatusForFolder(repo, root);
        Assert.False(st.ContainsKey("tracked.txt"));
        Assert.Equal(GitStatus.New, st["new.txt"]);
        Assert.Equal(GitStatus.Ignored, st["debug.log"]);
        Assert.Equal(GitStatus.Ignored, st["build"]);

        File.WriteAllText(fi.FullName, "hello, changed");
        Assert.Equal(GitStatus.Modified, GitReader.StatusForFolder(repo, root)["tracked.txt"]);
    }

    private static void WriteIndex(string path, string name, uint mtime, uint size, string sha)
    {
        using var ms = new MemoryStream();
        void U32(uint v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); ms.Write(b); }
        ms.Write("DIRC"u8);
        U32(2); U32(1);
        long start = ms.Position;
        U32(0); U32(0); U32(mtime); U32(0); U32(0); U32(0); U32(0x81A4); U32(0); U32(0); U32(size);
        ms.Write(Convert.FromHexString(sha));
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
        ms.WriteByte(0); ms.WriteByte((byte)nameBytes.Length);
        ms.Write(nameBytes);
        int len = (int)(ms.Position - start);
        int pad = ((len + 8) & ~7) - len;
        ms.Write(new byte[pad]);
        File.WriteAllBytes(path, ms.ToArray());
    }
}
