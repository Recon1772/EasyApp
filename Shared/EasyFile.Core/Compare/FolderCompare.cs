using EasyFile.Core.Hashing;

namespace EasyFile.Core.Compare;

[Flags]
public enum CompareBy { Name = 0, Size = 1, Date = 2, Hash = 4 }

public enum CompareStatus { Same, LeftOnly, RightOnly, LeftNewer, RightNewer, Different, TypeMismatch }

public sealed record EntryInfo(string FullPath, bool IsDirectory, long Size, DateTime ModifiedUtc);

public sealed record CompareEntry(string RelativePath, bool IsDirectory, EntryInfo? Left, EntryInfo? Right, CompareStatus Status)
{
    public bool IsDifferent => Status != CompareStatus.Same;
}

public sealed class CompareOptions
{
    public CompareBy By { get; set; } = CompareBy.Size | CompareBy.Date;
    public bool Recursive { get; set; } = true;
    /// <summary>FAT/exFAT store times with 2 s precision; treat closer times as equal.</summary>
    public double DateToleranceSeconds { get; set; } = 2;
    public bool IncludeHidden { get; set; } = true;
}

public enum SyncDirection { LeftToRight, RightToLeft, TwoWay }
public enum SyncActionKind { CopyLeftToRight, CopyRightToLeft, DeleteRight, DeleteLeft, Conflict }

public sealed record SyncAction(SyncActionKind Kind, string RelativePath, bool IsDirectory, string? Source, string? Target, string Reason)
{
    public bool Enabled { get; set; } = Kind != SyncActionKind.Conflict;
    /// <summary>A copy onto an existing file (an "update"): the old version goes to the Recycle Bin first.</summary>
    public bool Overwrites { get; init; }
    public bool IsDelete => Kind is SyncActionKind.DeleteLeft or SyncActionKind.DeleteRight;
    public bool IsCopy => Kind is SyncActionKind.CopyLeftToRight or SyncActionKind.CopyRightToLeft;
}

public static class FolderCompare
{
    public static IReadOnlyList<CompareEntry> Compare(string left, string right, CompareOptions o,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var result = new List<CompareEntry>();
        CompareDir(left, right, "", o, result, progress, ct);
        return result;
    }

