using System.ComponentModel;
using System.Runtime.InteropServices;
using EasyFile.Core.Hashing;
using EasyFile.Core.IO;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Operations;

public enum ConflictChoice { Replace, Skip, KeepBoth, Cancel }

public sealed record ConflictInfo(string Source, string Target, bool SourceIsDirectory, bool TargetIsDirectory,
    long SourceSize, DateTime SourceModified, long TargetSize, DateTime TargetModified);

public sealed record ConflictResolution(ConflictChoice Choice, bool ApplyToAll = false);

/// <summary>Asks the user what to do. Called on the worker thread; UI implementations block on the dispatcher.</summary>
public interface IConflictResolver
{
    ConflictResolution Resolve(ConflictInfo info, CancellationToken ct);
}

/// <summary>Resolver with a fixed answer (tests, and "skip existing" style batch actions).</summary>
public sealed class FixedResolver : IConflictResolver
{
    private readonly ConflictChoice _choice;
    public FixedResolver(ConflictChoice choice) { _choice = choice; }
    public int Calls { get; private set; }
    public ConflictResolution Resolve(ConflictInfo info, CancellationToken ct) { Calls++; return new(_choice); }
}

public sealed class CopyOptions
{
    public bool Move { get; set; }
    /// <summary>Re-read source and copy and compare SHA-256 after each file.</summary>
    public bool Verify { get; set; }
    /// <summary>Files that get replaced go to the Recycle Bin first (so undo can bring them back).</summary>
    public bool RecycleReplaced { get; set; } = true;
}

public static class CopyEngine
{
    public static FileJob CreateJob(IReadOnlyList<string> sources, string destDir, CopyOptions options,
        IConflictResolver resolver, IFileSystem? fs = null)
    {
        fs ??= RealFileSystem.Instance;
        string verb = options.Move ? "Move" : "Copy";
        string what = sources.Count == 1 ? $"\"{Path.GetFileName(sources[0].TrimEnd('\\'))}\"" : $"{sources.Count} items";
        string destName = Path.GetFileName(destDir.TrimEnd('\\'));
        if (destName.Length == 0) destName = destDir;
        var job = new FileJob($"{verb} {what} to {destName}",
            j => new Runner(j, sources, destDir, options, resolver, fs).Run(), options.Move ? "move" : "copy");
        return job;
    }

    private sealed class Runner
    {
        private readonly FileJob _job;
        private readonly IReadOnlyList<string> _sources;
        private readonly string _dest;
        private readonly CopyOptions _o;
        private readonly IConflictResolver _resolver;
        private readonly IFileSystem _fs;
        private ConflictChoice? _applyAllFiles;
        private ConflictChoice? _applyAllDirs;

        private readonly List<string> _created = new();
        private readonly List<(string From, string To)> _moved = new();
        private readonly List<string> _removedSourceDirs = new();
        private readonly List<string> _createdDestDirs = new();
        private readonly List<(string, DateTime)> _replaced = new();

        public Runner(FileJob job, IReadOnlyList<string> sources, string dest, CopyOptions o, IConflictResolver resolver, IFileSystem fs)
        {
            _job = job; _sources = sources; _dest = PathParser.Normalize(dest); _o = o; _resolver = resolver; _fs = fs;
        }

