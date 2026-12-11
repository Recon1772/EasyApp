using System.Collections.Concurrent;
using System.Diagnostics;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Services;
using EasyFile.Core.Undo;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;

namespace EasyFile.Core.Archives;

public sealed record ArchiveEntryInfo(string Key, string Name, bool IsDirectory, long Size, long CompressedSize, DateTime? Modified)
{
    public string Parent => Key.Contains('/') ? Key[..Key.LastIndexOf('/')] : "";
}

public enum ArchiveFormat { Zip, SevenZip, TarGz }

/// <summary>Browse, extract, create, append and test archives. Never runs anything inside them.</summary>
public static class ArchiveService
{
    private static readonly string[] Exts = { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz", ".jar", ".apk", ".cbz", ".cbr", ".nupkg" };

    public static bool IsArchive(string path) => Exts.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Formats read through the streaming reader (compressed tars and single-file .gz/.bz2/.xz).</summary>
    private static bool UseReader(string path)
    {
        string p = path.ToLowerInvariant();
        return p.EndsWith(".gz") || p.EndsWith(".tgz") || p.EndsWith(".bz2") || p.EndsWith(".tbz") || p.EndsWith(".tbz2") || p.EndsWith(".xz") || p.EndsWith(".txz");
    }

    public static bool CanAddTo(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>"C:\a\b.zip\inner\dir" -> ("C:\a\b.zip", "inner/dir"). Null if no archive in the path.</summary>
    public static (string Archive, string Inner)? Split(string path)
    {
        try
        {
            string p = path.TrimEnd('\\');
            string probe = p;
            while (!string.IsNullOrEmpty(probe))
            {
                if (File.Exists(probe) && IsArchive(probe))
                    return (probe, p.Length > probe.Length ? p[(probe.Length + 1)..].Replace('\\', '/').Trim('/') : "");
                if (Directory.Exists(probe)) return null;
                string? parent = Path.GetDirectoryName(probe);
                if (parent == null || parent == probe) break;
                probe = parent;
            }
        }
        catch { }
        return null;
    }

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, IReadOnlyList<ArchiveEntryInfo> Entries)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ReaderOptions Options(string? password) => new() { Password = password, LeaveStreamOpen = false };

    public static string NormalizeKey(string key) => key.Replace('\\', '/').Trim('/');

    /// <summary>All entries, including folders that only exist implicitly in the entry keys.</summary>
    public static IReadOnlyList<ArchiveEntryInfo> ReadEntries(string archive, string? password = null, CancellationToken ct = default)
    {
        var stamp = File.GetLastWriteTimeUtc(archive);
        if (Cache.TryGetValue(archive, out var c) && c.Stamp == stamp) return c.Entries;

        var raw = new List<ArchiveEntryInfo>();
        if (UseReader(archive))
        {
            using var reader = ReaderFactory.OpenReader(archive, Options(password));
            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var e = reader.Entry;
                string key = NormalizeKey(KeyOf(e, archive));
                if (key.Length == 0) continue;
                raw.Add(new ArchiveEntryInfo(key, LastSegment(key), e.IsDirectory, e.Size, e.CompressedSize, e.LastModifiedTime));
            }
        }
        else
        {
            using var a = ArchiveFactory.OpenArchive(archive, Options(password));
            foreach (var e in a.Entries)
            {
                ct.ThrowIfCancellationRequested();
                string key = NormalizeKey(KeyOf(e, archive));
                if (key.Length == 0) continue;
                raw.Add(new ArchiveEntryInfo(key, LastSegment(key), e.IsDirectory, e.Size, e.CompressedSize, e.LastModifiedTime));
            }
        }

        var byKey = new Dictionary<string, ArchiveEntryInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in raw) byKey[e.Key] = e;
        foreach (var e in raw)
        {
            string parent = e.Parent;
            while (parent.Length > 0 && !byKey.ContainsKey(parent))
            {
                byKey[parent] = new ArchiveEntryInfo(parent, LastSegment(parent), true, 0, 0, null);
                parent = parent.Contains('/') ? parent[..parent.LastIndexOf('/')] : "";
            }
        }
        var list = byKey.Values.ToList();
        // Keep only a few listings: a big archive can hold hundreds of thousands of entries.
        if (Cache.Count >= 4) Cache.Clear();
        Cache[archive] = (stamp, list);
        return list;
    }

    private static string KeyOf(IEntry e, string archive)
    {
        if (!string.IsNullOrEmpty(e.Key)) return e.Key;
        // Single-file .gz without a stored name: "data.csv.gz" -> "data.csv"
        string name = Path.GetFileName(archive);
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private static string LastSegment(string key) => key.Contains('/') ? key[(key.LastIndexOf('/') + 1)..] : key;

    public static IEnumerable<ArchiveEntryInfo> Children(IReadOnlyList<ArchiveEntryInfo> entries, string inner)
    {
        inner = NormalizeKey(inner);
        return entries.Where(e => string.Equals(e.Parent, inner, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsEncrypted(string archive)
    {
        try
        {
            if (UseReader(archive)) return false;
            using var a = ArchiveFactory.OpenArchive(archive, Options(null));
            return a.Entries.Any(e => e.IsEncrypted);
        }
        catch { return false; }
    }

    /// <summary>
    /// Resolves a destination inside destDir, refusing entries that try to escape it (zip-slip): "..", rooted names,
    /// "name:stream" (an alternate data stream of another file), and folders inside destDir that are links or
    /// junctions (writing through one would land elsewhere).
    /// </summary>
    public static string SafeTarget(string destDir, string relative)
    {
        if (relative.Contains(':'))
            throw new InvalidDataException($"The archive entry \"{relative}\" has a \":\" in its name and was skipped.");
        string full = Path.GetFullPath(Path.Combine(destDir, relative.Replace('/', '\\')));
        string root = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The archive entry \"{relative}\" points outside the destination folder and was skipped.");
        for (var d = Path.GetDirectoryName(full); d != null && d.Length >= root.Length; d = Path.GetDirectoryName(d))
            if (new DirectoryInfo(d) is { Exists: true, LinkTarget: not null })
                throw new InvalidDataException($"The archive entry \"{relative}\" would be written through the link \"{d}\" and was skipped.");
        return full;
    }

    /// <summary>The archive holds more than the destination drive has room for: extraction stops.</summary>
    public sealed class TooLargeException(string message) : IOException(message);

    private static long FreeBytes(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return long.MaxValue; // a share or a drive that can't say: no cap, Windows reports a full disk itself
        }
    }

    // ---- extract ----------------------------------------------------------------------------

    /// <summary>
    /// Extracts the chosen keys (files, or folders with everything under them; empty = all) into
    /// destDir. stripPrefix is removed from entry keys, so extracting "docs/a.txt" from inside the
    /// "docs" folder lands as "a.txt".
    /// </summary>
    public static FileJob ExtractJob(string archive, IReadOnlyList<string> keys, string stripPrefix, string destDir,
        IConflictResolver resolver, string? password = null)
    {
        string title = keys.Count == 0 ? $"Extract {Path.GetFileName(archive)}" : $"Extract {keys.Count} item(s) from {Path.GetFileName(archive)}";
        return new FileJob(title, job => Extract(job, archive, keys, stripPrefix, destDir, resolver, password), "extract");
    }

    private static void Extract(FileJob job, string archive, IReadOnlyList<string> keys, string stripPrefix, string destDir,
        IConflictResolver resolver, string? password)
    {
        Directory.CreateDirectory(destDir);
        job.AffectedFolders.Add(destDir);
        stripPrefix = NormalizeKey(stripPrefix);
        var wanted = keys.Select(NormalizeKey).ToList();
        bool Selected(string key) => wanted.Count == 0 ||
            wanted.Any(w => string.Equals(key, w, StringComparison.OrdinalIgnoreCase) || key.StartsWith(w + "/", StringComparison.OrdinalIgnoreCase));
        string Rel(string key) => stripPrefix.Length > 0 && key.StartsWith(stripPrefix + "/", StringComparison.OrdinalIgnoreCase) ? key[(stripPrefix.Length + 1)..] : key;

        job.Status = JobStatus.Scanning;
        var entries = ReadEntries(archive, password, job.Token);
        var files = entries.Where(e => !e.IsDirectory && Selected(e.Key)).ToList();
        job.TotalBytes = files.Sum(e => Math.Max(0, e.Size));
        job.TotalItems = files.Count;
        long room = FreeBytes(destDir);
        if (job.TotalBytes > room)
            throw new TooLargeException($"The archive holds {Format.Size(job.TotalBytes)}, but the drive has only {Format.Size(room)} free.");
        job.Status = JobStatus.Running;

        var created = new List<string>();
        ConflictChoice? all = null;
        byte[]? mark = ReadZoneMark(archive);
        var topLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void WriteOne(string key, DateTime? modified, Func<Stream> open)
        {
            job.Checkpoint();
            string rel = Rel(key);
            string target;
            try { target = SafeTarget(destDir, rel); }
            catch (Exception ex) { job.AddError(key, ex.Message); job.ItemDone(); return; }
            job.CurrentItem = rel;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target) || Directory.Exists(target))
            {
                var fi = new FileInfo(target);
                var choice = all ?? Ask(resolver, job, archive + "\\" + key, target, fi, modified, ref all);
                if (choice == ConflictChoice.Skip) { job.ItemDone(); return; }
                if (choice == ConflictChoice.KeepBoth) target = PathParser.MakeUnique(Path.GetDirectoryName(target)!, Path.GetFileName(target));
                if (choice == ConflictChoice.Replace)
                {
                    if (Directory.Exists(target)) { job.AddError(key, "A folder with that name exists; skipped."); job.ItemDone(); return; }
                    if (!WindowsRecycleBin.Instance.Recycle(new[] { target }, out _)) { File.SetAttributes(target, FileAttributes.Normal); File.Delete(target); }
                }
            }
            string part = target + ".nfpart";
            try
            {
                using (var src = open())
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    CopyStream(src, dst, job, room - job.DoneBytes);
                File.Move(part, target, true);
                if (modified is { } m) try { File.SetLastWriteTime(target, m); } catch { }
                WriteZoneMark(target, mark);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TooLargeException) { TryDelete(part); throw; }
            catch (Exception ex) { TryDelete(part); job.AddError(key, ErrorText.Friendly(ex)); }
            string first = rel.Split('/')[0];
            if (topLevel.Add(first)) created.Add(Path.Combine(destDir, first));
            job.ItemDone();
        }

        if (UseReader(archive))
        {
            using var reader = ReaderFactory.OpenReader(archive, Options(password));
            while (reader.MoveToNextEntry())
            {
                var e = reader.Entry;
                if (e.IsDirectory) continue;
                string key = NormalizeKey(KeyOf(e, archive));
                if (!Selected(key)) continue;
                WriteOne(key, e.LastModifiedTime, () => reader.OpenEntryStream());
            }
        }
        else
        {
            using var a = ArchiveFactory.OpenArchive(archive, Options(password));
            foreach (var e in a.Entries)
            {
                if (e.IsDirectory) continue;
                string key = NormalizeKey(KeyOf(e, archive));
                if (!Selected(key)) continue;
                WriteOne(key, e.LastModifiedTime, () => e.OpenEntryStream());
            }
        }
        // Empty folders that were selected.
        foreach (var d in entries.Where(e => e.IsDirectory && Selected(e.Key)))
        {
            try { Directory.CreateDirectory(SafeTarget(destDir, Rel(d.Key))); } catch { }
        }
        if (created.Count > 0) job.UndoEntry = new CopyUndo(created.Where(p => File.Exists(p) || Directory.Exists(p)).ToList());
        job.Outputs.AddRange(created);
        job.Summary = $"{job.DoneItems} file(s), {Format.Size(job.DoneBytes)}";
    }

    private static ConflictChoice Ask(IConflictResolver r, FileJob job, string src, string target, FileInfo existing, DateTime? srcModified, ref ConflictChoice? all)
    {
        var res = r.Resolve(new ConflictInfo(src, target, false, Directory.Exists(target), -1, srcModified ?? DateTime.MinValue,
            existing.Exists ? existing.Length : -1, existing.Exists ? existing.LastWriteTime : DateTime.MinValue), job.Token);
        if (res.Choice == ConflictChoice.Cancel) throw new OperationCanceledException();
        if (res.ApplyToAll) all = res.Choice;
        return res.Choice;
    }

    /// <param name="maxBytes">Room left on the drive: an entry that unpacks to more than the archive said stops here.</param>
    private static void CopyStream(Stream src, Stream dst, FileJob job, long maxBytes = long.MaxValue)
    {
        var buf = new byte[1 << 20];
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            job.Checkpoint();
            if (dst != Stream.Null && dst.Length + n > maxBytes)
                throw new TooLargeException("The archive unpacks to more than the free space on the drive. Extraction stopped.");
            dst.Write(buf, 0, n);
            job.AddBytes(n);
        }
    }

    private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }

    // ---- "downloaded from the internet" mark ------------------------------------------------
    // Like Explorer, files taken out of a marked archive get the archive's Zone.Identifier stream,
    // so Office still blocks macros and SmartScreen still checks programs.

    /// <summary>The archive's Zone.Identifier stream, or null if it has none (or the drive has no streams).</summary>
    internal static byte[]? ReadZoneMark(string archive)
    {
        string ads = archive + ":Zone.Identifier";
        try { return File.Exists(ads) ? File.ReadAllBytes(ads) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not read the internet mark of {archive}: {ex.Message}");
            return null;
        }
    }

    internal static void WriteZoneMark(string file, byte[]? mark)
    {
        if (mark == null) return;
        try { File.WriteAllBytes(file + ":Zone.Identifier", mark); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not copy the internet mark to {file}: {ex.Message}");
        }
    }

    /// <summary>Extracts one entry to a temp file so it can be previewed or opened (read-only view).</summary>
    public static string ExtractToTemp(string archive, string key, string? password = null)
    {
        string dir = Path.Combine(Path.GetTempPath(), "EasyFile", "archive", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        key = NormalizeKey(key);
        string target = SafeTarget(dir, LastSegment(key));
        byte[]? mark = ReadZoneMark(archive);
        if (UseReader(archive))
        {
            using var reader = ReaderFactory.OpenReader(archive, Options(password));
            while (reader.MoveToNextEntry())
                if (string.Equals(NormalizeKey(KeyOf(reader.Entry, archive)), key, StringComparison.OrdinalIgnoreCase))
                {
                    using (var fs = File.Create(target)) reader.WriteEntryTo(fs);
                    WriteZoneMark(target, mark);
                    return target;
                }
        }
        else
        {
            using var a = ArchiveFactory.OpenArchive(archive, Options(password));
            var e = a.Entries.FirstOrDefault(x => string.Equals(NormalizeKey(KeyOf(x, archive)), key, StringComparison.OrdinalIgnoreCase));
            if (e != null)
            {
                using (var src = e.OpenEntryStream())
                using (var fs = File.Create(target))
                    src.CopyTo(fs);
                WriteZoneMark(target, mark);
                return target;
            }
        }
        throw new FileNotFoundException("The entry was not found in the archive.", key);
    }

    // ---- test -------------------------------------------------------------------------------

    public static FileJob TestJob(string archive, string? password = null) => new($"Test {Path.GetFileName(archive)}", job =>
    {
        job.Status = JobStatus.Scanning;
        var entries = ReadEntries(archive, password, job.Token);
        job.TotalBytes = entries.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.Size));
        job.TotalItems = entries.Count(e => !e.IsDirectory);
        job.Status = JobStatus.Running;
        void Check(string key, Func<Stream> open)
        {
            job.Checkpoint();
            job.CurrentItem = key;
            try
            {
                using var s = open();
                CopyStream(s, Stream.Null, job);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { job.AddError(key, "Damaged: " + ex.Message); }
            job.ItemDone();
        }
        if (UseReader(archive))
        {
            using var reader = ReaderFactory.OpenReader(archive, Options(password));
            while (reader.MoveToNextEntry())
                if (!reader.Entry.IsDirectory) Check(KeyOf(reader.Entry, archive), () => reader.OpenEntryStream());
        }
        else
        {
            using var a = ArchiveFactory.OpenArchive(archive, Options(password));
            foreach (var e in a.Entries.Where(e => !e.IsDirectory)) Check(e.Key ?? "?", () => e.OpenEntryStream());
        }
        job.Summary = job.ErrorCount == 0 ? $"All {job.DoneItems} file(s) OK" : null;
    }, "test");

    // ---- create -----------------------------------------------------------------------------

    private static List<(string Full, string Key)> Collect(IReadOnlyList<string> sources, FileJob job)
    {
        var list = new List<(string, string)>();
        foreach (var s in sources)
        {
            string baseDir = Path.GetDirectoryName(s.TrimEnd('\\')) ?? "";
            if (File.Exists(s)) { list.Add((s, Path.GetFileName(s))); continue; }
            if (!Directory.Exists(s)) { job.AddError(s, "It no longer exists."); continue; }
            list.Add((s, Path.GetRelativePath(baseDir, s).Replace('\\', '/') + "/"));
            foreach (var f in Directory.EnumerateFileSystemEntries(s, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                job.Checkpoint();
                bool dir = Directory.Exists(f);
                list.Add((f, Path.GetRelativePath(baseDir, f).Replace('\\', '/') + (dir ? "/" : "")));
            }
        }
        return list;
    }

    public static FileJob CreateJob(IReadOnlyList<string> sources, string destination, ArchiveFormat format, int level)
    {
        level = Math.Clamp(level, 0, 9);
        return new FileJob($"Create {Path.GetFileName(destination)}", job =>
        {
            job.AffectedFolders.Add(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination)) throw new IOException($"\"{Path.GetFileName(destination)}\" already exists.");
            if (format == ArchiveFormat.SevenZip) { Create7z(sources, destination, level, job); return; }

            job.Status = JobStatus.Scanning;
            var items = Collect(sources, job);
            job.TotalBytes = items.Where(i => !i.Key.EndsWith('/')).Sum(i => new FileInfo(i.Full).Length);
            job.TotalItems = items.Count;
            job.Status = JobStatus.Running;
            string part = destination + ".nfpart";
            try
            {
                using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    IWriterOptions opts = format == ArchiveFormat.Zip
                        ? new ZipWriterOptions(level == 0 ? CompressionType.None : CompressionType.Deflate, level) { UseZip64 = job.TotalBytes > 2_000_000_000L }
                        : new WriterOptions(CompressionType.GZip, Math.Max(1, level));
                    using var writer = WriterFactory.OpenWriter(fs, format == ArchiveFormat.Zip ? ArchiveType.Zip : ArchiveType.Tar, opts);
                    foreach (var (full, key) in items)
                    {
                        job.Checkpoint();
                        job.CurrentItem = key;
                        try
                        {
                            if (key.EndsWith('/'))
                            {
                                writer.WriteDirectory(key.TrimEnd('/'), Directory.GetLastWriteTime(full));
                            }
                            else
                            {
                                using var src = new ProgressStream(new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20), job);
                                writer.Write(key, src, File.GetLastWriteTime(full));
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { job.AddError(full, ErrorText.Friendly(ex, full)); }
                        job.ItemDone();
                    }
                }
                File.Move(part, destination);
            }
            catch { TryDelete(part); throw; }
            job.Outputs.Add(destination);
            job.UndoEntry = new CopyUndo(new[] { destination });
            job.Summary = $"{Format.Size(new FileInfo(destination).Length)}";
        }, "compress");
    }

    public static string? TarExe
    {
        get
        {
            string p = Path.Combine(Environment.SystemDirectory, "tar.exe");
            return File.Exists(p) ? p : null;
        }
    }

    /// <summary>7z writing uses the libarchive tar.exe that ships with Windows 10 1803+ / Windows 11.</summary>
    private static void Create7z(IReadOnlyList<string> sources, string destination, int level, FileJob job)
    {
        string tar = TarExe ?? throw new NotSupportedException("Creating .7z needs C:\\Windows\\System32\\tar.exe (Windows 10 1803 or later).");
        var parents = sources.Select(s => Path.GetDirectoryName(s.TrimEnd('\\'))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (parents.Count != 1 || parents[0] == null) throw new NotSupportedException("For .7z, pick items from one folder.");
        job.Indeterminate = true;
        job.CurrentItem = "Compressing with LZMA2…";
        string part = destination + ".nfpart.7z";
        var psi = new ProcessStartInfo(tar) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = parents[0]! };
        psi.ArgumentList.Add("--format"); psi.ArgumentList.Add("7zip");
        psi.ArgumentList.Add("--options");
        psi.ArgumentList.Add(level == 0 ? "7zip:compression=store" : $"7zip:compression=lzma2,7zip:compression-level={level}");
        psi.ArgumentList.Add("-cf"); psi.ArgumentList.Add(part);
        psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(parents[0]!);
        foreach (var s in sources) psi.ArgumentList.Add(Path.GetFileName(s.TrimEnd('\\')));
        using var p = Process.Start(psi) ?? throw new IOException("Could not start tar.exe.");
        var errTask = p.StandardError.ReadToEndAsync();
        while (!p.WaitForExit(200))
        {
            try { job.Checkpoint(); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                p.WaitForExit(2000);
                TryDelete(part);
                throw;
            }
        }
        if (p.ExitCode != 0) { TryDelete(part); throw new IOException("tar.exe failed: " + errTask.Result.Trim()); }
        File.Move(part, destination);
        job.Outputs.Add(destination);
        job.UndoEntry = new CopyUndo(new[] { destination });
        job.Summary = Format.Size(new FileInfo(destination).Length);
    }

    /// <summary>Adds files to an existing .zip (written to a temp copy first, then swapped in).</summary>
    public static FileJob AddToZipJob(string zip, IReadOnlyList<string> sources, string innerFolder, IConflictResolver resolver) =>
        new($"Add {sources.Count} item(s) to {Path.GetFileName(zip)}", job =>
        {
            job.AffectedFolders.Add(Path.GetDirectoryName(zip)!);
            innerFolder = NormalizeKey(innerFolder);
            var items = Collect(sources, job).Where(i => !i.Key.EndsWith('/')).ToList();
            job.TotalItems = items.Count;
            job.TotalBytes = items.Sum(i => new FileInfo(i.Full).Length);
            string tmp = zip + ".nfpart";
            ConflictChoice? all = null;
            using (var archive = ZipArchive.OpenArchive(zip))
            {
                var streams = new List<Stream>();
                try
                {
                    foreach (var (full, key0) in items)
                    {
                        job.Checkpoint();
                        string key = innerFolder.Length > 0 ? innerFolder + "/" + key0 : key0;
                        var existing = archive.Entries.FirstOrDefault(e => string.Equals(NormalizeKey(e.Key ?? ""), key, StringComparison.OrdinalIgnoreCase));
                        if (existing != null)
                        {
                            var fi = new FileInfo(full);
                            var choice = all ?? ResolveZip(resolver, job, full, zip + "\\" + key, fi, existing, ref all);
                            if (choice == ConflictChoice.Skip) { job.ItemDone(fi.Length); continue; }
                            if (choice == ConflictChoice.Replace) archive.RemoveEntry(existing);
                            if (choice == ConflictChoice.KeepBoth)
                            {
                                string dir = key.Contains('/') ? key[..key.LastIndexOf('/')] + "/" : "";
                                string stem = Path.GetFileNameWithoutExtension(key), ext = Path.GetExtension(key);
                                int n = 2;
                                while (archive.Entries.Any(e => string.Equals(NormalizeKey(e.Key ?? ""), $"{dir}{stem} ({n}){ext}", StringComparison.OrdinalIgnoreCase))) n++;
                                key = $"{dir}{stem} ({n}){ext}";
                            }
                        }
                        var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        streams.Add(s);
                        archive.AddEntry(key, s, false, s.Length, File.GetLastWriteTime(full));
                        job.CurrentItem = key;
                        job.ItemDone();
                    }
                    job.CurrentItem = "Writing archive…";
                    using var outStream = new FileStream(tmp, FileMode.Create, FileAccess.Write);
                    archive.SaveTo(outStream, new ZipWriterOptions(CompressionType.Deflate, 6));
                }
                catch { TryDelete(tmp); throw; }
                finally { foreach (var s in streams) s.Dispose(); }
            }
            File.Replace(tmp, zip, null);
            Cache.TryRemove(zip, out _);
            job.Summary = $"{job.DoneItems} file(s) added";
        }, "compress");

    private static ConflictChoice ResolveZip(IConflictResolver r, FileJob job, string src, string target, FileInfo fi, IArchiveEntry existing, ref ConflictChoice? all)
    {
        var res = r.Resolve(new ConflictInfo(src, target, false, false, fi.Length, fi.LastWriteTime, existing.Size, existing.LastModifiedTime ?? DateTime.MinValue), job.Token);
        if (res.Choice == ConflictChoice.Cancel) throw new OperationCanceledException();
        if (res.ApplyToAll) all = res.Choice;
        return res.Choice;
    }

    public static void Invalidate(string archive) => Cache.TryRemove(archive, out _);

    public static void ClearCache() => Cache.Clear();

    /// <summary>Read-through stream that reports bytes and honours pause/cancel.</summary>
    private sealed class ProgressStream : Stream
    {
        private readonly Stream _inner;
        private readonly FileJob _job;
        public ProgressStream(Stream inner, FileJob job) { _inner = inner; _job = job; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            _job.Checkpoint();
            int n = _inner.Read(buffer, offset, count);
            if (n > 0) _job.AddBytes(n);
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
