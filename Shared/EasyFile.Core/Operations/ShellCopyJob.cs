using EasyFile.Core.Hashing;
using EasyFile.Core.IO;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Operations;

/// <summary>
/// Copy / move on the local file system through Windows' file operation engine. Files asks Replace / Skip /
/// Keep both first (its own dialog), sends a replaced item to the Recycle Bin before Windows copies over it (so
/// undo can bring it back), then runs everything as one shell operation with Windows' progress window.
/// </summary>
public static class ShellCopyJob
{
    public static FileJob Create(IReadOnlyList<string> sources, string destDir, CopyOptions options,
        IConflictResolver resolver, IFileSystem? fs = null)
    {
        fs ??= RealFileSystem.Instance;
        string verb = options.Move ? "Move" : "Copy";
        string what = sources.Count == 1 ? $"\"{Path.GetFileName(sources[0].TrimEnd('\\'))}\"" : $"{sources.Count} items";
        string destName = Path.GetFileName(destDir.TrimEnd('\\'));
        if (destName.Length == 0) destName = destDir;
        return new FileJob($"{verb} {what} to {destName}",
            j => new Runner(j, sources, destDir, options, resolver, fs).Run(), options.Move ? "move" : "copy");
    }

    private sealed record Item(string Src, string Dst, bool IsDir, bool TopLevel, DateTime? ReplacedUtc);

    private sealed class Runner
    {
        private readonly FileJob _job;
        private readonly IReadOnlyList<string> _sources;
        private readonly string _dest;
        private readonly CopyOptions _o;
        private readonly IConflictResolver _resolver;
        private readonly IFileSystem _fs;
        private ConflictChoice? _applyAllFiles, _applyAllDirs;

        private readonly List<Item> _queue = new();
        private readonly List<(string Src, string Dst, bool TopLevel)> _merged = new();
        private readonly List<string> _created = new();
        private readonly List<(string From, string To)> _moved = new();
        private readonly List<string> _removedSourceDirs = new();
        private readonly List<(string, DateTime)> _replaced = new();

        public Runner(FileJob job, IReadOnlyList<string> sources, string dest, CopyOptions o, IConflictResolver resolver, IFileSystem fs)
        {
            _job = job; _sources = sources; _dest = PathParser.Normalize(dest); _o = o; _resolver = resolver; _fs = fs;
        }

        public void Run()
        {
            if (!Directory.Exists(_dest)) throw new IOException($"The destination folder \"{_dest}\" does not exist.");
            _job.AffectedFolders.Add(_dest);

            // ---- scan and ask --------------------------------------------------------------
            _job.Status = JobStatus.Scanning;
            foreach (var raw in _sources)
            {
                _job.Checkpoint();
                string src = PathParser.Normalize(raw);
                bool isDir = Directory.Exists(src);
                if (!isDir && !File.Exists(src)) { _job.AddError(src, "It no longer exists."); continue; }
                string name = Path.GetFileName(src.TrimEnd('\\'));
                if (string.IsNullOrEmpty(name)) { _job.AddError(src, "Drives cannot be copied as a whole; open the drive and select its contents."); continue; }
                if (isDir && PathParser.IsSameOrInside(src, _dest)) { _job.AddError(src, "A folder cannot be copied or moved into itself."); continue; }
                string dst = Path.Combine(_dest, name);
                _job.AffectedFolders.Add(Path.GetDirectoryName(src) ?? src);
                try
                {
                    if (PathParser.PathEquals(src, dst))
                    {
                        if (_o.Move) continue; // moving into the folder it is already in: nothing to do
                        Queue(src, PathParser.MakeUnique(_dest, name), isDir, true, null);
                        continue;
                    }
                    Plan(src, dst, isDir, topLevel: true);
                }
                catch (OperationCanceledException) { Undo(); throw; }
                catch (Exception ex) { _job.AddError(src, ErrorText.Friendly(ex, src)); }
            }

            long bytes = 0;
            foreach (var q in _queue) bytes += q.IsDir ? Measure(q.Src) : SizeOf(q.Src);
            _job.TotalBytes = bytes;
            _job.TotalItems = _queue.Count;
            _job.Status = JobStatus.Running;

            // ---- Windows does the work ------------------------------------------------------
            var op = new ShellFileOperation();
            foreach (var q in _queue)
            {
                string folder = Path.GetDirectoryName(q.Dst)!;
                string? newName = Path.GetFileName(q.Dst) == Path.GetFileName(q.Src.TrimEnd('\\')) ? null : Path.GetFileName(q.Dst);
                if (_o.Move) op.Move(q.Src, folder, newName); else op.Copy(q.Src, folder, newName);
            }
            var results = op.Run(_job, _job.SetFraction, out bool cancelled);

            for (int i = 0; i < _queue.Count; i++)
            {
                var q = _queue[i];
                var r = results[i];
                if (!r.Done)
                {
                    // Windows did not put the new item there: bring back the one Files moved to the bin for it.
                    if (q.ReplacedUtc is { } when && !_fs.Exists(q.Dst)) PutBack(q.Dst, when);
                    continue;
                }
                string to = r.NewPath ?? q.Dst;
                if (_o.Move) _moved.Add((q.Src, to)); else _created.Add(to);
                if (q.TopLevel) _job.Outputs.Add(to);
                _job.ItemDone();
            }
            foreach (var m in _merged.Where(m => m.TopLevel)) _job.Outputs.Add(m.Dst);

            if (_o.Move) RemoveEmptyMergedSources();
            if (_o.Verify && !_o.Move && !cancelled) Verify(results);
            Undo();
            if (cancelled) throw new OperationCanceledException();
            _job.Summary = $"{_moved.Count + _created.Count} item(s), {Format.Size(_job.DoneBytes)}";
        }

