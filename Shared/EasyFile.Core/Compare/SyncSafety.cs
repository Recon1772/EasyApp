using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.Core.Compare;

/// <summary>
/// Checks before a sync: folders that overlap are refused, and plans that look like a wrong or empty
/// folder get a warning with the numbers. Touches the file system: call it off the UI thread.
/// </summary>
public static class SyncSafety
{
    /// <summary>Why these two folders can't be synced (same folder, or one inside the other, also through other paths), or null.</summary>
    public static string? Overlap(string left, string right)
    {
        if (PathParser.PathEquals(left, right) || FileIdentity.SameFile(left, right))
            return "Both sides are the same folder (perhaps reached through a network path, mapped or subst drive, or link). Pick two different folders.";
        if (Inside(left, right) || Inside(right, left))
            return "One folder is inside the other, so a sync would copy or delete itself. Pick two separate folders.";
        return null;
    }

    /// <summary>True when <paramref name="child"/> is inside <paramref name="parent"/>, by path text or because one of its parent folders is the same folder.</summary>
    private static bool Inside(string child, string parent)
    {
        if (PathParser.IsSameOrInside(parent, child)) return true;
        for (var d = Path.GetDirectoryName(Path.GetFullPath(child).TrimEnd('\\')); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (FileIdentity.SameFile(d, parent)) return true;
        return false;
    }

    /// <summary>
    /// Warnings to show before the plan review: an empty side, more than half of one side's files deleted, or
    /// (for a saved pair) a drive whose volume ID differs from the last sync. Empty when nothing looks wrong.
    /// </summary>
    public static IReadOnlyList<string> Warnings(IReadOnlyList<CompareEntry> entries, IReadOnlyList<SyncAction> actions,
        SyncPair? pair = null, string? leftVolume = null, string? rightVolume = null)
    {
        var list = new List<string>();
        int leftFiles = entries.Count(e => !e.IsDirectory && e.Left != null);
        int rightFiles = entries.Count(e => !e.IsDirectory && e.Right != null);
        bool leftEmpty = !entries.Any(e => e.Left != null), rightEmpty = !entries.Any(e => e.Right != null);
        if (leftEmpty && !rightEmpty) list.Add($"The left folder is empty, while the right has {rightFiles:N0} file(s). Is it the right folder or drive?");
        if (rightEmpty && !leftEmpty) list.Add($"The right folder is empty, while the left has {leftFiles:N0} file(s). Is it the right folder or drive?");

        foreach (var (kind, name, total) in new[] { (SyncActionKind.DeleteLeft, "left", leftFiles), (SyncActionKind.DeleteRight, "right", rightFiles) })
        {
            var deleted = new HashSet<string>(actions.Where(a => a.Kind == kind).Select(a => a.RelativePath), StringComparer.OrdinalIgnoreCase);
            if (deleted.Count == 0 || total == 0) continue;
            int count = entries.Count(e => !e.IsDirectory && (kind == SyncActionKind.DeleteLeft ? e.Left : e.Right) != null && IsUnder(e.RelativePath, deleted));
            if (count * 2 > total)
                list.Add($"This sync deletes {count:N0} of the {total:N0} file(s) on the {name} ({count * 100 / total}%).");
        }

        if (pair != null)
        {
            if (Differs(pair.LeftVolume, leftVolume))
                list.Add($"The left drive is not the one used at the last sync of \"{pair.Name}\" (volume {leftVolume}, was {pair.LeftVolume}). It may be a different drive with the same letter.");
            if (Differs(pair.RightVolume, rightVolume))
                list.Add($"The right drive is not the one used at the last sync of \"{pair.Name}\" (volume {rightVolume}, was {pair.RightVolume}). It may be a different drive with the same letter.");
        }
        return list;
    }

    private static bool Differs(string? saved, string? now) =>
        !string.IsNullOrEmpty(saved) && !string.IsNullOrEmpty(now) && !string.Equals(saved, now, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the path or one of its parent folders is in the set.</summary>
    private static bool IsUnder(string rel, HashSet<string> set)
    {
        for (string? p = rel; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if (set.Contains(p)) return true;
        return false;
    }

    /// <summary>The saved pair for these two folders, if any.</summary>
    public static SyncPair? FindPair(IEnumerable<SyncPair> pairs, string left, string right) =>
        pairs.FirstOrDefault(p => PathParser.PathEquals(p.Left, left) && PathParser.PathEquals(p.Right, right));
}
