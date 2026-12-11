using System.Text;
using System.Text.RegularExpressions;
using EasyFile.Core.Hashing;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Text;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Tools;

// ---- folder sizes ---------------------------------------------------------------------------

public sealed class SizeNode
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool IsDirectory { get; init; }
    public long Size { get; set; }
    public int Files { get; set; }
    public List<SizeNode> Children { get; } = new();
    public SizeNode? Parent { get; init; }
}

public static class FolderSizeAnalyzer
{
    /// <summary>Builds a size tree. Junctions/symlinks are not followed; unreadable folders count as 0.</summary>
    public static SizeNode Scan(string root, IProgress<(string Folder, long Bytes)>? progress, CancellationToken ct)
    {
        var node = new SizeNode { Name = System.IO.Path.GetFileName(root.TrimEnd('\\')) is { Length: > 0 } n ? n : root, Path = root, IsDirectory = true };
        long reported = 0;
        Fill(node, progress, ref reported, ct);
        return node;
    }

    /// <summary>Removes a node (e.g. a folder sent to the Recycle Bin) and takes its size and file count off every parent.</summary>
    public static void Remove(SizeNode node)
    {
        if (node.Parent == null || !node.Parent.Children.Remove(node)) return;
        for (var p = node.Parent; p != null; p = p.Parent)
        {
            p.Size -= node.Size;
            p.Files -= node.Files;
        }
    }

    private static readonly EnumerationOptions Opts = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    private static void Fill(SizeNode node, IProgress<(string, long)>? progress, ref long reported, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IEnumerable<FileSystemInfo> entries;
        try { entries = new DirectoryInfo(node.Path).EnumerateFileSystemInfos("*", Opts).ToList(); }
        catch { return; }
        long filesSize = 0;
        int files = 0;
        foreach (var e in entries)
        {
            if (e is FileInfo f) { filesSize += f.Length; files++; continue; }
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var child = new SizeNode { Name = e.Name, Path = e.FullName, IsDirectory = true, Parent = node };
            Fill(child, progress, ref reported, ct);
            node.Children.Add(child);
        }
        if (files > 0)
            node.Children.Add(new SizeNode { Name = $"{files} file{(files == 1 ? "" : "s")} in this folder", Path = node.Path, IsDirectory = false, Size = filesSize, Files = files, Parent = node });
        node.Size = node.Children.Sum(c => c.Size);
        node.Files = node.Children.Sum(c => c.Files);
        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        reported += filesSize;
        progress?.Report((node.Path, reported));
    }
}

public readonly record struct TreemapRect(double X, double Y, double W, double H, int Index);

/// <summary>Squarified treemap layout (Bruls, Huizing, van Wijk).</summary>
public static class Treemap
{
    /// <summary>
    /// Lays out <paramref name="sizes"/> (largest first) in the rectangle. Every positive size gets at least
    /// <paramref name="minArea"/> (when they all fit), so tiny items stay visible and clickable; the big ones shrink a little to make room.
    /// </summary>
    public static List<TreemapRect> Layout(IReadOnlyList<long> sizes, double x, double y, double w, double h, double minArea = 0)
    {
        var result = new List<TreemapRect>();
        double total = sizes.Sum(s => (double)Math.Max(0, s));
        if (total <= 0 || w <= 0 || h <= 0) return result;
        var shares = sizes.Select(s => Math.Max(0, s) / total).ToList();
        int count = shares.Count(s => s > 0);
        double min = Math.Min(minArea / (w * h), 1.0 / count);
        double smallShare = shares.Count(s => s > 0 && s < min) * min, bigShare = shares.Where(s => s >= min).Sum();
        if (min > 0 && bigShare > 0)
            shares = shares.Select(s => s <= 0 ? 0 : s < min ? min : s * (1 - smallShare) / bigShare).ToList();
        var items = shares.Select((s, i) => (Area: s * w * h, Index: i)).Where(t => t.Area > 0).ToList();
        Squarify(items, new List<(double, int)>(), x, y, w, h, result);
        return result;
    }

    private static void Squarify(List<(double Area, int Index)> items, List<(double Area, int Index)> row, double x, double y, double w, double h, List<TreemapRect> result)
    {
        while (true)
        {
            if (items.Count == 0) { if (row.Count > 0) LayoutRow(row, x, y, w, h, result); return; }
            double side = Math.Min(w, h);
            var next = items[0];
            var trial = new List<(double, int)>(row) { next };
            if (row.Count == 0 || Worst(row, side) >= Worst(trial, side))
            {
                row = trial;
                items = items.Skip(1).ToList();
                continue;
            }
            (x, y, w, h) = LayoutRow(row, x, y, w, h, result);
            row = new List<(double, int)>();
        }
    }