        /// <summary>Decides one item: queue it as it is, merge a folder into an existing one, or ask about a clash.</summary>
        private void Plan(string src, string dst, bool srcIsDir, bool topLevel)
        {
            _job.Checkpoint();
            _job.CurrentItem = src;
            if (!_fs.Exists(dst)) { Queue(src, dst, srcIsDir, topLevel, null); return; }
            if (FileIdentity.SameFile(src, dst)) { _job.AddError(src, SameItemMessage); return; }

            bool dstIsDir = Directory.Exists(dst);
            bool srcIsLink = srcIsDir && (File.GetAttributes(src) & FileAttributes.ReparsePoint) != 0;
            if (srcIsDir && dstIsDir && !srcIsLink)
            {
                // Folder into an existing folder: merge, deciding each clash inside on its own.
                _merged.Add((src, dst, topLevel));
                List<FileSystemInfo> children;
                try { children = new DirectoryInfo(src).EnumerateFileSystemInfos("*", Everything).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _job.AddError(src, ErrorText.Friendly(ex, src));
                    return;
                }
                foreach (var c in children) Plan(c.FullName, Path.Combine(dst, c.Name), c is DirectoryInfo, false);
                return;
            }

            switch (AskConflict(src, dst, srcIsDir, dstIsDir))
            {
                case ConflictChoice.Skip:
                    return;
                case ConflictChoice.KeepBoth:
                    Queue(src, PathParser.MakeUnique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst)), srcIsDir, topLevel, null);
                    return;
                case ConflictChoice.Replace:
                    // The old item goes to the Recycle Bin first (never deleted for good), so undo can bring it back.
                    var when = DateTime.UtcNow;
                    if (!_fs.RecycleBin.Recycle(new[] { dst }, out var err))
                    {
                        _job.AddError(src, $"Kept the existing \"{Path.GetFileName(dst)}\": it could not go to the Recycle Bin. {err}");
                        return;
                    }
                    _replaced.Add((dst, when));
                    Queue(src, dst, srcIsDir, topLevel, when);
                    return;
            }
        }

        private void Queue(string src, string dst, bool isDir, bool topLevel, DateTime? replacedUtc) =>
            _queue.Add(new Item(src, dst, isDir, topLevel, replacedUtc));

        private ConflictChoice AskConflict(string src, string dst, bool srcIsDir, bool dstIsDir)
        {
            var remembered = srcIsDir ? _applyAllDirs : _applyAllFiles;
            if (remembered is { } r) return r;
            FileSystemInfo s = srcIsDir ? new DirectoryInfo(src) : new FileInfo(src);
            FileSystemInfo t = dstIsDir ? new DirectoryInfo(dst) : new FileInfo(dst);
            var info = new ConflictInfo(src, dst, srcIsDir, dstIsDir,
                s is FileInfo sf ? sf.Length : -1, s.LastWriteTime, t is FileInfo tf ? tf.Length : -1, t.LastWriteTime);
            var res = _resolver.Resolve(info, _job.Token);
            if (res.ApplyToAll)
            {
                if (srcIsDir) _applyAllDirs = res.Choice; else _applyAllFiles = res.Choice;
            }
            if (res.Choice == ConflictChoice.Cancel) { _job.Cancel(); throw new OperationCanceledException(); }
            return res.Choice;
        }

        private void PutBack(string path, DateTime when)
        {
            if (_fs.RecycleBin.TryRestore(path, when, out var err))
            {
                _replaced.RemoveAll(x => PathParser.PathEquals(x.Item1, path));
                _job.AddError(path, $"Kept the existing \"{Path.GetFileName(path)}\" (the new one did not arrive).");
            }
            else _job.AddError(path, $"The old \"{Path.GetFileName(path)}\" is in the Recycle Bin and the new one did not arrive. {err}");
        }

        /// <summary>After a merge-move, source folders whose contents all moved are removed, deepest first.</summary>
        private void RemoveEmptyMergedSources()
        {
            foreach (var m in _merged.OrderByDescending(m => m.Src.Length))
            {
                try
                {
                    if (!Directory.Exists(m.Src) || Directory.EnumerateFileSystemEntries(m.Src).Any()) continue;
                    new DirectoryInfo(m.Src).Attributes = FileAttributes.Directory;
                    Directory.Delete(m.Src, false);
                    _removedSourceDirs.Add(m.Src);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _job.AddError(m.Src, "Moved the contents but could not remove the original folder: " + ErrorText.Friendly(ex, m.Src));
                }
            }
        }

        /// <summary>"Verify after copy": compares every copied file with its source. A mismatch is reported, nothing is deleted.</summary>
        private void Verify(IReadOnlyList<ShellItemResult> results)
        {
            for (int i = 0; i < _queue.Count; i++)
            {
                if (!results[i].Done) continue;
                string src = _queue[i].Src, dst = results[i].NewPath ?? _queue[i].Dst;
                var pairs = _queue[i].IsDir
                    ? Directory.EnumerateFiles(src, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
                        .Select(f => (f, Path.Combine(dst, Path.GetRelativePath(src, f))))
                    : new[] { (src, dst) };
                foreach (var (a, b) in pairs)
                {
                    _job.Checkpoint();
                    _job.CurrentItem = "Verifying " + Path.GetFileName(a);
                    try
                    {
                        if (!HashService.FilesEqual(a, b, _job.Token))
                            _job.AddError(b, $"Verification failed: \"{Path.GetFileName(b)}\" does not match the original. Copy it again.");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _job.AddError(b, "Could not verify: " + ErrorText.Friendly(ex, b));
                    }
                }
            }
        }

        private void Undo()
        {
            if (_o.Move)
            {
                if (_moved.Count > 0 || _replaced.Count > 0)
                    _job.UndoEntry = new MoveUndoWithCleanup(_moved.ToList(), _removedSourceDirs.ToList(), _replaced.ToList(), Array.Empty<string>());
            }
            else if (_created.Count > 0 || _replaced.Count > 0)
                _job.UndoEntry = new CopyUndo(_created.ToList(), _replaced.ToList());
        }

        private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

        private static long SizeOf(string file)
        {
            try { return new FileInfo(file).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; } // progress total only
        }

        private long Measure(string dir)
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return 0;
            long bytes = 0;
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                _job.Checkpoint();
                string d = stack.Pop();
                try
                {
                    foreach (var fsi in new DirectoryInfo(d).EnumerateFileSystemInfos("*", Everything))
                    {
                        if (fsi is FileInfo fi) bytes += fi.Length;
                        else if ((fsi.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(fsi.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoreLog.Info($"Scan skipped {d}: {ex.Message}"); }
            }
            return bytes;
        }

        private const string SameItemMessage =
            "Skipped: the source and the target are the same item, reached through another path (a network path, mapped or subst drive, or link).";
    }
}
