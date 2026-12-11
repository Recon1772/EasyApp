using EasyFile.Core.Compare;

namespace EasyApp.Tests;

public class FolderCompareTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private void Touch(string rel, DateTime when) => File.SetLastWriteTimeUtc(_t[rel], when);

    private (string L, string R) Setup()
    {
        var old = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = old.AddHours(5);
        _t.File("L\\same.txt", "same"); Touch("L\\same.txt", old);
        _t.File("R\\same.txt", "same"); Touch("R\\same.txt", old);
        _t.File("L\\leftonly.txt", "l");
        _t.File("R\\rightonly.txt", "r");
        _t.File("L\\changed.txt", "new content"); Touch("L\\changed.txt", newer);
        _t.File("R\\changed.txt", "old"); Touch("R\\changed.txt", old);
        _t.File("L\\samedate.txt", "aaaa"); Touch("L\\samedate.txt", old);
        _t.File("R\\samedate.txt", "bbbb"); Touch("R\\samedate.txt", old);
        _t.File("L\\sub\\deep.txt", "d");
        _t.File("L\\onlydir\\x.txt", "x");
        _t.Dir("R\\sub");
        return (_t["L"], _t["R"]);
    }

    private static CompareStatus StatusOf(IReadOnlyList<CompareEntry> e, string rel) => e.Single(x => x.RelativePath == rel).Status;

    [Fact]
    public void Compares_by_size_and_date()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions { By = CompareBy.Size | CompareBy.Date });
        Assert.Equal(CompareStatus.Same, StatusOf(e, "same.txt"));
        Assert.Equal(CompareStatus.LeftOnly, StatusOf(e, "leftonly.txt"));
        Assert.Equal(CompareStatus.RightOnly, StatusOf(e, "rightonly.txt"));
        Assert.Equal(CompareStatus.LeftNewer, StatusOf(e, "changed.txt"));
        Assert.Equal(CompareStatus.Same, StatusOf(e, "samedate.txt")); // same size, same date
        Assert.Equal(CompareStatus.LeftOnly, StatusOf(e, @"sub\deep.txt"));
        Assert.Equal(CompareStatus.LeftOnly, StatusOf(e, @"onlydir\x.txt"));
    }

    [Fact]
    public void Hash_finds_same_size_same_date_differences()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions { By = CompareBy.Size | CompareBy.Date | CompareBy.Hash });
        Assert.Equal(CompareStatus.Different, StatusOf(e, "samedate.txt"));
        Assert.Equal(CompareStatus.Same, StatusOf(e, "same.txt"));
    }

    [Fact]
    public void Name_only_ignores_content()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions { By = CompareBy.Name });
        Assert.Equal(CompareStatus.Same, StatusOf(e, "changed.txt"));
        Assert.Equal(CompareStatus.LeftOnly, StatusOf(e, "leftonly.txt"));
    }

    [Fact]
    public void Two_second_tolerance()
    {
        var t0 = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _t.File("L\\f", "x"); Touch("L\\f", t0);
        _t.File("R\\f", "x"); Touch("R\\f", t0.AddSeconds(1));
        var e = FolderCompare.Compare(_t["L"], _t["R"], new CompareOptions());
        Assert.Equal(CompareStatus.Same, StatusOf(e, "f"));
    }

    [Fact]
    public void Sync_left_to_right_plan()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions());
        var plan = FolderCompare.PlanSync(e, l, r, SyncDirection.LeftToRight, mirror: false);
        Assert.Contains(plan, a => a.RelativePath == "leftonly.txt" && a.Kind == SyncActionKind.CopyLeftToRight);
        Assert.Contains(plan, a => a.RelativePath == "changed.txt" && a.Kind == SyncActionKind.CopyLeftToRight);
        Assert.Contains(plan, a => a.RelativePath == "onlydir" && a.Kind == SyncActionKind.CopyLeftToRight);
        Assert.DoesNotContain(plan, a => a.RelativePath == @"onlydir\x.txt"); // covered by the folder copy
        Assert.DoesNotContain(plan, a => a.Kind is SyncActionKind.DeleteRight or SyncActionKind.DeleteLeft);
        Assert.DoesNotContain(plan, a => a.RelativePath == "rightonly.txt");
    }

    [Fact]
    public void Plan_marks_copies_onto_existing_files_as_updates()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions());
        var plan = FolderCompare.PlanSync(e, l, r, SyncDirection.LeftToRight, mirror: true);
        Assert.True(plan.Single(a => a.RelativePath == "changed.txt").Overwrites);
        Assert.False(plan.Single(a => a.RelativePath == "leftonly.txt").Overwrites);
        Assert.False(plan.Single(a => a.RelativePath == "onlydir").Overwrites);
        Assert.False(plan.Single(a => a.RelativePath == "rightonly.txt").Overwrites); // a delete
    }

    [Fact]
    public void Sync_log_lists_every_action_with_its_result()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions());
        var plan = FolderCompare.PlanSync(e, l, r, SyncDirection.LeftToRight, mirror: true);
        plan.Single(a => a.RelativePath == "leftonly.txt").Enabled = false;
        var when = new DateTime(2026, 12, 4, 9, 30, 0);

        string dry = SyncLog.Format(l, r, "Mirror left → right", when, plan, errors: null);
        Assert.Contains("DRY RUN", dry);
        Assert.Contains("UPDATE  →      changed.txt  [would run]", dry);
        Assert.Contains("COPY    →      leftonly.txt  [skipped (unticked)]", dry);
        Assert.Contains("DELETE  right  rightonly.txt  [would run]", dry);

        var changed = plan.Single(a => a.RelativePath == "changed.txt");
        string real = SyncLog.Format(l, r, "Mirror left → right", when, plan, new[] { new EasyFile.Core.Operations.JobError(changed.Source!, "locked") });
        Assert.DoesNotContain("DRY RUN", real);
        Assert.Contains("changed.txt  [ERROR: locked]", real);
        Assert.Contains("rightonly.txt  [ok]", real);

        string file = SyncLog.Save(_t["logs"], when, dry);
        Assert.Equal("sync-20261204-093000-dry.txt", Path.GetFileName(file));
        Assert.Equal(dry, File.ReadAllText(file));
    }

    [Fact]
    public void Saved_sync_pairs_are_cleaned_on_load()
    {
        var c = new EasyFile.Services.AppConfig();
        c.SyncPairs.Add(new EasyFile.Services.SyncPair { Name = "ok", Left = @"C:\a", Right = @"D:\b", Mode = "weird" });
        c.SyncPairs.Add(new EasyFile.Services.SyncPair { Name = "", Left = @"C:\a", Right = @"D:\b" });
        var copy = System.Text.Json.JsonSerializer.Deserialize<EasyFile.Services.AppConfig>(
            System.Text.Json.JsonSerializer.Serialize(c, EasyFile.Services.ConfigService.Json), EasyFile.Services.ConfigService.Json)!;
        Assert.Contains("\"syncPairs\"", System.Text.Json.JsonSerializer.Serialize(c, EasyFile.Services.ConfigService.Json));
        typeof(EasyFile.Services.ConfigService).GetMethod("Sanitize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, new object[] { copy });
        var p = Assert.Single(copy.SyncPairs);
        Assert.Equal("mirror-lr", p.Mode);
    }

    /// <summary>Two folders in sync, a snapshot taken, then changes on each side.</summary>
    private (string L, string R, SyncSnapshot Snap) SyncedPair()
    {
        var t0 = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var side in new[] { "L", "R" })
        {
            _t.File(side + "\\keep.txt", "k"); Touch(side + "\\keep.txt", t0);
            _t.File(side + "\\gone.txt", "g"); Touch(side + "\\gone.txt", t0);
            _t.File(side + "\\edited.txt", "e"); Touch(side + "\\edited.txt", t0);
            _t.File(side + "\\olddir\\a.txt", "a"); Touch(side + "\\olddir\\a.txt", t0);
            _t.File(side + "\\busydir\\a.txt", "a"); Touch(side + "\\busydir\\a.txt", t0);
        }
        var o = new CompareOptions();
        var snap = SyncSnapshot.From(_t["L"], _t["R"], FolderCompare.Compare(_t["L"], _t["R"], o));
        File.Delete(_t["R\\gone.txt"]);                                            // deleted on the right
        File.Delete(_t["R\\edited.txt"]);                                          // deleted on the right...
        File.WriteAllText(_t["L\\edited.txt"], "changed on the left");             // ...but changed on the left
        Directory.Delete(_t["L\\olddir"], true);                                   // folder deleted on the left
        Directory.Delete(_t["L\\busydir"], true);                                  // folder deleted on the left...
        _t.File("R\\busydir\\new.txt", "new");                                     // ...but has a new file on the right
        _t.File("L\\brandnew.txt", "n");                                           // new, never synced
        return (_t["L"], _t["R"], snap);
    }

    [Fact]
    public void Two_way_with_snapshot_carries_deletions_over()
    {
        var (l, r, snap) = SyncedPair();
        var e = FolderCompare.Compare(l, r, new CompareOptions());
        var plan = FolderCompare.PlanSync(e, l, r, SyncDirection.TwoWay, mirror: true, snap);

        var gone = plan.Single(a => a.RelativePath == "gone.txt");
        Assert.Equal(SyncActionKind.DeleteLeft, gone.Kind);
        Assert.True(gone.Enabled);
        Assert.Equal(Path.Combine(l, "gone.txt"), gone.Target);

        var edited = plan.Single(a => a.RelativePath == "edited.txt");
        Assert.Equal(SyncActionKind.Conflict, edited.Kind);
        Assert.False(edited.Enabled);

        Assert.Equal(SyncActionKind.DeleteRight, plan.Single(a => a.RelativePath == "olddir").Kind);
        Assert.DoesNotContain(plan, a => a.RelativePath == @"olddir\a.txt"); // covered by the folder delete

        var busy = plan.Single(a => a.RelativePath == "busydir");
        Assert.Equal(SyncActionKind.Conflict, busy.Kind);
        Assert.DoesNotContain(plan, a => a.RelativePath.StartsWith(@"busydir\")); // nothing inside runs either

        Assert.Equal(SyncActionKind.CopyLeftToRight, plan.Single(a => a.RelativePath == "brandnew.txt").Kind);
        Assert.DoesNotContain(plan, a => a.RelativePath == "keep.txt");
    }

    [Fact]
    public void Two_way_never_deletes_without_a_snapshot_or_with_delete_extras_off()
    {
        var (l, r, snap) = SyncedPair();
        var e = FolderCompare.Compare(l, r, new CompareOptions());
        foreach (var plan in new[] { FolderCompare.PlanSync(e, l, r, SyncDirection.TwoWay, mirror: true, snapshot: null),
                                     FolderCompare.PlanSync(e, l, r, SyncDirection.TwoWay, mirror: false, snap) })
        {
            Assert.DoesNotContain(plan, a => a.IsDelete);
            Assert.Equal(SyncActionKind.CopyLeftToRight, plan.Single(a => a.RelativePath == "gone.txt").Kind);
        }
        // A one-way mirror ignores the snapshot entirely.
        var mirror = FolderCompare.PlanSync(e, l, r, SyncDirection.LeftToRight, mirror: true, snap);
        Assert.Equal(SyncActionKind.CopyLeftToRight, mirror.Single(a => a.RelativePath == "gone.txt").Kind);
    }

    [Fact]
    public void Snapshot_saves_per_pair_and_reads_back()
    {
        var (l, r, snap) = SyncedPair();
        string dir = _t["state"];
        snap.Save(dir);
        var back = SyncSnapshot.Load(dir, l.ToUpperInvariant() + "\\", r);
        Assert.NotNull(back);
        Assert.True(back!.Has(@"OLDDIR\A.TXT"));      // paths compare case-insensitively
        Assert.Null(SyncSnapshot.Load(dir, r, l));    // swapped sides are a different pair
        File.WriteAllText(SyncSnapshot.FileFor(dir, l, r), "not json");
        Assert.Null(SyncSnapshot.Load(dir, l, r));    // unreadable = never synced = no deletes
    }

    [Fact]
    public void Mirror_adds_deletes_and_two_way_flags_conflicts()
    {
        var (l, r) = Setup();
        var e = FolderCompare.Compare(l, r, new CompareOptions { By = CompareBy.Size | CompareBy.Date | CompareBy.Hash });
        var mirror = FolderCompare.PlanSync(e, l, r, SyncDirection.LeftToRight, mirror: true);
        Assert.Contains(mirror, a => a.RelativePath == "rightonly.txt" && a.Kind == SyncActionKind.DeleteRight);

        var two = FolderCompare.PlanSync(e, l, r, SyncDirection.TwoWay, mirror: false);
        Assert.Contains(two, a => a.RelativePath == "rightonly.txt" && a.Kind == SyncActionKind.CopyRightToLeft);
        var conflict = two.Single(a => a.RelativePath == "samedate.txt");
        Assert.Equal(SyncActionKind.Conflict, conflict.Kind);
        Assert.False(conflict.Enabled);
    }
}