    private static double Worst(List<(double Area, int Index)> row, double side)
    {
        double s = row.Sum(r => r.Area), max = row.Max(r => r.Area), min = row.Min(r => r.Area);
        double s2 = s * s, side2 = side * side;
        return Math.Max(side2 * max / s2, s2 / (side2 * min));
    }

    private static (double, double, double, double) LayoutRow(List<(double Area, int Index)> row, double x, double y, double w, double h, List<TreemapRect> result)
    {
        double s = row.Sum(r => r.Area);
        if (w >= h)
        {
            double colW = s / h, cy = y;
            foreach (var (a, i) in row) { double rh = a / colW; result.Add(new TreemapRect(x, cy, colW, rh, i)); cy += rh; }
            return (x + colW, y, w - colW, h);
        }
        double rowH = s / w, cx = x;
        foreach (var (a, i) in row) { double rw = a / rowH; result.Add(new TreemapRect(cx, y, rw, rowH, i)); cx += rw; }
        return (x, y + rowH, w, h - rowH);
    }
}

// ---- duplicates -----------------------------------------------------------------------------

public sealed record DuplicateFile(string Path, long Size, DateTime Modified);
public sealed record DuplicateGroup(string Hash, long Size, IReadOnlyList<DuplicateFile> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

public static class DuplicateFinder
{
    public const long PartialBytes = 64 * 1024;

    /// <summary>Same size first, then a SHA-256 of the first 64 KB, then a full SHA-256 (all through HashService). Only exact copies are grouped.</summary>
    public static List<DuplicateGroup> Find(IReadOnlyList<string> roots, long minSize, bool includeHidden, IProgress<string>? progress, CancellationToken ct)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System };
        var bySize = new Dictionary<long, List<FileInfo>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (f.Length < Math.Max(1, minSize) || !seen.Add(f.FullName)) continue;
                if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new List<FileInfo>();
                l.Add(f);
                if ((seen.Count & 1023) == 0) progress?.Report($"Listing… {seen.Count:N0} files");
            }

        var groups = new List<DuplicateGroup>();
        var candidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
        int done = 0;
        foreach (var (size, files) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Comparing {++done:N0} / {candidates.Count:N0} size groups");
            foreach (var partial in files.GroupBy(f => Hash(f.FullName, PartialBytes, ct)).Where(g => g.Key != null && g.Count() > 1))
            {
                // A file no bigger than the partial read is already fully hashed.
                var full = size <= PartialBytes ? partial.GroupBy(_ => partial.Key) : partial.GroupBy(f => Hash(f.FullName, long.MaxValue, ct));
                foreach (var g in full.Where(g => g.Key != null && g.Count() > 1))
                {
                    // One file reached through two paths (subst, mapped drive, junction, hard link) is not its own duplicate.
                    var ids = new HashSet<string>();
                    var distinct = g.OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
                                    .Where(f => FileIdentity.Key(f.FullName) is not { } id || ids.Add(id))
                                    .Select(f => new DuplicateFile(f.FullName, f.Length, f.LastWriteTime)).ToList();
                    if (distinct.Count > 1) groups.Add(new DuplicateGroup(g.Key!, size, distinct));
                }
            }
        }
        return groups.OrderByDescending(g => g.Wasted).ToList();
    }

    /// <summary>null for an unreadable file, which then never joins a group.</summary>
    private static string? Hash(string path, long limit, CancellationToken ct)
    {
        try { return HashService.ComputePrefix(path, HashAlgo.SHA256, limit, ct); }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Which files to remove to keep one per group: keep the newest (or oldest) copy.</summary>
    public static IEnumerable<string> PickForRemoval(IEnumerable<DuplicateGroup> groups, bool keepNewest) =>
        groups.SelectMany(g =>
        {
            var keep = keepNewest ? g.Files.OrderByDescending(f => f.Modified).ThenBy(f => f.Path).First()
                                  : g.Files.OrderBy(f => f.Modified).ThenBy(f => f.Path).First();
            return g.Files.Where(f => f != keep).Select(f => f.Path);
        });

    /// <summary>
    /// Re-checks a possibly old scan just before deleting. In each group the marked files are deleted only if at least
    /// one unmarked copy still exists with the group's size and hash and is not the same file as a marked one. A marked
    /// file that changed since the scan, or is the kept copy under another path, is left alone. Reads files: off the UI thread.
    /// </summary>
    public static (List<string> Delete, List<string> Problems) CheckBeforeDelete(IEnumerable<DuplicateGroup> groups, IReadOnlyCollection<string> marked, CancellationToken ct = default)
    {
        var set = new HashSet<string>(marked, StringComparer.OrdinalIgnoreCase);
        var delete = new List<string>();
        var problems = new List<string>();
        foreach (var g in groups)
        {
            var del = g.Files.Where(f => set.Contains(f.Path)).ToList();
            if (del.Count == 0) continue;
            bool Matches(DuplicateFile f)
            {
                var fi = new FileInfo(f.Path);
                return fi.Exists && fi.Length == g.Size && Hash(f.Path, long.MaxValue, ct) == g.Hash;
            }
            var kept = g.Files.Where(f => !set.Contains(f.Path))
                              .FirstOrDefault(k => Matches(k) && !del.Any(d => FileIdentity.SameFile(k.Path, d.Path)));
            if (kept == null)
            {
                problems.Add($"{System.IO.Path.GetFileName(del[0].Path)}: no unmarked copy is still there unchanged, so nothing in this group was deleted.");
                continue;
            }
            foreach (var d in del)
            {
                if (FileIdentity.SameFile(d.Path, kept.Path)) problems.Add($"{d.Path} is the same file as the kept copy {kept.Path}; not deleted.");
                else if (!Matches(d)) problems.Add($"{d.Path} is gone or changed since the scan; not deleted.");
                else delete.Add(d.Path);
            }
        }
        return (delete, problems);
    }

    /// <summary>The groups after <paramref name="removed"/> are gone; a group with one copy left is no longer a duplicate and is dropped.</summary>
    public static List<DuplicateGroup> Without(IEnumerable<DuplicateGroup> groups, IEnumerable<string> removed)
    {
        var gone = new HashSet<string>(removed, StringComparer.OrdinalIgnoreCase);
        return groups.Select(g => g with { Files = g.Files.Where(f => !gone.Contains(f.Path)).ToList() })
                     .Where(g => g.Files.Count > 1).ToList();
    }
}

