namespace EasyFile.Core.IO;

/// <summary>
/// The small set of disk operations undo and rename need. Tests swap in a fake Recycle Bin;
/// everything else runs against a real temp folder.
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    bool Exists(string path) => FileExists(path) || DirectoryExists(path);
    /// <summary>Moves/renames a file or folder. Works for case-only renames and across volumes.</summary>
    void Move(string from, string to);
    /// <summary>Like Move; a folder moved to another drive checks <paramref name="ct"/> between files and throws
    /// <see cref="PartialMoveException"/> when it stops part-way (cancelled or failed).</summary>
    void Move(string from, string to, CancellationToken ct) => Move(from, to);
    void DeleteEmptyDirectory(string path);
    void CreateDirectory(string path);
    IRecycleBin RecycleBin { get; }
}

public sealed class RealFileSystem : IFileSystem
{
    public static readonly RealFileSystem Instance = new(WindowsRecycleBin.Instance);

    public RealFileSystem(IRecycleBin bin) { RecycleBin = bin; }

    public IRecycleBin RecycleBin { get; }
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void DeleteEmptyDirectory(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path, false);
    }

    public void Move(string from, string to) => Move(from, to, default);

    public void Move(string from, string to, CancellationToken ct)
    {
        from = from.TrimEnd('\\');
        to = to.TrimEnd('\\');
        bool caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && !string.Equals(from, to, StringComparison.Ordinal);
        string? parent = Path.GetDirectoryName(to);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);

        if (Directory.Exists(from))
        {
            if (caseOnly)
            {
                string tmp = from + ".~nf" + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(from, tmp);
                Directory.Move(tmp, to);
                return;
            }
            if (Exists(to)) throw new IOException($"\"{Path.GetFileName(to)}\" already exists.");
            if (SameVolume(from, to)) Directory.Move(from, to);
            else MoveDirectoryAcrossVolumes(from, to, ct);
        }
        else if (File.Exists(from))
        {
            if (!caseOnly && Exists(to)) throw new IOException($"\"{Path.GetFileName(to)}\" already exists.");
            File.Move(from, to, overwrite: false);
        }
        else
        {
            throw new FileNotFoundException($"\"{Path.GetFileName(from)}\" no longer exists.", from);
        }
    }

    private bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    internal static void MoveDirectoryAcrossVolumes(string from, string to, CancellationToken ct)
    {
        var done = new PartialMoveException.Progress();
        try { MoveTree(from, to, ct, done); }
        catch (Exception ex)
        {
            int total = done.Moved.Count;
            try { total += Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Count(); } catch { }
            throw new PartialMoveException(from, to, done, total, ex);
        }
    }

    private static void MoveTree(string from, string to, CancellationToken ct, PartialMoveException.Progress done)
    {
        if (!Directory.Exists(to)) { Directory.CreateDirectory(to); done.CreatedDirs.Add(to); }
        foreach (var f in Directory.EnumerateFiles(from).ToList())
        {
            ct.ThrowIfCancellationRequested();
            string dst = Path.Combine(to, Path.GetFileName(f));
            File.Move(f, dst);
            done.Moved.Add((f, dst));
        }
        foreach (var d in Directory.EnumerateDirectories(from).ToList())
            MoveTree(d, Path.Combine(to, Path.GetFileName(d)), ct, done);
        Directory.Delete(from, false);
        done.RemovedSourceDirs.Add(from);
    }
}

/// <summary>
/// A folder move to another drive stopped part-way (cancelled or failed). Nothing is lost: every file is either
/// still in the old place or already in the new one. <see cref="MoveBack"/> returns the moved files.
/// </summary>
public sealed class PartialMoveException : IOException
{
    internal sealed class Progress
    {
        public List<(string From, string To)> Moved { get; } = new();
        public List<string> CreatedDirs { get; } = new();
        public List<string> RemovedSourceDirs { get; } = new();
    }

    private readonly Progress _done;

    internal PartialMoveException(string from, string to, Progress done, int totalFiles, Exception inner)
        : base(Describe(from, to, done.Moved.Count, totalFiles, inner), inner)
    {
        From = from; To = to; _done = done; TotalFiles = totalFiles;
    }

    public string From { get; }
    public string To { get; }
    public int TotalFiles { get; }
    public bool Cancelled => InnerException is OperationCanceledException;
    public IReadOnlyList<(string From, string To)> MovedFiles => _done.Moved;

    private static string Describe(string from, string to, int moved, int total, Exception inner) =>
        (inner is OperationCanceledException ? "Moving stopped (cancelled). " : $"Moving stopped: {ErrorText.Friendly(inner)} ") +
        $"{moved} of {total} file(s) of \"{Path.GetFileName(from)}\" were moved to \"{to}\"; the rest are still in \"{from}\".";

    /// <summary>Moves the moved files back and removes the folders the move created (when empty). Returns problems, if any.</summary>
    public IReadOnlyList<string> MoveBack()
    {
        var problems = new List<string>();
        foreach (var d in _done.RemovedSourceDirs.OrderBy(d => d.Length))
        {
            try { Directory.CreateDirectory(d); } catch (Exception ex) { problems.Add(ErrorText.Friendly(ex, d)); }
        }
        for (int i = _done.Moved.Count - 1; i >= 0; i--)
        {
            var (src, dst) = _done.Moved[i];
            try
            {
                if (File.Exists(src)) { problems.Add($"\"{Path.GetFileName(src)}\" exists again in the old place; left in \"{Path.GetDirectoryName(dst)}\"."); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(src)!);
                File.Move(dst, src);
            }
            catch (Exception ex) { problems.Add(ErrorText.Friendly(ex, dst)); }
        }
        foreach (var d in _done.CreatedDirs.OrderByDescending(d => d.Length))
        {
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d, false); } catch { }
        }
        return problems;
    }
}
