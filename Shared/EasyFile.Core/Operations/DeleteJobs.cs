using EasyFile.Core.IO;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Operations;

public static class DeleteJobs
{
    /// <summary>Moves items to the Recycle Bin in chunks (so progress moves) and records one undo step.</summary>
    public static FileJob Recycle(IReadOnlyList<string> paths, IFileSystem? fs = null)
    {
        fs ??= RealFileSystem.Instance;
        string what = paths.Count == 1 ? $"\"{Path.GetFileName(paths[0].TrimEnd('\\'))}\"" : $"{paths.Count} items";
        return new FileJob($"Delete {what} to Recycle Bin", job =>
        {
            if (fs.RecycleBin is WindowsRecycleBin) { RecycleWithShell(paths, job); return; }
            var start = DateTime.UtcNow;
            var done = new List<string>();
            job.TotalItems = paths.Count;
            foreach (var p in paths) job.AffectedFolders.Add(Path.GetDirectoryName(p.TrimEnd('\\')) ?? p);
            try
            {
                foreach (var chunk in paths.Chunk(100))
                {
                    job.Checkpoint();
                    job.CurrentItem = chunk[0];
                    // Remembered so that, if the bin fails part-way, the items it did move can be told from ones that were never there.
                    var existed = chunk.Where(fs.Exists).ToList();
                    if (fs.RecycleBin.Recycle(chunk, out var err))
                    {
                        done.AddRange(chunk);
                        foreach (var _ in chunk) job.ItemDone();
                    }
                    else
                    {
                        // The bin may have moved part of the chunk before failing: those items belong in the undo step.
                        foreach (var p in existed)
                            if (!fs.Exists(p)) { done.Add(p); job.ItemDone(); }
                        job.AddError(chunk.Length == 1 ? chunk[0] : "", err ?? "The Recycle Bin refused the items.");
                        break;
                    }
                }
            }
            finally
            {
                if (done.Count > 0) job.UndoEntry = new RecycleUndo(done, start);
                job.Summary = $"{done.Count} item(s) in the Recycle Bin";
            }
        }, "delete");
    }

    /// <summary>
    /// Del with the real bin: Windows' file operation engine (its progress window, Retry/Skip for files in use, the
    /// admin prompt). An item the bin can't take is refused with the reason, never deleted for good.
    /// </summary>
    private static void RecycleWithShell(IReadOnlyList<string> paths, FileJob job)
    {
        var start = DateTime.UtcNow;
        var done = new List<string>();
        var op = new ShellFileOperation { Recycle = true };
        var queued = new List<string>();
        foreach (var p in paths)
        {
            job.AffectedFolders.Add(Path.GetDirectoryName(p.TrimEnd('\\')) ?? p);
            if (!WindowsRecycleBin.CanTake(p, out var why)) { job.AddError(p, why ?? "The Recycle Bin can't take this item."); continue; }
            op.Delete(p);
            queued.Add(p);
        }
        job.TotalItems = queued.Count;
        bool cancelled = false;
        try
        {
            var results = op.Run(job, job.SetFraction, out cancelled);
            for (int i = 0; i < results.Count; i++)
                if (results[i].Done && !File.Exists(queued[i]) && !Directory.Exists(queued[i])) done.Add(queued[i]);
        }
        finally
        {
            if (done.Count > 0) job.UndoEntry = new RecycleUndo(done, start);
            job.Summary = $"{done.Count} item(s) in the Recycle Bin";
        }
        if (cancelled) throw new OperationCanceledException();
    }

    /// <summary>
    /// Permanent delete (Shift+Del, after confirmation), through Windows' file operation engine. Links are removed
    /// as links: their targets are never touched (covered by a test with a junction).
    /// </summary>
    public static FileJob Permanent(IReadOnlyList<string> paths)
    {
        string what = paths.Count == 1 ? $"\"{Path.GetFileName(paths[0].TrimEnd('\\'))}\"" : $"{paths.Count} items";
        return new FileJob($"Permanently delete {what}", job =>
        {
            job.Status = JobStatus.Scanning;
            int total = 0;
            foreach (var p in paths) { job.Checkpoint(); total += Count(p); }
            job.TotalItems = total;
            job.Status = JobStatus.Running;
            var op = new ShellFileOperation();
            foreach (var p in paths)
            {
                job.AffectedFolders.Add(Path.GetDirectoryName(p.TrimEnd('\\')) ?? p);
                op.Delete(p);
            }
            var results = op.Run(job, job.SetFraction, out bool cancelled);
            if (cancelled) throw new OperationCanceledException();
            job.Summary = $"{results.Count(r => r.Done)} of {paths.Count} item(s) deleted";
        }, "delete");
    }

    /// <summary>For counting: a folder that can't be listed throws (with IgnoreInaccessible it would just look empty).</summary>
    private static readonly EnumerationOptions EverythingStrict = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private static int Count(string path)
    {
        if (!Directory.Exists(path)) return 1;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return 1;
        int n = 1;
        try
        {
            foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", EverythingStrict))
                n += e is DirectoryInfo ? Count(e.FullName) : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Only the progress total is short; each item's own delete still reports its error.
            CoreLog.Info($"Could not count the contents of {path}: {ex.Message}");
        }
        return n;
    }

    /// <summary>Totals for the Shift+Del confirmation ("Delete 12 items (3.4 GB) permanently?").</summary>
    public static (int Items, long Bytes) Measure(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var (items, bytes, _) = MeasureWithUnreadable(paths, ct);
        return (items, bytes);
    }

    /// <summary>Like <see cref="Measure"/>, plus how many folders could not be listed (their contents are not in the totals).</summary>
    public static (int Items, long Bytes, int Unreadable) MeasureWithUnreadable(IEnumerable<string> paths, CancellationToken ct = default)
    {
        int items = 0, unreadable = 0;
        long bytes = 0;
        foreach (var p in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(p)) { items++; bytes += new FileInfo(p).Length; continue; }
            if (!Directory.Exists(p)) continue;
            items++;
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) continue;
            var stack = new Stack<string>();
            stack.Push(p);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                try
                {
                    // ToList: a folder that fails part-way is not counted twice.
                    foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", EverythingStrict).ToList())
                    {
                        items++;
                        if (e is FileInfo f) bytes += f.Length;
                        else if ((e.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(e.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    unreadable++;
                    CoreLog.Info($"Could not measure {dir}: {ex.Message}");
                }
            }
        }
        return (items, bytes, unreadable);
    }
}
