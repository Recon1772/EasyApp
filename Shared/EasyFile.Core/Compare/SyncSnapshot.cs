using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EasyFile.Core.Compare;

/// <summary>
/// What was in sync on both sides after the last real sync of a folder pair. Two-way sync uses it to tell
/// "deleted on the other side" (in the snapshot, unchanged since) from "new on this side" (not in the snapshot).
/// </summary>
public sealed class SyncSnapshot
{
    public sealed record Item(bool Dir, long LeftSize, DateTime LeftUtc, long RightSize, DateTime RightUtc);

    public string Left { get; init; } = "";
    public string Right { get; init; } = "";
    public DateTime TakenUtc { get; init; }
    public Dictionary<string, Item> Items { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Everything a comparison found the same on both sides.</summary>
    public static SyncSnapshot From(string left, string right, IEnumerable<CompareEntry> entries)
    {
        var s = new SyncSnapshot { Left = left, Right = right, TakenUtc = DateTime.UtcNow };
        foreach (var e in entries)
            if (e.Status == CompareStatus.Same && e.Left != null && e.Right != null)
                s.Items[e.RelativePath] = new Item(e.IsDirectory, e.Left.Size, e.Left.ModifiedUtc, e.Right.Size, e.Right.ModifiedUtc);
        return s;
    }

    public bool Has(string rel) => Items.ContainsKey(rel);

    /// <summary>True when the item was synced last time and the copy still on <paramref name="leftSide"/> has not changed since.</summary>
    public bool Unchanged(string rel, EntryInfo now, bool leftSide)
    {
        if (!Items.TryGetValue(rel, out var i) || i.Dir != now.IsDirectory) return false;
        if (i.Dir) return true;
        long size = leftSide ? i.LeftSize : i.RightSize;
        DateTime when = leftSide ? i.LeftUtc : i.RightUtc;
        return size == now.Size && Math.Abs((now.ModifiedUtc - when).TotalSeconds) <= 2;
    }

    // ---- storage: one file per folder pair -----------------------------------------------------

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string FileFor(string folder, string left, string right)
    {
        string key = (left.TrimEnd('\\') + "|" + right.TrimEnd('\\')).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        return Path.Combine(folder, $"pair-{hash}.json");
    }

    /// <summary>null when the pair was never synced (or the file is unreadable): then nothing counts as deleted.</summary>
    public static SyncSnapshot? Load(string folder, string left, string right)
    {
        try
        {
            string path = FileFor(folder, left, right);
            if (!File.Exists(path)) return null;
            var s = JsonSerializer.Deserialize<SyncSnapshot>(File.ReadAllText(path), Json);
            if (s == null || !string.Equals(s.Left.TrimEnd('\\'), left.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                          || !string.Equals(s.Right.TrimEnd('\\'), right.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
            // Json gives a case-sensitive dictionary back; paths on Windows are not.
            return new SyncSnapshot { Left = s.Left, Right = s.Right, TakenUtc = s.TakenUtc, Items = new(s.Items, StringComparer.OrdinalIgnoreCase) };
        }
        catch { return null; }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = FileFor(folder, Left, Right), tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
