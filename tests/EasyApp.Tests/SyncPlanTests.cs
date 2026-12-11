using EasyFile.Core.Compare;

namespace EasyApp.Tests;

/// <summary>
/// Folder sync planning (the dry-run plan) from hand-made compare results. The roots don't exist, so
/// these also prove that planning never touches the disk.
/// </summary>
public class SyncPlanTests
{
    private static readonly string L = Path.Combine(Path.GetTempPath(), "nf-plan-" + Guid.NewGuid().ToString("N")[..8], "L");
    private static readonly string R = Path.Combine(Path.GetDirectoryName(L)!, "R");
    private static readonly DateTime T0 = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static EntryInfo Info(string root, string rel, bool dir = false, long size = 1, int hours = 0) =>
        new(Path.Combine(root, rel), dir, dir ? 0 : size, T0.AddHours(hours));

    private static CompareEntry LeftOnly(string rel, bool dir = false) => new(rel, dir, Info(L, rel, dir), null, CompareStatus.LeftOnly);
    private static CompareEntry RightOnly(string rel, bool dir = false) => new(rel, dir, null, Info(R, rel, dir), CompareStatus.RightOnly);
    private static CompareEntry Both(string rel, CompareStatus s) => new(rel, false, Info(L, rel), Info(R, rel), s);

    private static IReadOnlyList<CompareEntry> Sample() => new[]
    {
        Both("same.txt", CompareStatus.Same),
        LeftOnly("left.txt"),
        RightOnly("right.txt"),
        Both("lnewer.txt", CompareStatus.LeftNewer),
        Both("rnewer.txt", CompareStatus.RightNewer),
        Both("differs.txt", CompareStatus.Different),
        new CompareEntry("clash", false, Info(L, "clash"), Info(R, "clash", dir: true), CompareStatus.TypeMismatch),
    };

    private static SyncAction Of(IReadOnlyList<SyncAction> plan, string rel) => plan.Single(a => a.RelativePath == rel);

    [Fact]
    public void Empty_OrAllSame_PlansNothing()
    {
        Assert.Empty(FolderCompare.PlanSync(Array.Empty<CompareEntry>(), L, R, SyncDirection.TwoWay, mirror: true));
        Assert.Empty(FolderCompare.PlanSync(new[] { Both("a", CompareStatus.Same), Both("b", CompareStatus.Same) }, L, R, SyncDirection.LeftToRight, mirror: true));
    }

    [Fact]
    public void RightToLeft_Mirror_MakesLeftMatchRight()
    {
        var plan = FolderCompare.PlanSync(Sample(), L, R, SyncDirection.RightToLeft, mirror: true);

        Assert.Equal(SyncActionKind.DeleteLeft, Of(plan, "left.txt").Kind);
        Assert.Equal(Path.Combine(L, "left.txt"), Of(plan, "left.txt").Target);
        Assert.Null(Of(plan, "left.txt").Source);
        Assert.Equal(SyncActionKind.CopyRightToLeft, Of(plan, "right.txt").Kind);
        Assert.False(Of(plan, "right.txt").Overwrites);
        var older = Of(plan, "lnewer.txt");                    // mirror wins over "newer"
        Assert.Equal(SyncActionKind.CopyRightToLeft, older.Kind);
        Assert.True(older.Overwrites);
        Assert.Equal(Path.Combine(R, "lnewer.txt"), older.Source);
        Assert.Equal(SyncActionKind.CopyRightToLeft, Of(plan, "rnewer.txt").Kind);
        Assert.Equal(SyncActionKind.CopyRightToLeft, Of(plan, "differs.txt").Kind);
        Assert.DoesNotContain(plan, a => a.RelativePath == "same.txt");
    }

    [Fact]
    public void RightToLeft_WithoutMirror_NeverDeletesOrReplacesNewerFiles()
    {
        var plan = FolderCompare.PlanSync(Sample(), L, R, SyncDirection.RightToLeft, mirror: false);
        Assert.DoesNotContain(plan, a => a.IsDelete);
        Assert.DoesNotContain(plan, a => a.RelativePath == "left.txt");
        Assert.DoesNotContain(plan, a => a.RelativePath == "lnewer.txt");
        Assert.Equal(SyncActionKind.CopyRightToLeft, Of(plan, "rnewer.txt").Kind);
    }

