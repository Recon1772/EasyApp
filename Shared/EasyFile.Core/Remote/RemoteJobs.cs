using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Remote;

/// <summary>A file or folder on a server, as picked in a remote tab.</summary>
public sealed record RemoteItem(string Path, bool IsDirectory, bool IsLink, long Size, DateTime Modified);

/// <summary>Questions a remote job asks once, on its worker thread (UI implementations block on the dispatcher).</summary>
public interface IRemoteQuestions
{
    /// <summary>Server names that differ only in case would land on one local name. KeepBoth, Skip (the later ones) or Cancel.</summary>
    ConflictChoice CaseClash(IReadOnlyList<string> remotePaths, CancellationToken ct);
    /// <summary>The server can't say whether these folders are links. Replace = delete their contents too, Skip = keep the contents, or Cancel.</summary>
    ConflictChoice UnsureLinks(IReadOnlyList<string> remotePaths, CancellationToken ct);
}

/// <summary>Answers that never overwrite or delete anything extra (used when nobody can be asked).</summary>
public sealed class SafeRemoteQuestions : IRemoteQuestions
{
    public static readonly SafeRemoteQuestions Instance = new();
    public ConflictChoice CaseClash(IReadOnlyList<string> remotePaths, CancellationToken ct) => ConflictChoice.KeepBoth;
    public ConflictChoice UnsureLinks(IReadOnlyList<string> remotePaths, CancellationToken ct) => ConflictChoice.Skip;
}

/// <summary>
/// Background transfers. Each job owns its own connection (so browsing never waits behind a big transfer),
/// closes it at the end, and closes it at once on Cancel, which stops a file mid-transfer.
/// Files are written under a temporary ".nfpart" name and renamed only when complete, so a dropped
/// connection never leaves a half file under the real name. Failed writes are not retried.
/// </summary>
public static class RemoteJobs
{
    public const string PartSuffix = ".nfpart";

    // ---- download (server -> this PC) -------------------------------------------------------

