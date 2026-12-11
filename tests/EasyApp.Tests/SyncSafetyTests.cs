using System.Diagnostics;
using System.Runtime.InteropServices;
using EasyFile.Core.Compare;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Services;

namespace EasyApp.Tests;

/// <summary>Data safety findings 5, 6 and 7: safe sync order and undo, warnings before the plan, overlapping folders refused.</summary>
public class SyncSafetyTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly FakeRecycleBin _bin;
    private readonly RealFileSystem _fs;

    public SyncSafetyTests()
    {
        _bin = new FakeRecycleBin(_t["_bin"]);
        _fs = new RealFileSystem(_bin);
    }

    public void Dispose() => _t.Dispose();

    private static FileJob Run(FileJob job, Action<FileJob>? whileRunning = null)
    {
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        whileRunning?.Invoke(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "job timed out");
        return job;
    }

    private IReadOnlyList<SyncAction> Plan(SyncDirection dir, bool mirror = true) =>
        FolderCompare.PlanSync(FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions()), _t["L"], _t["R"], dir, mirror);

    private string[] TempFiles() => Directory.GetFiles(_t.Path, "*" + SafeReplace.TempExtension, SearchOption.AllDirectories);

    // ---- finding 5: copies before deletes, safe replace, one undo step ----------------------------

    [Fact]
    public void Copies_run_before_deletes_and_one_undo_step_restores_everything()
    {
        var old = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _t.File("L\\new.txt", "n");
        _t.File("L\\folder\\inner.txt", "i");
        _t.File("L\\changed.txt", "v2"); File.SetLastWriteTimeUtc(_t["L\\changed.txt"], old.AddDays(1));
        _t.File("R\\changed.txt", "v1"); File.SetLastWriteTimeUtc(_t["R\\changed.txt"], old);
        _t.File("R\\extra.txt", "x");

        var job = Run(SyncJob.Create(Plan(SyncDirection.LeftToRight), _t["L"], _t["R"], _fs));

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("v2", File.ReadAllText(_t["R\\changed.txt"]));
        Assert.False(File.Exists(_t["R\\extra.txt"]));
        // The old version went to the bin during the copies, the extra file only afterwards.
        var binned = _bin.List().Select(i => Path.GetFileName(i.OriginalPath)).ToList();
        Assert.Equal(new[] { "changed.txt", "extra.txt" }, binned);
        Assert.Empty(TempFiles());

        var undo = job.UndoEntry;
        Assert.NotNull(undo);
        Assert.Contains("sync", undo!.Description);
        var r = undo.Undo(_fs);
        Assert.True(r.Success, string.Join("; ", r.Problems));
        Assert.Equal("v1", File.ReadAllText(_t["R\\changed.txt"]));
        Assert.Equal("x", File.ReadAllText(_t["R\\extra.txt"]));
        Assert.False(File.Exists(_t["R\\new.txt"]));
        Assert.False(Directory.Exists(_t["R\\folder"]));
    }

    [Fact]
    public void A_failed_update_keeps_the_old_version_and_leaves_no_temp_file()
    {
        _t.File("L\\a.txt", "new version, longer");
        _t.File("R\\a.txt", "old");
        File.SetLastWriteTimeUtc(_t["R\\a.txt"], new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var plan = Plan(SyncDirection.LeftToRight);
        Assert.True(Assert.Single(plan).Overwrites);

        FileJob job;
        using (new FileStream(_t["L\\a.txt"], FileMode.Open, FileAccess.Read, FileShare.None)) // the copy can't read it
            job = Run(SyncJob.Create(plan, _t["L"], _t["R"], _fs));

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Equal("old", File.ReadAllText(_t["R\\a.txt"]));
        Assert.Equal(0, _bin.Count);
        Assert.Empty(TempFiles());
    }

    [Fact]
    public void A_cancelled_sync_keeps_the_old_version_and_deletes_nothing()
    {
        _t.File("L\\a.txt", "small");
        _t.File("R\\big.bin", "old");
        _t.File("R\\extra.txt", "x");
        using (var s = File.Create(_t["L\\big.bin"])) s.SetLength(512L * 1024 * 1024); // slow enough to cancel halfway
        var actions = new List<SyncAction>
        {
            new(SyncActionKind.CopyLeftToRight, "a.txt", false, _t["L\\a.txt"], _t["R\\a.txt"], "new"),
            new(SyncActionKind.CopyLeftToRight, "big.bin", false, _t["L\\big.bin"], _t["R\\big.bin"], "update") { Overwrites = true },
            new(SyncActionKind.DeleteRight, "extra.txt", false, null, _t["R\\extra.txt"], "mirror"),
        };

        var job = Run(SyncJob.Create(actions, _t["L"], _t["R"], _fs), j =>
        {
            var until = DateTime.UtcNow.AddSeconds(30);
            // Cancel while big.bin is being copied (a.txt is done, the temp copy of big.bin exists).
            while (DateTime.UtcNow < until && !(File.Exists(_t["R\\a.txt"]) && TempFiles().Length > 0)) Thread.Sleep(1);
            j.Cancel();
        });

        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal("old", File.ReadAllText(_t["R\\big.bin"]));
        Assert.True(File.Exists(_t["R\\extra.txt"]));
        Assert.Equal(0, _bin.Count);
        Assert.Empty(TempFiles());
        // What did get copied before the cancel can still be undone.
        Assert.True(File.Exists(_t["R\\a.txt"]));
        Assert.True(job.UndoEntry!.Undo(_fs).Success);
        Assert.False(File.Exists(_t["R\\a.txt"]));
    }

    // ---- finding 6: warnings with the numbers --------------------------------------------------

    [Fact]
    public void An_empty_side_and_a_mostly_deleting_plan_are_warned_about()
    {
        _t.File("L\\a.txt"); _t.File("L\\b.txt"); _t.File("L\\sub\\c.txt");
        _t.Dir("R");
        var entries = FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions());
        var plan = FolderCompare.PlanSync(entries, _t["L"], _t["R"], SyncDirection.RightToLeft, mirror: true);

        var w = SyncSafety.Warnings(entries, plan);
        Assert.Contains(w, x => x.Contains("right folder is empty") && x.Contains("3 file(s)"));
        Assert.Contains(w, x => x.Contains("deletes 3 of the 3 file(s) on the left") && x.Contains("100%"));
    }

    [Fact]
    public void Deleting_half_or_less_gives_no_warning_but_more_than_half_does()
    {
        _t.File("L\\a.txt"); _t.File("L\\b.txt");
        _t.File("R\\a.txt"); _t.File("R\\b.txt"); _t.File("R\\c.txt"); _t.File("R\\d.txt");
        File.SetLastWriteTimeUtc(_t["L\\a.txt"], File.GetLastWriteTimeUtc(_t["R\\a.txt"]));
        File.SetLastWriteTimeUtc(_t["L\\b.txt"], File.GetLastWriteTimeUtc(_t["R\\b.txt"]));
        var entries = FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions());
        Assert.Empty(SyncSafety.Warnings(entries, FolderCompare.PlanSync(entries, _t["L"], _t["R"], SyncDirection.LeftToRight, true)));

        _t.File("R\\e.txt");
        entries = FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions());
        var w = Assert.Single(SyncSafety.Warnings(entries, FolderCompare.PlanSync(entries, _t["L"], _t["R"], SyncDirection.LeftToRight, true)));
        Assert.Contains("deletes 3 of the 5 file(s) on the right (60%)", w);
    }

    [Fact]
    public void A_saved_pair_on_a_different_volume_is_warned_about()
    {
        _t.File("L\\a.txt"); _t.File("R\\a.txt");
        var entries = FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions());
        var pair = new SyncPair { Name = "Backup", Left = _t["L"], Right = _t["R"], LeftVolume = "1111-1111", RightVolume = "2222-2222" };

        Assert.Empty(SyncSafety.Warnings(entries, Array.Empty<SyncAction>(), pair, "1111-1111", "2222-2222"));
        var w = Assert.Single(SyncSafety.Warnings(entries, Array.Empty<SyncAction>(), pair, "1111-1111", "3333-3333"));
        Assert.Contains("right drive", w);
        Assert.Contains("3333-3333", w);
        Assert.Contains("2222-2222", w);
        // Nothing recorded yet (old saved pair) or the drive can't be read: no warning.
        Assert.Empty(SyncSafety.Warnings(entries, Array.Empty<SyncAction>(), new SyncPair { Name = "Old" }, "1111-1111", "3333-3333"));
        Assert.Empty(SyncSafety.Warnings(entries, Array.Empty<SyncAction>(), pair, null, null));

        Assert.Same(pair, SyncSafety.FindPair(new[] { pair }, _t["L"] + "\\", _t["R"]));
        string? id = FileIdentity.VolumeId(_t["L"]);
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}$", id);
        Assert.Equal(id, FileIdentity.VolumeId(_t["R"]));
    }

    // ---- finding 7: overlapping folders are refused ------------------------------------------

    [Fact]
    public void Folders_inside_each_other_or_the_same_are_refused()
    {
        _t.Dir("L\\sub"); _t.Dir("R");
        Assert.Null(SyncSafety.Overlap(_t["L"], _t["R"]));
        Assert.Contains("inside", SyncSafety.Overlap(_t["L"], _t["L\\sub"]));
        Assert.Contains("inside", SyncSafety.Overlap(_t["L\\sub"], _t["L"]));
        Assert.Contains("same folder", SyncSafety.Overlap(_t["L"], _t["L"] + "\\"));
    }

    [Fact]
    public void Folders_that_overlap_through_a_junction_are_refused()
    {
        _t.Dir("L\\sub"); _t.Dir("other");
        string link = _t["link"];
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_t["L"]}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link));

        Assert.Contains("same folder", SyncSafety.Overlap(_t["L"], link));
        Assert.Contains("inside", SyncSafety.Overlap(_t["L"], Path.Combine(link, "sub")));
        Assert.Null(SyncSafety.Overlap(_t["other"], link));
    }

    [Fact]
    public void Folders_that_overlap_through_a_subst_drive_are_refused()
    {
        _t.Dir("L\\sub");
        string? drive = FreeDriveLetter();
        if (drive == null) return; // no free letter on this PC: nothing to test
        Assert.True(DefineDosDevice(0, drive, _t["L"]));
        try
        {
            Assert.Contains("same folder", SyncSafety.Overlap(_t["L"], drive + "\\"));
            Assert.Contains("inside", SyncSafety.Overlap(drive + "\\", _t["L\\sub"]));
            Assert.Contains("inside", SyncSafety.Overlap(_t["L"], drive + "\\sub"));
        }
        finally { DefineDosDevice(DDD_REMOVE_DEFINITION | DDD_EXACT_MATCH_ON_REMOVE, drive, _t["L"]); }
    }

    [Fact]
    public void The_sync_job_itself_refuses_overlapping_folders()
    {
        _t.File("L\\a.txt", "a");
        _t.Dir("L\\sub");
        var actions = new[] { new SyncAction(SyncActionKind.CopyLeftToRight, "a.txt", false, _t["L\\a.txt"], _t["L\\sub\\a.txt"], "test") };

        var job = Run(SyncJob.Create(actions, _t["L"], _t["L\\sub"], _fs));

        Assert.Contains("inside", Assert.Single(job.Errors).Message);
        Assert.False(File.Exists(_t["L\\sub\\a.txt"]));
        Assert.Null(job.UndoEntry);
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
}