        public void Run()
        {
            if (!Directory.Exists(_dest)) throw new DirectoryNotFoundException($"The destination folder \"{_dest}\" does not exist.");
            _job.AffectedFolders.Add(_dest);

            // ---- scan -------------------------------------------------------------------
            _job.Status = JobStatus.Scanning;
            long bytes = 0;
            int items = 0;
            var plan = new List<(string Src, string Dst, bool Fast)>();
            foreach (var raw in _sources)
            {
                _job.Checkpoint();
                string src = PathParser.Normalize(raw);
                bool isDir = Directory.Exists(src);
                if (!isDir && !File.Exists(src)) { _job.AddError(src, "It no longer exists."); continue; }
                string name = Path.GetFileName(src.TrimEnd('\\'));
                if (string.IsNullOrEmpty(name)) { _job.AddError(src, "Drives cannot be copied as a whole; open the drive and select its contents."); continue; }
                string dst = Path.Combine(_dest, name);
                if (isDir && PathParser.IsSameOrInside(src, _dest))
                {
                    _job.AddError(src, "A folder cannot be copied or moved into itself.");
                    continue;
                }
                if (PathParser.PathEquals(src, dst))
                {
                    if (_o.Move) { continue; } // moving into the folder it is already in: nothing to do
                    dst = PathParser.MakeUnique(_dest, name);
                }
                else if (FileIdentity.SameFile(src, dst))
                {
                    _job.AddError(src, SameItemMessage);
                    continue;
                }
                _job.AffectedFolders.Add(Path.GetDirectoryName(src) ?? src);
                bool fast = _o.Move && RealFileSystem.SameVolume(src, _dest) && !_fs.Exists(dst);
                plan.Add((src, dst, fast));
                if (fast) { items++; continue; }
                if (isDir)
                {
                    var (b, n) = Measure(src);
                    bytes += b; items += n + 1;
                }
                else
                {
                    bytes += new FileInfo(src).Length; items++;
                }
            }
            _job.TotalBytes = bytes;
            _job.TotalItems = items;
            _job.Status = JobStatus.Running;

            // ---- copy -------------------------------------------------------------------
            foreach (var (src, dst, fast) in plan)
            {
                _job.Checkpoint();
                try
                {
                    if (fast)
                    {
                        _job.CurrentItem = src;
                        _fs.Move(src, dst);
                        _moved.Add((src, dst));
                        _job.Outputs.Add(dst);
                        _job.ItemDone();
                        continue;
                    }
                    if (Directory.Exists(src)) CopyDirectory(src, dst, insideNewDir: false, topLevel: true);
                    else CopyFile(src, dst, insideNewDir: false, topLevel: true);
                }
                catch (OperationCanceledException) { BuildUndo(); throw; }
                catch (Exception ex)
                {
                    _job.AddError(src, ErrorText.Friendly(ex, src));
                }
            }
            BuildUndo();
            _job.Summary = $"{_job.DoneItems} item(s), {Format.Size(_job.DoneBytes)}";
        }

        private void BuildUndo()
        {
            if (_o.Move)
            {
                if (_moved.Count > 0 || _replaced.Count > 0) _job.UndoEntry = new MoveUndoWithCleanup(_moved.ToList(), _removedSourceDirs.ToList(), _replaced.ToList(), _createdDestDirs.ToList());
            }
            else if (_created.Count > 0 || _replaced.Count > 0)
            {
                _job.UndoEntry = new CopyUndo(_created.ToList(), _replaced.ToList());
            }
        }

        private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = false };