    /// <param name="bin">The Recycle Bin replaced local files go to (tests pass a fake).</param>
    public static FileJob Download(RemoteClient client, IReadOnlyList<RemoteItem> items, string localDir, IConflictResolver resolver,
        IRemoteQuestions? questions = null, IRecycleBin? bin = null)
    {
        questions ??= SafeRemoteQuestions.Instance;
        bin ??= WindowsRecycleBin.Instance;
        string what = items.Count == 1 ? $"\"{RemotePath.Name(items[0].Path)}\"" : $"{items.Count} items";
        return new FileJob($"Download {what} from {client.Connection.Host}", job =>
        {
            using var stop = job.Token.Register(client.Dispose);
            var created = new List<string>();
            var createdDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var replaced = new List<(string, DateTime)>();
            // Undo lists only the top new item; what is inside a new folder goes with it.
            void Created(string path, bool isDir)
            {
                if (!createdDirs.Contains(Path.GetDirectoryName(path)!)) created.Add(path);
                if (isDir) createdDirs.Add(path);
            }
            try
            {
                job.Status = JobStatus.Scanning;
                var plan = new List<DownloadNode>();
                void Scan(RemoteItem it, DownloadNode? parent)
                {
                    job.Checkpoint();
                    string name = RemotePath.Name(it.Path);
                    if (!RemotePath.IsSafeName(name, out var err)) { job.AddError(it.Path, err); return; }
                    if (it.IsDirectory && it.IsLink) { job.AddError(it.Path, "Skipped: links to folders on the server are not followed."); return; }
                    var node = new DownloadNode(it, parent, name);
                    plan.Add(node);
                    if (!it.IsDirectory) return;
                    foreach (var e in client.List(it.Path))
                        Scan(new RemoteItem(RemotePath.Combine(it.Path, e.Name), e.IsDirectory, e.IsLink, e.Size, e.Modified), node);
                }
                foreach (var it in items) Scan(it, null);

                // Windows names ignore case: "Readme.txt" and "README.txt" from the server would land on one file.
                var clashes = PlaceLocally(plan, localDir, ConflictChoice.Replace);
                if (clashes.Count > 0)
                {
                    var choice = questions.CaseClash(clashes, job.Token);
                    if (choice == ConflictChoice.Cancel) { job.Cancel(); job.Token.ThrowIfCancellationRequested(); }
                    PlaceLocally(plan, localDir, choice == ConflictChoice.KeepBoth ? ConflictChoice.KeepBoth : ConflictChoice.Skip);
                    foreach (var n in plan.Where(n => n.Skipped && n.Parent is not { Skipped: true }))
                        job.AddError(n.Src.Path, "Skipped: its name differs only in letter case from another item downloaded to the same folder.");
                    plan.RemoveAll(n => n.Skipped);
                }

                job.TotalItems = plan.Count(p => !p.Src.IsDirectory);
                job.TotalBytes = plan.Where(p => !p.Src.IsDirectory).Sum(p => Math.Max(0, p.Src.Size));
                job.AffectedFolders.Add(localDir);
                job.Status = JobStatus.Running;

                var memo = new ConflictMemo(resolver);
                foreach (var node in plan)
                {
                    var src = node.Src;
                    string local = node.Local;
                    job.Checkpoint();
                    job.CurrentItem = src.Path;
                    if (src.IsDirectory)
                    {
                        if (File.Exists(local)) { job.AddError(local, "A file with this name is in the way; the folder was skipped."); continue; }
                        if (!Directory.Exists(local)) { Directory.CreateDirectory(local); Created(local, isDir: true); }
                        continue;
                    }
                    string dir = Path.GetDirectoryName(local)!;
                    if (!Directory.Exists(dir)) { job.AddError(src.Path, "Its folder could not be created."); continue; }
                    string target = local;
                    bool replace = false;
                    if (File.Exists(target) || Directory.Exists(target))
                    {
                        var fi = new FileInfo(target);
                        var choice = memo.Ask(new ConflictInfo(src.Path, target, false, Directory.Exists(target), src.Size, src.Modified,
                            fi.Exists ? fi.Length : 0, fi.Exists ? fi.LastWriteTime : DateTime.MinValue), job);
                        if (choice == ConflictChoice.Skip) { job.ItemDone(Math.Max(0, src.Size)); continue; }
                        if (choice == ConflictChoice.KeepBoth) target = PathParser.MakeUnique(dir, Path.GetFileName(local));
                        else if (Directory.Exists(target)) { job.AddError(target, "A folder with this name is in the way."); continue; }
                        else replace = true;
                    }
                    if (replace && !WindowsRecycleBin.DriveHasRecycleBin(target, out var why))
                    {
                        job.AddError(target, "Not replaced, so the old file is kept: " + (why ?? "this drive has no Recycle Bin."));
                        job.ItemDone(Math.Max(0, src.Size));
                        continue;
                    }
                    string part = SafeReplace.NewTempPath(target);
                    long counted = 0;
                    try
                    {
                        try
                        {
                            using var fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                            client.Download(src.Path, fs, n => { job.AddBytes(n - counted); counted = n; });
                        }
                        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183)
                        {
                            part = ""; // someone else's file took the temp name in the meantime: not ours to delete
                            throw;
                        }
                        if (src.Modified > DateTime.MinValue) try { File.SetLastWriteTime(part, src.Modified); } catch { }
                        if (replace)
                        {
                            // The old file goes to the Recycle Bin only now that the new one is complete.
                            var r = SafeReplace.Commit(part, target, bin, recycle: true);
                            if (r.RecycledUtc is { } when) replaced.Add((target, when));
                            if (r.Warning != null) job.AddError(target, r.Warning);
                        }
                        else File.Move(part, target, overwrite: false);
                        Created(target, isDir: false); // undo sends the download to the bin, then restores any old file
                        job.ItemDone(Math.Max(0, src.Size - counted));
                    }
                    catch (Exception ex)
                    {
                        if (part.Length > 0) TryDeleteLocal(part);
                        job.Token.ThrowIfCancellationRequested();
                        if (Lost(job, client, src.Path, ex)) break;
                    }
                }
                job.Summary = $"{job.DoneItems} of {job.TotalItems} file(s) downloaded";
            }
            finally
            {
                // Also after a cancel: Ctrl+Z takes back what did arrive and brings replaced files back.
                if (created.Count > 0 || replaced.Count > 0) job.UndoEntry = new CopyUndo(created, replaced);
                client.Dispose();
            }
        }, "download");
    }

    private sealed class DownloadNode(RemoteItem src, DownloadNode? parent, string name)
    {
        public RemoteItem Src { get; } = src;
        public DownloadNode? Parent { get; } = parent;
        public string Name { get; } = name;
        public string Local { get; set; } = "";
        public bool Skipped { get; set; }
    }

    /// <summary>
    /// Sets each item's local path (parents come before their children in <paramref name="plan"/>). A name that
    /// differs only in case from one already placed in the same folder is a clash: with KeepBoth it gets " (2)",
    /// with Skip it and everything in it is left out, with Replace it is only reported. Returns the clashing paths.
    /// </summary>
    private static List<string> PlaceLocally(List<DownloadNode> plan, string localDir, ConflictChoice onClash)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clashes = new List<string>();
        foreach (var n in plan)
        {
            n.Skipped = n.Parent is { Skipped: true };
            if (n.Skipped) continue;
            string dir = n.Parent?.Local ?? localDir;
            string path = Path.Combine(dir, n.Name);
            if (used.Contains(path))
            {
                clashes.Add(n.Src.Path);
                if (onClash == ConflictChoice.Skip) { n.Skipped = true; continue; }
                if (onClash == ConflictChoice.KeepBoth) path = Path.Combine(dir, UniqueName(n.Name, s => used.Contains(Path.Combine(dir, s))));
            }
            used.Add(path);
            n.Local = path;
        }
        return clashes;
    }

    // ---- upload (this PC -> server) ---------------------------------------------------------

    public static FileJob Upload(RemoteClient client, IReadOnlyList<string> localPaths, string remoteDir, IConflictResolver resolver)
    {
        string what = localPaths.Count == 1 ? $"\"{Path.GetFileName(localPaths[0].TrimEnd('\\'))}\"" : $"{localPaths.Count} items";
        return new FileJob($"Upload {what} to {client.Connection.Host}", job =>
        {
            using var stop = job.Token.Register(client.Dispose);
            try
            {
                job.Status = JobStatus.Scanning;
                var plan = new List<(FileSystemInfo Src, string Remote)>();
                void Scan(FileSystemInfo fsi, string parent)
                {
                    job.Checkpoint();
                    string target = RemotePath.Combine(parent, fsi.Name);
                    if (fsi is DirectoryInfo d)
                    {
                        if (d.LinkTarget != null) { job.AddError(d.FullName, "Skipped: folder links and junctions are not followed."); return; }
                        plan.Add((d, target));
                        foreach (var child in d.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
                            Scan(child, target);
                    }
                    else plan.Add((fsi, target));
                }
                foreach (var p in localPaths)
                {
                    FileSystemInfo fsi = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
                    if (!fsi.Exists) { job.AddError(p, "It no longer exists."); continue; }
                    Scan(fsi, remoteDir);
                }
                job.TotalItems = plan.Count(p => p.Src is FileInfo);
                job.TotalBytes = plan.Sum(p => p.Src is FileInfo f ? f.Length : 0);
                job.Status = JobStatus.Running;

                // What is already on the server, one listing per folder, read when first needed.
                var listings = new Dictionary<string, Dictionary<string, RemoteEntry>>(StringComparer.Ordinal);
                Dictionary<string, RemoteEntry> Listing(string dir)
                {
                    if (!listings.TryGetValue(dir, out var l))
                        listings[dir] = l = client.List(dir).ToDictionary(e => e.Name, StringComparer.Ordinal);
                    return l;
                }

                var memo = new ConflictMemo(resolver);
                foreach (var (src, remote) in plan)
                {
                    job.Checkpoint();
                    job.CurrentItem = src.FullName;
                    string dir = RemotePath.Parent(remote)!;
                    try
                    {
                        var here = Listing(dir);
                        here.TryGetValue(src.Name, out var existing);
                        if (src is DirectoryInfo)
                        {
                            if (existing is { IsDirectory: true }) continue;
                            if (existing != null) { job.AddError(remote, "A file with this name is in the way; the folder was skipped."); continue; }
                            client.CreateDirectory(remote);
                            here[src.Name] = new RemoteEntry(src.Name, true, false, -1, DateTime.Now);
                            listings[remote] = new Dictionary<string, RemoteEntry>(StringComparer.Ordinal);
                            continue;
                        }
                        var file = (FileInfo)src;
                        string target = remote;
                        bool replace = false;
                        if (existing != null)
                        {
                            var choice = memo.Ask(new ConflictInfo(file.FullName, remote, false, existing.IsDirectory, file.Length, file.LastWriteTime,
                                Math.Max(0, existing.Size), existing.Modified), job);
                            if (choice == ConflictChoice.Skip) { job.ItemDone(file.Length); continue; }
                            if (choice == ConflictChoice.KeepBoth) target = RemotePath.Combine(dir, UniqueName(src.Name, here.ContainsKey));
                            else if (existing.IsDirectory) { job.AddError(remote, "A folder with this name is in the way."); continue; }
                            else replace = true;
                        }
                        string partName = UniqueName(RemotePath.Name(target) + PartSuffix, here.ContainsKey);
                        string part = RemotePath.Combine(dir, partName);
                        long counted = 0;
                        try
                        {
                            using (var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                                client.Upload(fs, part, n => { job.AddBytes(n - counted); counted = n; });
                            try { client.Rename(part, target, replace); }
                            catch (RemoteNoteException note) { job.AddError(target, note.Message); } // in place, with a leftover to mention
                            here[RemotePath.Name(target)] = new RemoteEntry(RemotePath.Name(target), false, false, file.Length, DateTime.Now);
                            job.ItemDone(Math.Max(0, file.Length - counted));
                        }
                        catch
                        {
                            // Leave no half file behind if the server still answers.
                            if (client.IsConnected) try { client.DeleteFile(part); } catch { }
                            throw;
                        }
                    }
                    catch (Exception ex)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        if (Lost(job, client, remote, ex)) break;
                    }
                }
                job.Summary = $"{job.DoneItems} of {job.TotalItems} file(s) uploaded";
            }
            finally { client.Dispose(); }
        }, "upload");
    }

    // ---- delete on the server (permanent) ---------------------------------------------------

    public static FileJob Delete(RemoteClient client, IReadOnlyList<RemoteItem> items, IRemoteQuestions? questions = null)
    {
        questions ??= SafeRemoteQuestions.Instance;
        string what = items.Count == 1 ? $"\"{RemotePath.Name(items[0].Path)}\"" : $"{items.Count} items";
        return new FileJob($"Delete {what} on {client.Connection.Host}", job =>
        {
            using var stop = job.Token.Register(client.Dispose);
            try
            {
                job.Status = JobStatus.Scanning;
                // Pass 1 finds folders the server can't vouch for (without opening them); after asking, pass 2 builds the order.
                var listings = new Dictionary<string, List<RemoteEntry>>(StringComparer.Ordinal);
                var linkState = new Dictionary<string, bool?>(StringComparer.Ordinal);
                var unsure = new List<string>();
                var keepContents = new HashSet<string>(StringComparer.Ordinal);
                var removedEarly = new HashSet<string>(StringComparer.Ordinal);
                bool deleteUnsure = false;
                void Scan(RemoteItem it, List<RemoteItem>? order, bool trusted)
                {
                    job.Checkpoint();
                    // A link is removed as a link; what it points to is never touched.
                    if (it.IsDirectory && !it.IsLink)
                    {
                        if (!linkState.TryGetValue(it.Path, out var link)) linkState[it.Path] = link = trusted ? false : client.IsLink(it.Path);
                        if (link == true) it = it with { IsLink = true };
                        else if (link == null && !trusted)
                        {
                            if (order == null) { unsure.Add(it.Path); return; }
                            if (!deleteUnsure) { keepContents.Add(it.Path); order.Add(it); return; }
                            trusted = true; // the user chose to delete what is inside these
                        }
                        if (link != true)
                        {
                            // Remove-folder first: it works on an empty folder and on a Windows junction (some Windows
                            // servers report one as a plain folder) and never removes contents. Only a folder it refuses is opened.
                            if (order != null && TryRemoveFolder(client, it.Path)) { removedEarly.Add(it.Path); order.Add(it); return; }
                            if (!listings.TryGetValue(it.Path, out var list)) listings[it.Path] = list = client.List(it.Path);
                            foreach (var e in list)
                                Scan(new RemoteItem(RemotePath.Combine(it.Path, e.Name), e.IsDirectory, e.IsLink, e.Size, e.Modified), order, trusted);
                        }
                    }
                    order?.Add(it); // children before their folder
                }
                foreach (var it in items) Scan(it, null, false);
                if (unsure.Count > 0)
                {
                    var choice = questions.UnsureLinks(unsure, job.Token);
                    if (choice == ConflictChoice.Cancel) { job.Cancel(); job.Token.ThrowIfCancellationRequested(); }
                    deleteUnsure = choice == ConflictChoice.Replace;
                }
                var order = new List<RemoteItem>();
                foreach (var it in items) Scan(it, order, false);
                job.TotalItems = order.Count;
                job.Status = JobStatus.Running;
                foreach (var it in order)
                {
                    job.Checkpoint();
                    job.CurrentItem = it.Path;
                    try
                    {
                        if (removedEarly.Contains(it.Path)) { }
                        else if (keepContents.Contains(it.Path)) DeleteKeepingContents(client, it.Path);
                        else if (it.IsDirectory && !it.IsLink) client.DeleteDirectory(it.Path);
                        else client.DeleteFile(it.Path);
                        job.ItemDone();
                    }
                    catch (Exception ex)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        if (Lost(job, client, it.Path, ex)) break;
                    }
                }
                job.Summary = $"{job.DoneItems} item(s) deleted on the server";
            }
            finally { client.Dispose(); }
        }, "delete");
    }

    // ---- rename on the server ------------------------------------------------------------------

    /// <summary>
    /// Renames after re-reading the folder: the tab's list may be old, and many FTP servers replace an existing item
    /// on rename without asking. Refuses when another item has the new name (case ignored, for Windows servers).
    /// </summary>
    public static void RenameIfFree(RemoteClient client, string dir, string oldName, string newName)
    {
        if (client.List(dir).Any(e => e.Name != oldName && string.Equals(e.Name, newName, StringComparison.OrdinalIgnoreCase)))
            throw new RemoteException($"\"{newName}\" already exists here (the list was out of date). Nothing was renamed.");
        client.Rename(RemotePath.Combine(dir, oldName), RemotePath.Combine(dir, newName), replace: false);
    }

    // ---- helpers ------------------------------------------------------------------------------

    /// <summary>Records the error; true when the connection is gone and the job should stop.</summary>
    private static bool Lost(FileJob job, RemoteClient client, string path, Exception ex)
    {
        job.AddError(path, ex is RemoteException ? ex.Message : ErrorText.Friendly(ex));
        if (client.IsConnected) return false;
        job.AddError("", "The connection was lost. The rest was not transferred; nothing is retried automatically.");
        return true;
    }

    private static void TryDeleteLocal(string path) { try { File.Delete(path); } catch { } }

    /// <summary>True when the server removed the folder as it is (empty, or a link it removes as a link).</summary>
    private static bool TryRemoveFolder(RemoteClient client, string path)
    {
        try { client.DeleteDirectory(path); return true; }
        catch (Exception) when (client.IsConnected) { return false; }
    }

    /// <summary>
    /// Removes a folder that may be a link without touching what is inside: remove-folder works on an empty folder
    /// (and on Windows links), delete-file on a Unix link. Neither removes contents, so a full real folder stays.
    /// </summary>
    private static void DeleteKeepingContents(RemoteClient client, string path)
    {
        try { client.DeleteDirectory(path); return; }
        catch (Exception) when (client.IsConnected) { }
        try { client.DeleteFile(path); }
        catch (Exception ex) when (client.IsConnected)
        {
            throw new RemoteException("Not deleted: the server could not say whether this folder is a link, and its contents were kept as you chose.", ex);
        }
    }

    /// <summary>"a.txt" -> "a (2).txt" until the name is free on the server.</summary>
    internal static string UniqueName(string name, Func<string, bool> taken)
    {
        if (!taken(name)) return name;
        string ext = Path.GetExtension(name), stem = name[..^ext.Length];
        for (int n = 2; n < 10000; n++)
        {
            string c = $"{stem} ({n}){ext}";
            if (!taken(c)) return c;
        }
        return $"{stem} ({Guid.NewGuid():N}){ext}";
    }

    /// <summary>Remembers "apply to all" answers for the rest of the job.</summary>
    private sealed class ConflictMemo(IConflictResolver resolver)
    {
        private ConflictChoice? _all;
        public ConflictChoice Ask(ConflictInfo info, FileJob job)
        {
            if (_all is { } a) return a;
            var r = resolver.Resolve(info, job.Token);
            if (r.Choice == ConflictChoice.Cancel) { job.Cancel(); job.Token.ThrowIfCancellationRequested(); }
            if (r.ApplyToAll) _all = r.Choice;
            return r.Choice;
        }
    }
}