// ---- image output ---------------------------------------------------------------------------

public enum ImageOutputMode { Subfolder, SameFolder, Folder }

public static class ImageOutput
{
    public const string SubfolderName = "converted";

    /// <summary>The folder a converted copy of <paramref name="source"/> goes to. Folder mode needs <paramref name="chosen"/>.</summary>
    public static string FolderFor(string source, ImageOutputMode mode, string? chosen)
    {
        string dir = Path.GetDirectoryName(source)!;
        return mode switch
        {
            ImageOutputMode.Subfolder => Path.Combine(dir, SubfolderName),
            ImageOutputMode.Folder when !string.IsNullOrWhiteSpace(chosen) => chosen,
            _ => dir,
        };
    }

    /// <summary>A name that does not exist yet, so neither the original nor any other file is ever overwritten.</summary>
    public static string Target(string source, string folder, string ext, bool resized, Func<string, bool>? exists = null) =>
        PathParser.MakeUnique(folder, Path.GetFileNameWithoutExtension(source) + (resized ? "-resized" : "") + ext, exists);
}

// ---- split / join / merge / unblock ---------------------------------------------------------

public static class SplitJoin
{
    public static FileJob Split(string file, long partSize, string outDir) => new($"Split {Path.GetFileName(file)}", job =>
    {
        if (partSize < 1024) throw new ArgumentException("Parts must be at least 1 KB.");
        long len = new FileInfo(file).Length;
        int parts = (int)((len + partSize - 1) / partSize);
        if (parts > 9999) throw new ArgumentException("That would make more than 9,999 parts.");
        job.TotalBytes = len;
        job.AffectedFolders.Add(outDir);
        var created = new List<string>();
        using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var buf = new byte[1 << 20];
        string? current = null; // the part being written; removed if the split stops before it is complete
        try
        {
            for (int p = 1; p <= parts; p++)
            {
                string target = Path.Combine(outDir, $"{Path.GetFileName(file)}.{p:000}");
                if (File.Exists(target)) throw new IOException($"\"{Path.GetFileName(target)}\" already exists.");
                using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                {
                    current = target;
                    long remaining = Math.Min(partSize, len - (p - 1) * partSize);
                    while (remaining > 0)
                    {
                        job.Checkpoint();
                        int n = src.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
                        if (n <= 0) break;
                        dst.Write(buf, 0, n);
                        remaining -= n;
                        job.AddBytes(n);
                    }
                }
                created.Add(target);
                current = null;
                job.CurrentItem = target;
            }
        }
        catch (Exception ex)
        {
            if (current != null) { try { File.Delete(current); } catch { } }
            // Parts already finished stay, with an undo step (a cancelled or failed job still offers Ctrl+Z).
            if (created.Count > 0) job.UndoEntry = new CopyUndo(created);
            if (ex is OperationCanceledException) throw;
            job.AddError(file, ErrorText.Friendly(ex, file) + (created.Count > 0 ? $" {created.Count} of {parts} part(s) were made; Ctrl+Z removes them." : ""));
            return;
        }
        job.UndoEntry = new CopyUndo(created);
        job.Outputs.AddRange(created.Take(1));
        job.Summary = $"{parts} parts";
    }, "split");