        private (long Bytes, int Items) Measure(string dir)
        {
            long bytes = 0;
            int items = 0;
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
                        items++;
                        if (fsi is FileInfo fi) bytes += fi.Length;
                        else if ((fsi.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(fsi.FullName);
                    }
                }
                catch (Exception ex) { CoreLog.Info($"Scan skipped {d}: {ex.Message}"); }
            }
            return (bytes, items);
        }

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
            if (res.Choice == ConflictChoice.Cancel) throw new OperationCanceledException();
            return res.Choice;
        }

        private const string SameItemMessage =
            "Skipped: the source and the target are the same item, reached through another path (a network path, mapped or subst drive, or link).";

        /// <summary>Puts a finished temp item (or a file being moved) in place of an existing target, keeping the old one until then.</summary>
        private void PutInPlace(string temp, string dst, string src)
        {
            var r = SafeReplace.Commit(temp, dst, _fs.RecycleBin, _o.RecycleReplaced);
            if (r.RecycledUtc is { } when) _replaced.Add((dst, when));
            if (r.Warning != null) _job.AddError(src, r.Warning);
        }

        private void CopyDirectory(string src, string dst, bool insideNewDir, bool topLevel)
        {
            _job.Checkpoint();
            _job.CurrentItem = src;
            var srcInfo = new DirectoryInfo(src);

            if (Directory.Exists(dst) && FileIdentity.SameFile(src, dst)) { _job.AddError(src, SameItemMessage); _job.ItemDone(); return; }

            if (File.Exists(dst))
            {
                switch (AskConflict(src, dst, true, false))
                {
                    case ConflictChoice.Skip: _job.ItemDone(); return;
                    case ConflictChoice.KeepBoth: dst = PathParser.MakeUnique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst)); break;
                    case ConflictChoice.Replace: ReplaceFileWithDirectory(src, dst, insideNewDir, topLevel); return;
                }
            }

            // Links (junctions/symlinks) are recreated as links, never followed: following them
            // can copy a whole drive or loop forever.
            if ((srcInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                string? target = srcInfo.LinkTarget;
                if (target == null) { _job.AddError(src, "Skipped a link whose target could not be read."); _job.ItemDone(); return; }
                try
                {
                    Directory.CreateSymbolicLink(dst, target);
                    Record(dst, insideNewDir, topLevel);
                    if (_o.Move) { Directory.Delete(src, false); _moved.Add((src, dst)); }
                }
                catch (Exception ex) { _job.AddError(src, "Skipped link (creating links may need administrator rights): " + ex.Message); }
                _job.ItemDone();
                return;
            }

            bool created = !Directory.Exists(dst);
            if (created)
            {
                Directory.CreateDirectory(dst);
                if (!_o.Move) Record(dst, insideNewDir, topLevel);
                else _createdDestDirs.Add(dst);
            }
            if (topLevel) _job.Outputs.Add(dst);
            bool childInsideNew = insideNewDir || created;

            IEnumerable<FileSystemInfo> children;
            try { children = srcInfo.EnumerateFileSystemInfos("*", Everything).ToList(); }
            catch (Exception ex) { _job.AddError(src, ErrorText.Friendly(ex, src)); _job.ItemDone(); return; }

            foreach (var child in children)
            {
                _job.Checkpoint();
                string childDst = Path.Combine(dst, child.Name);
                try
                {
                    if (child is DirectoryInfo) CopyDirectory(child.FullName, childDst, childInsideNew, false);
                    else CopyFile(child.FullName, childDst, childInsideNew, false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _job.AddError(child.FullName, ErrorText.Friendly(ex, child.FullName)); }
            }

            try
            {
                Directory.SetLastWriteTimeUtc(dst, srcInfo.LastWriteTimeUtc);
                Directory.SetCreationTimeUtc(dst, srcInfo.CreationTimeUtc);
                var attrs = srcInfo.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.Archive);
                if (attrs != 0) new DirectoryInfo(dst).Attributes |= attrs;
            }
            catch { /* timestamps are best effort */ }

            if (_o.Move)
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(src).Any())
                    {
                        new DirectoryInfo(src).Attributes = FileAttributes.Directory;
                        Directory.Delete(src, false);
                        _removedSourceDirs.Add(src);
                    }
                }
                catch (Exception ex) { _job.AddError(src, "Moved the contents but could not remove the original folder: " + ErrorText.Friendly(ex, src)); }
            }
            _job.ItemDone();
        }

        /// <summary>
        /// A folder replacing a file of the same name: the folder is built under a temp name and swapped in only
        /// when all of it arrived, so the old file stays if anything fails or the job is cancelled.
        /// </summary>
        private void ReplaceFileWithDirectory(string src, string dst, bool insideNewDir, bool topLevel)
        {
            string temp = SafeReplace.NewTempPath(dst);
            int errors = _job.ErrorCount, moved = _moved.Count, dirs = _createdDestDirs.Count;
            bool placed = false;
            try
            {
                // insideNewDir: nothing in the temp folder is recorded for copy undo; the folder is recorded below under its final name.
                CopyDirectory(src, temp, insideNewDir: true, topLevel: false);
                if (_job.ErrorCount == errors && Directory.Exists(temp))
                {
                    PutInPlace(temp, dst, src);
                    placed = true;
                }
                else _job.AddError(src, $"Not everything could be copied, so the existing file \"{Path.GetFileName(dst)}\" was kept.");
            }
            finally
            {
                if (!placed && Directory.Exists(temp))
                {
                    if (!_o.Move) TryDeleteDirectory(temp);
                    // Moved items are already gone from the source: never delete them.
                    else _job.AddError(src, $"The existing file \"{Path.GetFileName(dst)}\" was kept; the moved items are in \"{temp}\".");
                }
            }

            // Undo must know the final paths, not the temp name.
            for (int i = moved; i < _moved.Count; i++) _moved[i] = (_moved[i].From, Rebase(_moved[i].To, temp, dst));
            for (int i = dirs; i < _createdDestDirs.Count; i++) _createdDestDirs[i] = Rebase(_createdDestDirs[i], temp, dst);
            if (!_o.Move) Record(dst, insideNewDir, topLevel);
            if (topLevel) _job.Outputs.Add(dst);
        }

        private static string Rebase(string path, string from, string to) =>
            path.StartsWith(from, StringComparison.OrdinalIgnoreCase) ? to + path[from.Length..] : path;

        private void Record(string dst, bool insideNewDir, bool topLevel)
        {
            if (!insideNewDir) _created.Add(dst);
        }

        private void CopyFile(string src, string dst, bool insideNewDir, bool topLevel)
        {
            _job.Checkpoint();
            _job.CurrentItem = src;
            var fi = new FileInfo(src);
            long size = fi.Length;

            bool replace = false;
            if (Directory.Exists(dst) || File.Exists(dst))
            {
                if (FileIdentity.SameFile(src, dst)) { _job.AddError(src, SameItemMessage); _job.ItemDone(size); return; }
                bool dstIsDir = Directory.Exists(dst);
                switch (AskConflict(src, dst, false, dstIsDir))
                {
                    case ConflictChoice.Skip: _job.ItemDone(size); return;
                    case ConflictChoice.KeepBoth: dst = PathParser.MakeUnique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst)); break;
                    case ConflictChoice.Replace: replace = true; break;
                }
            }

            if (_o.Move && RealFileSystem.SameVolume(src, dst))
            {
                // The file being moved is complete already, so it can take the old one's place directly.
                if (replace) PutInPlace(src, dst, src);
                else File.Move(src, dst);
                _moved.Add((src, dst));
                if (topLevel) _job.Outputs.Add(dst);
                _job.ItemDone(size);
                return;
            }

            // Copy under a fresh temp name, verify, and only then swap it in: the old file stays until the new one is complete.
            string part = SafeReplace.NewTempPath(dst);
            long before = _job.DoneBytes;
            try
            {
                try { CopyWithProgress(src, part, _job); }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183)
                {
                    // Someone else's file took the temp name in the meantime: it is not ours to delete.
                    part = "";
                    throw;
                }
                if (_o.Verify)
                {
                    _job.CurrentItem = "Verifying " + Path.GetFileName(src);
                    if (!HashService.FilesEqual(src, part, _job.Token))
                        throw new IOException("Verification failed: the copy does not match the original. The copy was removed"
                            + (replace ? " and the existing file was kept." : "."));
                }
                if (replace) PutInPlace(part, dst, src);
                else File.Move(part, dst);
            }
            catch
            {
                if (part.Length > 0) TryDelete(part);
                // Roll the progress back so the bar does not overshoot.
                _job.AddBytes(before - _job.DoneBytes);
                throw;
            }

            if (_o.Move)
            {
                try
                {
                    if ((fi.Attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(src, fi.Attributes & ~FileAttributes.ReadOnly);
                    File.Delete(src);
                    _moved.Add((src, dst));
                }
                catch (Exception ex)
                {
                    // The copy exists, the original stays: nothing is lost.
                    _job.AddError(src, "Copied, but the original could not be removed: " + ErrorText.Friendly(ex, src));
                    if (!insideNewDir) _created.Add(dst);
                }
            }
            else if (!insideNewDir) _created.Add(dst);

            if (topLevel) _job.Outputs.Add(dst);
            _job.ItemDone();
        }

        private static void TryDelete(string p)
        {
            try { if (File.Exists(p)) { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); } } catch { }
        }

        /// <summary>Removes a partial temp folder this job created. Links inside are removed, never followed.</summary>
        private static void TryDeleteDirectory(string p)
        {
            try
            {
                var noLinks = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(p, "*", noLinks)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(p, true);
            }
            catch (Exception ex) { CoreLog.Info($"Could not remove the partial copy {p}: {ex.Message}"); }
        }
    }

    // ---- CopyFileEx ------------------------------------------------------------------------
    private delegate uint CopyProgressRoutine(long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
        uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(string existing, string newFile, CopyProgressRoutine? progress, IntPtr data, ref int cancel, uint flags);

    private const uint COPY_FILE_FAIL_IF_EXISTS = 0x1, COPY_FILE_ALLOW_DECRYPTED_DESTINATION = 0x8;
    private const uint PROGRESS_CONTINUE = 0, PROGRESS_CANCEL = 1;

    /// <summary>
    /// Copies one file with Windows' own copier (keeps timestamps, attributes and alternate
    /// streams, handles long paths). Pause blocks inside the progress callback; cancel aborts.
    /// </summary>
    public static void CopyWithProgress(string src, string dst, FileJob job)
    {
        long last = 0;
        int cancel = 0;
        CopyProgressRoutine cb = (total, transferred, _, _, _, _, _, _, _) =>
        {
            long delta = transferred - last;
            last = transferred;
            if (delta > 0) job.AddBytes(delta);
            try { job.Checkpoint(); }
            catch (OperationCanceledException) { return PROGRESS_CANCEL; }
            return PROGRESS_CONTINUE;
        };
        bool ok = CopyFileEx(PathParser.ToLongPath(src), PathParser.ToLongPath(dst), cb, IntPtr.Zero, ref cancel,
            COPY_FILE_FAIL_IF_EXISTS | COPY_FILE_ALLOW_DECRYPTED_DESTINATION);
        GC.KeepAlive(cb);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 1235 /* ERROR_REQUEST_ABORTED */ || job.IsCancellationRequested) throw new OperationCanceledException();
            throw new IOException(new Win32Exception(err).Message, unchecked((int)0x80070000) | err);
        }
    }
}