    [Fact]
    public void LeftToRight_Mirror_ReplacesNewerRightFiles()
    {
        var plan = FolderCompare.PlanSync(Sample(), L, R, SyncDirection.LeftToRight, mirror: true);
        Assert.Equal(SyncActionKind.CopyLeftToRight, Of(plan, "rnewer.txt").Kind);
        Assert.True(Of(plan, "rnewer.txt").Overwrites);
        Assert.Equal(SyncActionKind.DeleteRight, Of(plan, "right.txt").Kind);

        var noMirror = FolderCompare.PlanSync(Sample(), L, R, SyncDirection.LeftToRight, mirror: false);
        Assert.DoesNotContain(noMirror, a => a.RelativePath == "rnewer.txt");
    }

    [Theory]
    [InlineData(SyncDirection.LeftToRight, true)]
    [InlineData(SyncDirection.RightToLeft, false)]
    [InlineData(SyncDirection.TwoWay, true)]
    public void FileVsFolder_IsAlwaysAConflict_AndOff(SyncDirection dir, bool mirror)
    {
        var c = Of(FolderCompare.PlanSync(Sample(), L, R, dir, mirror), "clash");
        Assert.Equal(SyncActionKind.Conflict, c.Kind);
        Assert.False(c.Enabled);
    }

    [Fact]
    public void TwoWay_CopiesBothWays_AndNewerWins()
    {
        var plan = FolderCompare.PlanSync(Sample(), L, R, SyncDirection.TwoWay, mirror: false);
        Assert.Equal(SyncActionKind.CopyLeftToRight, Of(plan, "left.txt").Kind);
        Assert.Equal(SyncActionKind.CopyRightToLeft, Of(plan, "right.txt").Kind);
        Assert.Equal(SyncActionKind.CopyLeftToRight, Of(plan, "lnewer.txt").Kind);
        Assert.Equal(SyncActionKind.CopyRightToLeft, Of(plan, "rnewer.txt").Kind);
        Assert.Equal(SyncActionKind.Conflict, Of(plan, "differs.txt").Kind);
        Assert.All(plan.Where(a => a.Kind != SyncActionKind.Conflict), a => Assert.True(a.Enabled));
    }

    [Fact]
    public void WholeFolder_CoversItsChildren_ButNotSimilarNames()
    {
        var entries = new[]
        {
            RightOnly("Photos", dir: true),
            RightOnly(@"photos\a.jpg"),                         // different case: still inside
            RightOnly(@"Photos\2024\b.jpg"),
            RightOnly("Photos2", dir: true),                    // same prefix, different folder
            RightOnly(@"Photos2\c.jpg"),
        };
        var plan = FolderCompare.PlanSync(entries, L, R, SyncDirection.LeftToRight, mirror: true);

        Assert.Equal(new[] { "Photos", "Photos2" }, plan.Select(a => a.RelativePath));
        Assert.All(plan, a => Assert.Equal(SyncActionKind.DeleteRight, a.Kind));
        Assert.All(plan, a => Assert.True(a.IsDirectory));
    }

    [Fact]
    public void Planning_TouchesNothingOnDisk()
    {
        FolderCompare.PlanSync(Sample(), L, R, SyncDirection.LeftToRight, mirror: true);
        FolderCompare.PlanSync(Sample(), L, R, SyncDirection.TwoWay, mirror: true);
        Assert.False(Directory.Exists(Path.GetDirectoryName(L)));
    }

    [Fact]
    public void EveryAction_HasAReason_AndPathsUnderTheRoots()
    {
        foreach (var dir in Enum.GetValues<SyncDirection>())
            foreach (var mirror in new[] { false, true })
                foreach (var a in FolderCompare.PlanSync(Sample(), L, R, dir, mirror))
                {
                    Assert.False(string.IsNullOrWhiteSpace(a.Reason));
                    Assert.True(a.Target!.StartsWith(L) || a.Target.StartsWith(R), a.Target);
                    if (a.IsCopy) Assert.NotEqual(Path.GetDirectoryName(a.Source), Path.GetDirectoryName(a.Target));
                    if (a.IsDelete) Assert.Null(a.Source);
                }
    }
}