    private static Dictionary<string, EntryInfo> ListDir(string dir, CompareOptions o)
    {
        var map = new Dictionary<string, EntryInfo>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir)) return map;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = o.IncludeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts))
        {
            bool isDir = e is DirectoryInfo;
            map[e.Name] = new EntryInfo(e.FullName, isDir, isDir ? 0 : ((FileInfo)e).Length, e.LastWriteTimeUtc);
        }
        return map;
    }

    private static void CompareDir(string left, string right, string rel, CompareOptions o, List<CompareEntry> result,
        IProgress<string>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(rel.Length == 0 ? "." : rel);
        var l = ListDir(left, o);
        var r = ListDir(right, o);
        var names = l.Keys.Union(r.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => (l.TryGetValue(n, out var a) ? a.IsDirectory : r[n].IsDirectory) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            l.TryGetValue(name, out var le);
            r.TryGetValue(name, out var re);
            string childRel = rel.Length == 0 ? name : rel + "\\" + name;

            if (le != null && re != null && le.IsDirectory != re.IsDirectory)
            {
                result.Add(new CompareEntry(childRel, le.IsDirectory, le, re, CompareStatus.TypeMismatch));
                continue;
            }
            bool isDir = (le ?? re)!.IsDirectory;
            if (le == null || re == null)
            {
                result.Add(new CompareEntry(childRel, isDir, le, re, le != null ? CompareStatus.LeftOnly : CompareStatus.RightOnly));
                // Children of a one-sided folder are listed too so a sync preview shows every file.
                if (isDir && o.Recursive) AddOneSided((le ?? re)!.FullPath, childRel, le != null, o, result, ct);
                continue;
            }
            if (isDir)
            {
                result.Add(new CompareEntry(childRel, true, le, re, CompareStatus.Same));
                if (o.Recursive) CompareDir(le.FullPath, re.FullPath, childRel, o, result, progress, ct);
                continue;
            }
            result.Add(new CompareEntry(childRel, false, le, re, CompareFiles(le, re, o, ct)));
        }
    }

    private static void AddOneSided(string dir, string rel, bool isLeft, CompareOptions o, List<CompareEntry> result, CancellationToken ct)
    {
        foreach (var e in ListDir(dir, o).Values.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.FullPath, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string childRel = rel + "\\" + Path.GetFileName(e.FullPath);
            result.Add(new CompareEntry(childRel, e.IsDirectory, isLeft ? e : null, isLeft ? null : e, isLeft ? CompareStatus.LeftOnly : CompareStatus.RightOnly));
            if (e.IsDirectory) AddOneSided(e.FullPath, childRel, isLeft, o, result, ct);
        }
    }

    public static CompareStatus CompareFiles(EntryInfo l, EntryInfo r, CompareOptions o, CancellationToken ct = default)
    {
        bool sizeDiff = (o.By & CompareBy.Size) != 0 && l.Size != r.Size;
        double dt = (l.ModifiedUtc - r.ModifiedUtc).TotalSeconds;
        bool datesDiffer = Math.Abs(dt) > o.DateToleranceSeconds;
        bool dateDiff = (o.By & CompareBy.Date) != 0 && datesDiffer;
        bool contentDiff = false;
        if ((o.By & CompareBy.Hash) != 0)
        {
            contentDiff = l.Size != r.Size ||
                          HashService.Compute(l.FullPath, HashAlgo.SHA256, null, ct) != HashService.Compute(r.FullPath, HashAlgo.SHA256, null, ct);
            // Identical bytes are "the same" whatever the timestamps say.
            if (!contentDiff) return CompareStatus.Same;
        }
        if (!sizeDiff && !dateDiff && !contentDiff) return CompareStatus.Same;
        if (datesDiffer) return dt > 0 ? CompareStatus.LeftNewer : CompareStatus.RightNewer;
        return CompareStatus.Different;
    }

    /// <summary>
    /// Turns a comparison into a list of actions. Nothing happens until the caller applies the
    /// (user-reviewed) list. Deletions only appear when mirror is on. In two-way mode, mirror plus a
    /// <paramref name="snapshot"/> of the last sync lets a deletion on one side carry over to the other.
    /// </summary>
    public static IReadOnlyList<SyncAction> PlanSync(IReadOnlyList<CompareEntry> entries, string leftRoot, string rightRoot,
        SyncDirection dir, bool mirror, SyncSnapshot? snapshot = null)
    {
        if (dir != SyncDirection.TwoWay || !mirror) snapshot = null;
        var actions = new List<SyncAction>();
        // When a folder is copied or deleted as a whole, its children need no separate action.
        var coveredPrefixes = new List<string>();
        bool Covered(string rel) => coveredPrefixes.Any(p => rel.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase));

        foreach (var e in entries)
        {
            if (Covered(e.RelativePath)) continue;
            string l = Path.Combine(leftRoot, e.RelativePath);
            string r = Path.Combine(rightRoot, e.RelativePath);
            SyncAction? a = null;
            switch (e.Status)
            {
                case CompareStatus.Same:
                    break;
                case CompareStatus.LeftOnly when snapshot != null && snapshot.Has(e.RelativePath):
                    a = Gone(e, entries, snapshot, leftSide: true, l);
                    if (a.Kind == SyncActionKind.Conflict && e.IsDirectory) coveredPrefixes.Add(e.RelativePath);
                    break;
                case CompareStatus.RightOnly when snapshot != null && snapshot.Has(e.RelativePath):
                    a = Gone(e, entries, snapshot, leftSide: false, r);
                    if (a.Kind == SyncActionKind.Conflict && e.IsDirectory) coveredPrefixes.Add(e.RelativePath);
                    break;
                case CompareStatus.LeftOnly:
                    if (dir is SyncDirection.LeftToRight or SyncDirection.TwoWay) a = new(SyncActionKind.CopyLeftToRight, e.RelativePath, e.IsDirectory, l, r, "Only on the left");
                    else if (mirror) a = new(SyncActionKind.DeleteLeft, e.RelativePath, e.IsDirectory, null, l, "Not on the right (mirror)");
                    break;
                case CompareStatus.RightOnly:
                    if (dir is SyncDirection.RightToLeft or SyncDirection.TwoWay) a = new(SyncActionKind.CopyRightToLeft, e.RelativePath, e.IsDirectory, r, l, "Only on the right");
                    else if (mirror) a = new(SyncActionKind.DeleteRight, e.RelativePath, e.IsDirectory, null, r, "Not on the left (mirror)");
                    break;
                case CompareStatus.LeftNewer:
                    if (dir == SyncDirection.RightToLeft && !mirror) break;
                    a = dir == SyncDirection.RightToLeft
                        ? new(SyncActionKind.CopyRightToLeft, e.RelativePath, false, r, l, "Left is newer, but mirror makes left match right")
                        : new(SyncActionKind.CopyLeftToRight, e.RelativePath, false, l, r, "Left is newer");
                    break;
                case CompareStatus.RightNewer:
                    if (dir == SyncDirection.LeftToRight && !mirror) break;
                    a = dir == SyncDirection.LeftToRight
                        ? new(SyncActionKind.CopyLeftToRight, e.RelativePath, false, l, r, "Right is newer, but mirror makes right match left")
                        : new(SyncActionKind.CopyRightToLeft, e.RelativePath, false, r, l, "Right is newer");
                    break;
                case CompareStatus.Different:
                    a = dir switch
                    {
                        SyncDirection.LeftToRight => new(SyncActionKind.CopyLeftToRight, e.RelativePath, false, l, r, "Content differs"),
                        SyncDirection.RightToLeft => new(SyncActionKind.CopyRightToLeft, e.RelativePath, false, r, l, "Content differs"),
                        _ => new(SyncActionKind.Conflict, e.RelativePath, false, l, r, "Differs with the same date: choose manually"),
                    };
                    break;
                case CompareStatus.TypeMismatch:
                    a = new(SyncActionKind.Conflict, e.RelativePath, e.IsDirectory, l, r, "A file on one side, a folder on the other");
                    break;
            }
            if (a == null) continue;
            if (a.IsCopy && e.Left != null && e.Right != null) a = a with { Overwrites = true };
            actions.Add(a);
            if (e.IsDirectory && a.Kind != SyncActionKind.Conflict) coveredPrefixes.Add(e.RelativePath);
        }
        return actions;
    }

    /// <summary>
    /// An item that was on both sides at the last sync and is now on one side only: it was deleted on the
    /// other side. Delete it here too, unless it (or, for a folder, anything inside it) is new or changed since.
    /// </summary>
    private static SyncAction Gone(CompareEntry e, IReadOnlyList<CompareEntry> entries, SyncSnapshot snapshot, bool leftSide, string path)
    {
        string other = leftSide ? "right" : "left", here = leftSide ? "left" : "right";
        var kind = leftSide ? SyncActionKind.DeleteLeft : SyncActionKind.DeleteRight;
        bool unchanged = snapshot.Unchanged(e.RelativePath, (leftSide ? e.Left : e.Right)!, leftSide);
        if (unchanged && e.IsDirectory)
            unchanged = entries.Where(c => c.RelativePath.StartsWith(e.RelativePath + "\\", StringComparison.OrdinalIgnoreCase))
                               .All(c => (leftSide ? c.Left : c.Right) is { } info && snapshot.Unchanged(c.RelativePath, info, leftSide));
        return unchanged
            ? new(kind, e.RelativePath, e.IsDirectory, null, path, $"Deleted on the {other} since the last sync")
            : new(SyncActionKind.Conflict, e.RelativePath, e.IsDirectory, null, path,
                  e.IsDirectory ? $"Deleted on the {other}, but has new or changed files on the {here}" : $"Deleted on the {other}, changed on the {here} since")
              { Enabled = false };
    }
}
