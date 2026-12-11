using System.Diagnostics;
using System.Runtime.InteropServices;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;

namespace EasyApp.Tests;

/// <summary>Replace never loses the old file (findings 1, 2 in DATA_SAFETY_REVIEW.md). Everything runs in a TempDir.</summary>
public class SafeReplaceTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly RealFileSystem _fs;

    public SafeReplaceTests() { _fs = new RealFileSystem(new FakeRecycleBin(Path.Combine(_t.Path, "_bin"))); }
    public void Dispose() => _t.Dispose();

    private FileJob Run(IReadOnlyList<string> src, string dst, IConflictResolver r, Action<FileJob>? setup = null)
    {
        var job = CopyEngine.CreateJob(src, dst, new CopyOptions(), r, _fs);
        setup?.Invoke(job);
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)));
        return job;
    }

    private static string[] Temps(string dir) => Directory.GetFiles(dir, "*" + SafeReplace.TempExtension);

    [Fact]
    public void Failed_copy_keeps_the_old_file()
    {
        string src = _t.File("src\\f.txt", "new");
        _t.File("dst\\f.txt", "old");
        using (new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.None)) // source locked → copy fails
        {
            var job = Run(new[] { src }, _t["dst"], new FixedResolver(ConflictChoice.Replace));
            Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        }
        Assert.Equal("old", File.ReadAllText(_t["dst\\f.txt"]));
        Assert.Empty(Temps(_t["dst"]));
    }

    [Fact]
    public void Cancelled_copy_keeps_the_old_file()
    {
        string src = _t.Dir("src");
        File.WriteAllBytes(Path.Combine(src, "big.bin"), new byte[5_000_000]);
        _t.File("dst\\big.bin", "old");
        FileJob? job = null;
        var resolver = new CancelOnResolve(() => job!.Cancel());
        job = Run(new[] { Path.Combine(src, "big.bin") }, _t["dst"], resolver, j => job = j);
        Assert.True(job.Status == JobStatus.Cancelled, string.Join(" / ", job.Errors.Select(e => e.Message)));
        Assert.Equal("old", File.ReadAllText(_t["dst\\big.bin"]));
        Assert.Empty(Temps(_t["dst"]));
    }

    [Fact]
    public void Replaces_a_250_character_name_and_undo_brings_the_old_one_back()
    {
        string name = new string('a', 246) + ".txt";
        Assert.Equal(250, name.Length);
        string src = _t.File("src\\" + name, "new");
        string dst = _t.File("dst\\" + name, "old");
        var job = Run(new[] { src }, _t["dst"], new FixedResolver(ConflictChoice.Replace));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("new", File.ReadAllText(dst));
        Assert.Empty(Temps(_t["dst"]));

        Assert.NotNull(job.UndoEntry);
        Assert.True(job.UndoEntry!.Undo(_fs).Success);
        Assert.Equal("old", File.ReadAllText(dst));
    }

    [Fact]
    public void Temp_names_are_short_unique_and_never_touch_existing_files()
    {
        string target = Path.Combine(_t.Dir("dst"), new string('b', 250));
        string a = SafeReplace.NewTempPath(target), b = SafeReplace.NewTempPath(target);
        Assert.NotEqual(a, b);
        Assert.Equal(23, Path.GetFileName(a).Length);
        Assert.Equal(_t["dst"], Path.GetDirectoryName(a));

        // A file that happens to have the old temp name is left alone by a replace.
        _t.File("src\\f.txt", "new");
        _t.File("dst\\f.txt", "old");
        _t.File("dst\\f.txt.nfpart", "someone else's");
        Run(new[] { _t["src\\f.txt"] }, _t["dst"], new FixedResolver(ConflictChoice.Replace));
        Assert.Equal("new", File.ReadAllText(_t["dst\\f.txt"]));
        Assert.Equal("someone else's", File.ReadAllText(_t["dst\\f.txt.nfpart"]));
    }

    [Fact]
    public void Folder_replacing_a_file_keeps_the_file_when_the_copy_fails()
    {
        string locked = _t.File("src\\thing\\inner.txt", "x");
        _t.File("dst\\thing", "old file");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var job = Run(new[] { _t["src\\thing"] }, _t["dst"], new FixedResolver(ConflictChoice.Replace));
            Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        }
        Assert.Equal("old file", File.ReadAllText(_t["dst\\thing"]));
        Assert.Single(Directory.GetFileSystemEntries(_t["dst"]));
    }

    [Fact]
    public void Folder_replaces_a_file_and_undo_restores_it()
    {
        _t.File("src\\thing\\inner.txt", "x");
        _t.File("dst\\thing", "old file");
        var job = Run(new[] { _t["src\\thing"] }, _t["dst"], new FixedResolver(ConflictChoice.Replace));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("x", File.ReadAllText(_t["dst\\thing\\inner.txt"]));
        Assert.True(job.UndoEntry!.Undo(_fs).Success);
        Assert.Equal("old file", File.ReadAllText(_t["dst\\thing"]));
    }

    [Fact]
    public void Same_file_through_a_junction_is_skipped_untouched()
    {
        string real = _t.Dir("real");
        string f = _t.File("real\\f.txt", "keep me");
        string link = _t["link"];
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link));

        Assert.True(FileIdentity.SameFile(f, Path.Combine(link, "f.txt")));
        var resolver = new FixedResolver(ConflictChoice.Replace);
        var job = Run(new[] { f }, link, resolver);
        Assert.Equal(0, resolver.Calls);
        Assert.Contains("same item", job.Errors.Single().Message);
        Assert.Equal("keep me", File.ReadAllText(f));
        Assert.Single(Directory.GetFileSystemEntries(real));
    }

    [Fact]
    public void Same_file_through_a_subst_drive_is_skipped_untouched()
    {
        string real = _t.Dir("real");
        string f = _t.File("real\\f.txt", "keep me");
        string? drive = FreeDriveLetter();
        if (drive == null) return; // no free letter on this PC: nothing to test
        Assert.True(DefineDosDevice(0, drive, real));
        try
        {
            string viaSubst = drive + "\\";
            Assert.True(File.Exists(viaSubst + "f.txt"));
            Assert.False(FileIdentity.SameFile(f, _t.File("other.txt", "keep me")));
            Assert.True(FileIdentity.SameFile(f, viaSubst + "f.txt"));

            // Copy and move onto itself, both with Replace.
            foreach (bool move in new[] { false, true })
            {
                var resolver = new FixedResolver(ConflictChoice.Replace);
                var job = CopyEngine.CreateJob(new[] { f }, viaSubst, new CopyOptions { Move = move }, resolver, _fs);
                var q = new FileOperationQueue(1);
                var done = new ManualResetEventSlim();
                job.Finished += _ => done.Set();
                q.Enqueue(job);
                Assert.True(done.Wait(TimeSpan.FromSeconds(30)));
                Assert.Equal(0, resolver.Calls);
                Assert.Contains("same item", job.Errors.Single().Message);
                Assert.Equal("keep me", File.ReadAllText(f));
                Assert.Single(Directory.GetFileSystemEntries(real));
            }
        }
        finally { DefineDosDevice(DDD_REMOVE_DEFINITION | DDD_EXACT_MATCH_ON_REMOVE, drive, real); }
    }

    private static string? FreeDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (char c = 'Z'; c >= 'M'; c--)
            if (!used.Contains(c) && !Directory.Exists(c + ":\\")) return c + ":";
        return null;
    }

    private const uint DDD_REMOVE_DEFINITION = 0x2, DDD_EXACT_MATCH_ON_REMOVE = 0x4;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DefineDosDevice(uint flags, string device, string target);

    private sealed class CancelOnResolve : IConflictResolver
    {
        private readonly Action _cancel;
        public CancelOnResolve(Action cancel) { _cancel = cancel; }
        public ConflictResolution Resolve(ConflictInfo info, CancellationToken ct) { _cancel(); return new(ConflictChoice.Replace); }
    }
}
