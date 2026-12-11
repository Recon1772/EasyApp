using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Compare;

public static class SyncJob
{
    /// <summary>
    /// Applies the actions the user reviewed and left ticked. Copies run first, each under a temp name, and an old
    /// version goes to the Recycle Bin only once its new copy is complete (SafeReplace). Deletes run last, also to
    /// the Recycle Bin. Nothing is ever destroyed, and the whole sync is one undo step.
    /// </summary>
    public static FileJob Create(IReadOnlyList<SyncAction> actions, string leftRoot, string rightRoot, IFileSystem? fs = null)
    {
        fs ??= RealFileSystem.Instance;
        var list = actions.Where(a => a.Enabled && a.Kind != SyncActionKind.Conflict).ToList();
        return new FileJob($"Sync {Path.GetFileName(leftRoot)} ↔ {Path.GetFileName(rightRoot)} ({list.Count} actions)", job =>
        {
            job.AffectedFolders.Add(leftRoot);
            job.AffectedFolders.Add(rightRoot);
            if (SyncSafety.Overlap(leftRoot, rightRoot) is { } overlap)
            {
                job.AddError(leftRoot, overlap);
                job.Summary = "Nothing was synced";
                return;
            }
            job.Status = JobStatus.Scanning;
            long bytes = 0;
            foreach (var a in list.Where(a => a.Source != null))
                bytes += a.IsDirectory ? Measure(a.Source!) : (File.Exists(a.Source) ? new FileInfo(a.Source!).Length : 0);
            job.TotalBytes = bytes;
            job.TotalItems = list.Count;
            job.Status = JobStatus.Running;

            var created = new List<string>();
            var recycled = new List<(string, DateTime)>();
            try
            {
                // Copies first: if a copy fails or the sync is cancelled, nothing has been deleted yet.
                foreach (var a in list.Where(a => a.IsCopy))
                {
                    job.Checkpoint();
                    job.CurrentItem = a.Source!;
                    try
                    {
                        bool existed = fs.Exists(a.Target!);
                        if (existed && !WindowsRecycleBin.DriveHasRecycleBin(a.Target!, out var why))
                            throw new IOException("Not updated, so the old version is kept: " + (why ?? "this drive has no Recycle Bin."));
                        Directory.CreateDirectory(Path.GetDirectoryName(a.Target!)!);
                        if (a.IsDirectory)
                        {
                            bool made = !Directory.Exists(a.Target!);
                            Directory.CreateDirectory(a.Target!);
                            if (made) created.Add(a.Target!);
                            CopyTree(a.Source!, a.Target!, job, fs, recycled);
                        }
                        else
                        {
                            CopyOne(a.Source!, a.Target!, job, fs, recycled);
                            created.Add(a.Target!);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { job.AddError(a.Source!, ErrorText.Friendly(ex, a.Source)); }
                    job.ItemDone();
                }
                // Then deletes, deepest first.
                foreach (var a in list.Where(a => a.IsDelete).OrderByDescending(a => a.RelativePath.Length))
                {
                    job.Checkpoint();
                    job.CurrentItem = a.Target!;
                    if (fs.Exists(a.Target!))
                    {
                        var when = DateTime.UtcNow;
                        if (fs.RecycleBin.Recycle(new[] { a.Target! }, out var err)) recycled.Add((a.Target!, when));
                        else job.AddError(a.Target!, err ?? "Could not move to the Recycle Bin.");
                    }
                    job.ItemDone();
                }
            }
            finally
            {
                if (created.Count > 0 || recycled.Count > 0) job.UndoEntry = new SyncUndo(created, recycled, list.Count);
            }
            job.Summary = $"{list.Count - job.ErrorCount} action(s) applied";
        }, "sync");
    }

    private static long Measure(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }).Sum(f => f.Length); }
        catch { return 0; }
    }

    /// <summary>Copies under a temp name, then swaps it in; an old file goes to the Recycle Bin only after that (recorded for undo).</summary>
    private static void CopyOne(string src, string dst, FileJob job, IFileSystem fs, List<(string, DateTime)> recycled)
    {
        string part = SafeReplace.NewTempPath(dst);
        try
        {
            try { CopyEngine.CopyWithProgress(src, part, job); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183)
            {
                part = ""; // someone else's file took the temp name in the meantime: not ours to delete
                throw;
            }
            var r = SafeReplace.Commit(part, dst, fs.RecycleBin, recycle: true);
            if (r.RecycledUtc is { } when) recycled.Add((dst, when));
            if (r.Warning != null) job.AddError(src, r.Warning);
        }
        catch
        {
            try { if (part.Length > 0 && File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    private static void CopyTree(string src, string dst, FileJob job, IFileSystem fs, List<(string, DateTime)> recycled)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src)) { job.Checkpoint(); CopyOne(f, Path.Combine(dst, Path.GetFileName(f)), job, fs, recycled); }
        foreach (var d in Directory.EnumerateDirectories(src))
        {
            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
            CopyTree(d, Path.Combine(dst, Path.GetFileName(d)), job, fs, recycled);
        }
    }
}