/// <summary>Move undo that also removes destination folders the move created, once they are empty again.</summary>
public sealed class MoveUndoWithCleanup : UndoEntry
{
    private readonly MoveUndo _inner;
    private readonly IReadOnlyList<string> _createdDestDirs;

    public MoveUndoWithCleanup(IReadOnlyList<(string, string)> moves, IReadOnlyList<string> removedSourceDirs,
        IReadOnlyList<(string, DateTime)> replaced, IReadOnlyList<string> createdDestDirs)
    {
        _inner = new MoveUndo(moves, removedSourceDirs, replaced);
        _createdDestDirs = createdDestDirs;
    }

    public IReadOnlyList<(string From, string To)> Moves => _inner.Moves;
    public bool CrossesDrives => _inner.CrossesDrives;

    public override RedoEntry? MakeRedo() =>
        new MoveRedo(Moves, _inner.RemovedSourceDirs, _inner.Replaced.Select(r => r.Path).ToList(), _createdDestDirs);
    public override string Description => _inner.Description;

    public override UndoResult Undo(IFileSystem fs) => Undo(fs, CancellationToken.None);

    public override UndoResult Undo(IFileSystem fs, CancellationToken ct)
    {
        var r = _inner.Undo(fs, ct);
        foreach (var d in _createdDestDirs.OrderByDescending(d => d.Length))
        {
            try { fs.DeleteEmptyDirectory(d); } catch { }
        }
        return r;
    }
}