    /// <summary>Given "name.ext.001", finds .002, .003… and joins them into "name.ext".</summary>
    public static IReadOnlyList<string> Parts(string first)
    {
        var m = Regex.Match(first, @"^(.*)\.(\d{3})$");
        if (!m.Success) return Array.Empty<string>();
        var list = new List<string>();
        for (int i = int.Parse(m.Groups[2].Value); ; i++)
        {
            string p = $"{m.Groups[1].Value}.{i:000}";
            if (!File.Exists(p)) break;
            list.Add(p);
        }
        return list;
    }

    public static FileJob Join(string firstPart, string target) => new($"Join into {Path.GetFileName(target)}", job =>
    {
        var parts = Parts(firstPart);
        if (parts.Count == 0) throw new ArgumentException("Pick the first part (ends in .001).");
        if (File.Exists(target)) throw new IOException($"\"{Path.GetFileName(target)}\" already exists.");
        job.TotalBytes = parts.Sum(p => new FileInfo(p).Length);
        job.AffectedFolders.Add(Path.GetDirectoryName(target)!);
        string part = target + ".nfpart";
        try
        {
            using (var dst = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
            {
                var buf = new byte[1 << 20];
                foreach (var p in parts)
                {
                    job.CurrentItem = p;
                    using var src = File.OpenRead(p);
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0) { job.Checkpoint(); dst.Write(buf, 0, n); job.AddBytes(n); }
                }
            }
            File.Move(part, target);
        }
        catch { try { File.Delete(part); } catch { } throw; }
        job.UndoEntry = new CopyUndo(new[] { target });
        job.Outputs.Add(target);
        job.Summary = $"{parts.Count} parts joined";
    }, "join");
}

public static class TextTools
{
    /// <summary>Concatenates text files (in the given order) into a new UTF-8 file, one blank line between them.</summary>
    public static void Merge(IReadOnlyList<string> files, string target, bool headers)
    {
        if (File.Exists(target)) throw new IOException($"\"{Path.GetFileName(target)}\" already exists.");
        var sb = new StringBuilder();
        foreach (var f in files)
        {
            byte[] bytes = File.ReadAllBytes(f);
            if (TextEncoding.LooksBinary(bytes)) throw new InvalidDataException($"\"{Path.GetFileName(f)}\" is not a text file.");
            string text = TextEncoding.Decode(bytes, TextEncoding.Detect(bytes));
            if (headers) sb.Append("===== ").Append(Path.GetFileName(f)).AppendLine(" =====");
            sb.Append(text);
            if (!text.EndsWith('\n')) sb.AppendLine();
            sb.AppendLine();
        }
        File.WriteAllText(target, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Removes the "downloaded from the internet" mark (Zone.Identifier stream). Returns true if one was removed.</summary>
    public static bool Unblock(string file)
    {
        string ads = file + ":Zone.Identifier";
        if (!DeleteFileW(ads)) return false;
        return true;
    }

    public static bool IsBlocked(string file)
    {
        try
        {
            using var h = CreateFileW(file + ":Zone.Identifier", 0x80000000, 1, IntPtr.Zero, 3, 0, IntPtr.Zero);
            return !h.IsInvalid;
        }
        catch { return false; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteFileW(string path);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
}
