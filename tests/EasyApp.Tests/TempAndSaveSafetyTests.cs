using System.Runtime.InteropServices;
using EasyFile.Core.Hex;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Tools;
using EasyFile.Core.Undo;

namespace EasyApp.Tests;

/// <summary>Findings 16, 17, 18 in DATA_SAFETY_REVIEW.md: folder moves between drives, leftover temp files, safe saves.</summary>
public class TempAndSaveSafetyTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static string[] Temps(string dir) => Directory.GetFiles(dir, "*" + SafeReplace.TempExtension);

    // ---- 16: folder move to another drive ----------------------------------------------------

    /// <summary>Runs <paramref name="test"/> with a subst drive letter for <paramref name="real"/>, so paths have another root.</summary>
    private static void WithSubst(string real, Action<string> test)
    {
        string? drive = FreeDriveLetter();
        if (drive == null) return; // no free letter on this PC: nothing to test
        Assert.True(DefineDosDevice(0, drive, real));
        try { test(drive + "\\"); }
        finally { DefineDosDevice(DDD_REMOVE_DEFINITION | DDD_EXACT_MATCH_ON_REMOVE, drive, real); }
    }

    [Fact]
    public void Failed_cross_drive_folder_move_says_what_moved_and_moves_it_back()
    {
        _t.File("src\\folder\\a.txt", "a");
        _t.File("src\\folder\\b.txt", "b");
        _t.File("src\\folder\\c.txt", "c");
        _t.File("src\\folder\\sub\\d.txt", "d");
        _t.Dir("dst");
        WithSubst(_t.Path, root =>
        {
            string from = _t["src\\folder"], to = root + "dst\\folder";
            Assert.False(RealFileSystem.SameVolume(from, to));
            PartialMoveException pm;
            using (new FileStream(_t["src\\folder\\c.txt"], FileMode.Open, FileAccess.Read, FileShare.None)) // c can't move
                pm = Assert.Throws<PartialMoveException>(() => RealFileSystem.Instance.Move(from, to, CancellationToken.None));
            Assert.False(pm.Cancelled);
            Assert.Equal(2, pm.MovedFiles.Count);
            Assert.Equal(4, pm.TotalFiles);
            Assert.Contains("2 of 4 file(s)", pm.Message);
            Assert.True(File.Exists(_t["dst\\folder\\a.txt"]));
            Assert.False(File.Exists(_t["src\\folder\\a.txt"]));

            Assert.Empty(pm.MoveBack());
            foreach (var n in new[] { "a", "b", "c", "sub\\d" })
                Assert.Equal(Path.GetFileName(n), File.ReadAllText(_t[$"src\\folder\\{n}.txt"]));
            Assert.False(Directory.Exists(_t["dst\\folder"]));
        });
    }

    [Fact]
    public void Cancelled_cross_drive_folder_move_moves_nothing_and_cleans_up()
    {
        _t.File("src\\folder\\a.txt", "a");
        _t.Dir("dst");
        WithSubst(_t.Path, root =>
        {
            var pm = Assert.Throws<PartialMoveException>(() =>
                RealFileSystem.Instance.Move(_t["src\\folder"], root + "dst\\folder", new CancellationToken(true)));
            Assert.True(pm.Cancelled);
            Assert.Empty(pm.MovedFiles);
            Assert.Empty(pm.MoveBack());
            Assert.True(File.Exists(_t["src\\folder\\a.txt"]));
            Assert.False(Directory.Exists(_t["dst\\folder"]));
        });
    }

    [Fact]
    public void Undo_of_a_cross_drive_move_that_stops_part_way_offers_the_partial_move()
    {
        // The folder was moved to "dst" on another drive; undo moves it back and stops at a locked file.
        _t.File("dst\\folder\\a.txt", "a");
        _t.File("dst\\folder\\b.txt", "b");
        _t.Dir("src");
        WithSubst(_t.Path, root =>
        {
            var undo = new MoveUndo(new[] { (root + "src\\folder", _t["dst\\folder"]) });
            Assert.True(undo.CrossesDrives);
            UndoResult r;
            using (new FileStream(_t["dst\\folder\\b.txt"], FileMode.Open, FileAccess.Read, FileShare.None))
                r = undo.Undo(RealFileSystem.Instance, CancellationToken.None);
            Assert.False(r.Success);
            var pm = Assert.Single(r.PartialMoves);
            Assert.Contains("1 of 2 file(s)", pm.Message);
            Assert.Empty(pm.MoveBack()); // "Move back": everything is at the destination again
            Assert.True(File.Exists(_t["dst\\folder\\a.txt"]) && File.Exists(_t["dst\\folder\\b.txt"]));
            Assert.False(Directory.Exists(_t["src\\folder"]));
        });
    }

    [Fact]
    public void Cancelled_undo_leaves_the_rest_and_says_so()
    {
        _t.File("dst\\x.txt", "x");
        var undo = new MoveUndo(new[] { (_t["src\\x.txt"], _t["dst\\x.txt"]) });
        var r = undo.Undo(RealFileSystem.Instance, new CancellationToken(true));
        Assert.Contains(r.Problems, p => p.Contains("cancelled"));
        Assert.True(File.Exists(_t["dst\\x.txt"]));
    }

    // ---- 17: split and image convert leave nothing behind --------------------------------------

    private string BigFile(string rel, int bytes)
    {
        string p = _t[rel];
        var data = new byte[bytes];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(p, data);
        return p;
    }

    [Fact]
    public void Cancelled_split_removes_the_part_being_written()
    {
        string f = BigFile("big.bin", 3 * 1024);
        string outDir = _t.Dir("parts");
        var job = SplitJoin.Split(f, 1024, outDir);
        job.Cancel();
        job.Run(); // first Checkpoint inside part 001 throws
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Empty(Directory.GetFiles(outDir));
        Assert.Null(job.UndoEntry);
    }

    [Fact]
    public void Failed_split_keeps_finished_parts_with_an_undo_step()
    {
        string f = BigFile("big.bin", 3 * 1024);
        string outDir = _t.Dir("parts");
        File.WriteAllText(Path.Combine(outDir, "big.bin.002"), "someone else's");
        var job = SplitJoin.Split(f, 1024, outDir);
        job.Run();
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        var undo = Assert.IsType<CopyUndo>(job.UndoEntry);
        Assert.Equal(new[] { Path.Combine(outDir, "big.bin.001") }, undo.Created);
        Assert.Equal("someone else's", File.ReadAllText(Path.Combine(outDir, "big.bin.002")));
        Assert.Equal(2, Directory.GetFiles(outDir).Length);
    }

    [Fact]
    public void Failed_image_write_leaves_no_temp_file()
    {
        string dir = _t.Dir("img");
        string target = Path.Combine(dir, "out.png");
        Assert.Throws<InvalidOperationException>(() =>
            EasyFile.Views.ImageToolsWindow.WriteViaTemp(target, s => { s.WriteByte(1); throw new InvalidOperationException("encode failed"); }));
        Assert.Empty(Directory.GetFiles(dir));

        File.WriteAllText(target, "existing");
        Assert.ThrowsAny<IOException>(() => EasyFile.Views.ImageToolsWindow.WriteViaTemp(target, s => s.WriteByte(1)));
        Assert.Equal("existing", File.ReadAllText(target));
        Assert.Empty(Temps(dir));
    }

    // ---- 18: editor and hex saves are all-or-nothing --------------------------------------------

    [Fact]
    public void WriteFile_replaces_and_a_failed_write_keeps_the_old_file()
    {
        string dir = _t.Dir("save");
        string target = _t.File("save\\doc.txt", "old");
        SafeReplace.WriteFile(target, s => s.Write("new"u8));
        Assert.Equal("new", File.ReadAllText(target));

        Assert.Throws<InvalidOperationException>(() =>
            SafeReplace.WriteFile(target, s => { s.Write("half"u8); throw new InvalidOperationException("disk full"); }));
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(dir));

        // A new file (Save as) that fails is not left half-written either.
        Assert.Throws<InvalidOperationException>(() => SafeReplace.WriteFile(Path.Combine(dir, "fresh.txt"), _ => throw new InvalidOperationException()));
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public void WriteFile_that_cannot_swap_keeps_the_old_file_and_no_temp()
    {
        string dir = _t.Dir("save");
        string target = _t.File("save\\doc.txt", "old");
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read)) // no delete/rename allowed
            Assert.ThrowsAny<Exception>(() => SafeReplace.WriteFile(target, s => s.Write("new"u8), new FakeRecycleBin(_t["_bin"])));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public void Hex_save_writes_a_new_file_and_a_failed_save_changes_nothing()
    {
        string dir = _t.Dir("hex");
        string path = Path.Combine(dir, "data.bin");
        File.WriteAllBytes(path, Enumerable.Range(0, 200_000).Select(i => (byte)i).ToArray());
        using var doc = new HexDocument(path);
        doc.Write(5, 0xAA);
        doc.Write(150_000, 0xBB);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(doc.Save);
        Assert.Equal(5, File.ReadAllBytes(path)[5]);
        Assert.True(doc.IsModified);
        Assert.Single(Directory.GetFiles(dir));

        doc.Save();
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(200_000, bytes.Length);
        Assert.Equal(0xAA, bytes[5]);
        Assert.Equal(0xBB, bytes[150_000]);
        Assert.Equal((byte)6, bytes[6]);
        Assert.False(doc.IsModified);
        Assert.Equal(0xBB, doc[150_000]); // reads come from the new file
        Assert.Single(Directory.GetFiles(dir));
    }

    private static string? FreeDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (char c = 'Y'; c >= 'M'; c--)
            if (!used.Contains(c) && !Directory.Exists(c + ":\\")) return c + ":";
        return null;
    }

    private const uint DDD_REMOVE_DEFINITION = 0x2, DDD_EXACT_MATCH_ON_REMOVE = 0x4;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DefineDosDevice(uint flags, string device, string target);
}
