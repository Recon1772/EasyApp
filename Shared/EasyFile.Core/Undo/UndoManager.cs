using EasyFile.Core.IO;

namespace EasyFile.Core.Undo;

public sealed record UndoResult(bool Success, string Message, IReadOnlyList<string> Problems)
{
    public static UndoResult Ok(string msg) => new(true, msg, Array.Empty<string>());

    /// <summary>Folder moves to another drive that stopped part-way; the UI offers to move them back.</summary>
    public IReadOnlyList<PartialMoveException> PartialMoves { get; init; } = Array.Empty<PartialMoveException>();
}

/// <summary>One undoable step. Every entry checks the disk before acting and never overwrites.</summary>
public abstract class UndoEntry
{
    public DateTime CreatedUtc { get; } = DateTime.UtcNow;
    public abstract string Description { get; }
    public abstract UndoResult Undo(IFileSystem fs);
    /// <summary>Undo that can be cancelled. Only moves between drives (which can be slow) use the token.</summary>
    public virtual UndoResult Undo(IFileSystem fs, CancellationToken ct) => Undo(fs);

    /// <summary>The step that does this again after a full undo (Ctrl+Y), or null when it can't be redone (copy, sync).</summary>
    public virtual RedoEntry? MakeRedo() => null;

    protected static UndoResult Finish(string action, int ok, List<string> problems) =>
        problems.Count == 0
            ? UndoResult.Ok($"Undid {action}.")
            : new UndoResult(ok > 0, ok > 0 ? $"Partly undid {action}: {problems.Count} item(s) could not be restored." : $"Could not undo {action}.", problems);
}

public sealed class RenameUndo : UndoEntry
{
    public IReadOnlyList<(string From, string To)> Pairs { get; }
    public RenameUndo(IReadOnlyList<(string From, string To)> pairs) { Pairs = pairs; }
    public RenameUndo(string from, string to) : this(new[] { (from, to) }) { }

    public override string Description => Pairs.Count == 1
        ? $"rename of \"{Path.GetFileName(Pairs[0].From)}\" to \"{Path.GetFileName(Pairs[0].To)}\""
        : $"rename of {Pairs.Count} items";

    public override UndoResult Undo(IFileSystem fs)
    {
        // Reverse a batch through BatchRename's planner so swaps undo cleanly too.
        var previews = Pairs.Select(p => new Rename.RenamePreview(p.To, Path.GetFileName(p.To), Path.GetFileName(p.From), null)).ToList();
        var problems = new List<string>();
        foreach (var p in Pairs)
        {
            if (!fs.Exists(p.To)) problems.Add($"\"{Path.GetFileName(p.To)}\" no longer exists.");
            else if (fs.Exists(p.From) && !Pairs.Any(q => string.Equals(q.To, p.From, StringComparison.OrdinalIgnoreCase))
                     && !string.Equals(p.From, p.To, StringComparison.OrdinalIgnoreCase))
                problems.Add($"\"{Path.GetFileName(p.From)}\" exists again, so the old name is taken.");
        }
        if (problems.Count > 0) return new UndoResult(false, $"Could not undo {Description}.", problems);
        try
        {
            Rename.BatchRename.Apply(previews, fs);
            return UndoResult.Ok($"Undid {Description}.");
        }
        catch (Exception ex)
        {
            return new UndoResult(false, $"Could not undo {Description}.", new[] { ErrorText.Friendly(ex) });
        }
    }

    public override RedoEntry? MakeRedo() => new RenameRedo(Pairs);
}

/// <summary>Undo a move: every moved item is moved back. Items replaced at the target come back from the bin.</summary>
public sealed class MoveUndo : UndoEntry
{
    public IReadOnlyList<(string From, string To)> Moves { get; }
    public IReadOnlyList<string> RemovedSourceDirs { get; }
    public IReadOnlyList<(string Path, DateTime RecycledUtc)> Replaced { get; }

    public MoveUndo(IReadOnlyList<(string From, string To)> moves, IReadOnlyList<string>? removedSourceDirs = null,
                    IReadOnlyList<(string, DateTime)>? replaced = null)
    {
        Moves = moves;
        RemovedSourceDirs = removedSourceDirs ?? Array.Empty<string>();
        Replaced = replaced ?? Array.Empty<(string, DateTime)>();
    }

    public override string Description => Moves.Count == 1 ? $"move of \"{Path.GetFileName(Moves[0].From)}\"" : $"move of {Moves.Count} items";

    /// <summary>True when an item goes back to another drive (copy + delete, slow): the UI runs that undo as a cancellable task.</summary>
    public bool CrossesDrives => Moves.Any(m => !RealFileSystem.SameVolume(m.From, m.To));

    public override UndoResult Undo(IFileSystem fs) => Undo(fs, CancellationToken.None);

    public override UndoResult Undo(IFileSystem fs, CancellationToken ct)
    {
        var problems = new List<string>();
        var partial = new List<PartialMoveException>();
        int ok = 0;
        foreach (var d in RemovedSourceDirs.OrderBy(d => d.Length))
        {
            try { if (!fs.DirectoryExists(d)) fs.CreateDirectory(d); } catch (Exception ex) { problems.Add(ErrorText.Friendly(ex, d)); }
        }
        var moves = Moves.Reverse().ToList();
        for (int i = 0; i < moves.Count; i++)
        {
            var (from, to) = moves[i];
            if (ct.IsCancellationRequested) { problems.Add($"Undo cancelled: {moves.Count - i} item(s) were left at the destination."); break; }
            try
            {
                if (!fs.Exists(to)) { problems.Add($"\"{Path.GetFileName(to)}\" is no longer at the destination."); continue; }
                if (fs.Exists(from)) { problems.Add($"\"{Path.GetFileName(from)}\" already exists at the original location."); continue; }
                fs.Move(to, from, ct);
                ok++;
            }
            catch (PartialMoveException pm)
            {
                problems.Add(pm.Message);
                if (pm.MovedFiles.Count > 0) partial.Add(pm);
                else problems.AddRange(pm.MoveBack()); // nothing moved: just remove the empty folders it made
            }
            catch (Exception ex) { problems.Add(ErrorText.Friendly(ex, to)); }
        }
        RestoreReplaced(fs, Replaced, problems);
        return Finish(Description, ok, problems) with { PartialMoves = partial };
    }

    public override RedoEntry? MakeRedo() => new MoveRedo(Moves, RemovedSourceDirs, Replaced.Select(r => r.Path).ToList(), Array.Empty<string>());

    internal static void RestoreReplaced(IFileSystem fs, IReadOnlyList<(string Path, DateTime RecycledUtc)> replaced, List<string> problems)
    {
        foreach (var (path, when) in replaced)
        {
            if (fs.Exists(path)) { problems.Add($"Could not bring back the replaced \"{Path.GetFileName(path)}\": the name is in use."); continue; }
            if (!fs.RecycleBin.TryRestore(path, when, out var err)) problems.Add(err ?? $"Could not restore \"{Path.GetFileName(path)}\".");
        }
    }
}

/// <summary>Undo a copy: the copies go to the Recycle Bin (never deleted outright); replaced files come back.</summary>
public sealed class CopyUndo : UndoEntry
{
    public IReadOnlyList<string> Created { get; }
    public IReadOnlyList<(string Path, DateTime RecycledUtc)> Replaced { get; }

    public CopyUndo(IReadOnlyList<string> created, IReadOnlyList<(string, DateTime)>? replaced = null)
    {
        Created = created;
        Replaced = replaced ?? Array.Empty<(string, DateTime)>();
    }

    public override string Description => Created.Count == 1 ? $"copy of \"{Path.GetFileName(Created[0])}\"" : $"copy of {Created.Count} items";

    public override UndoResult Undo(IFileSystem fs)
    {
        var problems = new List<string>();
        var existing = Created.Where(fs.Exists).ToList();
        int missing = Created.Count - existing.Count;
        if (missing > 0) problems.Add($"{missing} copied item(s) were already gone.");
        int ok = 0;
        if (existing.Count > 0)
        {
            if (fs.RecycleBin.Recycle(existing, out var err)) ok = existing.Count;
            else problems.Add(err ?? "Could not move the copies to the Recycle Bin.");
        }
        if (ok > 0 || existing.Count == 0) MoveUndo.RestoreReplaced(fs, Replaced, problems);
        return Finish(Description, ok, problems);
    }
}

/// <summary>
/// Undo a whole sync in one step: new and updated items go to the Recycle Bin, then the old versions of
/// updated files and the items the sync deleted come back from the bin.
/// </summary>
public sealed class SyncUndo : UndoEntry
{
    private readonly CopyUndo _inner;
    private readonly int _count;

    public SyncUndo(IReadOnlyList<string> created, IReadOnlyList<(string, DateTime)> replacedOrDeleted, int count)
    {
        _inner = new CopyUndo(created, replacedOrDeleted);
        _count = count;
    }

    public override string Description => $"sync of {_count} item(s)";

    public override UndoResult Undo(IFileSystem fs)
    {
        var r = _inner.Undo(fs);
        return r with { Message = r.Message.Replace(_inner.Description, Description) };
    }
}

/// <summary>Undo "new folder" / "new file". An empty new folder is removed; anything with content goes to the bin.</summary>
public sealed class CreateUndo : UndoEntry
{
    public string Path { get; }
    public bool IsDirectory { get; }
    public CreateUndo(string path, bool isDirectory) { Path = path; IsDirectory = isDirectory; }

    /// <summary>Set when undo sent the item to the bin (it had content): redo brings it back from there.</summary>
    private DateTime? _recycledUtc;

    public override RedoEntry? MakeRedo() => _recycledUtc is { } when
        ? new RestoreCreatedRedo(Path, IsDirectory, when)
        : IsDirectory ? new CreateFolderRedo(Path) : null;

    public override string Description => $"creation of \"{System.IO.Path.GetFileName(Path)}\"";

    public override UndoResult Undo(IFileSystem fs)
    {
        try
        {
            if (!fs.Exists(Path)) return new UndoResult(false, $"Could not undo {Description}.", new[] { "It no longer exists." });
            if (IsDirectory && fs.DirectoryExists(Path) && !Directory.EnumerateFileSystemEntries(Path).Any())
            {
                fs.DeleteEmptyDirectory(Path);
                return UndoResult.Ok($"Undid {Description}.");
            }
            var when = DateTime.UtcNow;
            if (fs.RecycleBin.Recycle(new[] { Path }, out var err))
            {
                _recycledUtc = when;
                return UndoResult.Ok($"Undid {Description} (moved to the Recycle Bin).");
            }
            return new UndoResult(false, $"Could not undo {Description}.", new[] { err ?? "Recycle Bin refused the item." });
        }
        catch (Exception ex)
        {
            return new UndoResult(false, $"Could not undo {Description}.", new[] { ErrorText.Friendly(ex, Path) });
        }
    }
}

/// <summary>Undo "delete to Recycle Bin": each item is restored to where it was.</summary>
public sealed class RecycleUndo : UndoEntry
{
    public IReadOnlyList<string> Paths { get; }
    public DateTime DeletedUtc { get; }
    public RecycleUndo(IReadOnlyList<string> paths, DateTime deletedUtc) { Paths = paths; DeletedUtc = deletedUtc; }

    public override string Description => Paths.Count == 1 ? $"delete of \"{Path.GetFileName(Paths[0])}\"" : $"delete of {Paths.Count} items";

    public override UndoResult Undo(IFileSystem fs)
    {
        var problems = new List<string>();
        int ok = 0;
        foreach (var p in Paths)
        {
            if (fs.RecycleBin.TryRestore(p, DeletedUtc, out var err)) ok++;
            else problems.Add(err ?? $"Could not restore \"{Path.GetFileName(p)}\".");
        }
        return Finish(Description, ok, problems);
    }

    public override RedoEntry? MakeRedo() => new RecycleRedo(Paths);
}

/// <summary>Session-scoped undo stack (Ctrl+Z). Thread-safe; newest first.</summary>
public sealed class UndoManager
{
    private readonly LinkedList<UndoEntry> _stack = new();
    private readonly LinkedList<RedoEntry> _redo = new();
    private readonly object _gate = new();
    private readonly IFileSystem _fs;

    public UndoManager(IFileSystem? fs = null, int capacity = 200)
    {
        _fs = fs ?? RealFileSystem.Instance;
        Capacity = capacity;
    }

    public int Capacity { get; }
    public event Action? Changed;

    public int Count { get { lock (_gate) return _stack.Count; } }
    public bool CanUndo => Count > 0;
    public string? NextDescription { get { lock (_gate) return _stack.First?.Value.Description; } }
    /// <summary>The step the next Undo() would reverse, or null.</summary>
    public UndoEntry? Next { get { lock (_gate) return _stack.First?.Value; } }

    public bool CanRedo { get { lock (_gate) return _redo.Count > 0; } }
    public string? NextRedoDescription { get { lock (_gate) return _redo.First?.Value.Description; } }
    /// <summary>The step the next Redo() would do again, or null.</summary>
    public RedoEntry? NextRedo { get { lock (_gate) return _redo.First?.Value; } }

    /// <summary>A new file operation: it goes on the undo stack and ends whatever could be redone.</summary>
    public void Push(UndoEntry entry)
    {
        lock (_gate)
        {
            AddUndo(entry);
            _redo.Clear();
        }
        Changed?.Invoke();
    }

    private void AddUndo(UndoEntry entry)
    {
        _stack.AddFirst(entry);
        while (_stack.Count > Capacity) _stack.RemoveLast();
    }

    public UndoResult Undo(CancellationToken ct = default)
    {
        UndoEntry? e;
        lock (_gate)
        {
            e = _stack.First?.Value;
            if (e != null) _stack.RemoveFirst();
        }
        if (e == null) return new UndoResult(false, "Nothing to undo.", Array.Empty<string>());
        UndoResult r;
        try { r = e.Undo(_fs, ct); }
        catch (Exception ex)
        {
            CoreLog.Error("Undo failed", ex);
            r = new UndoResult(false, "Undo failed: " + ErrorText.Friendly(ex), Array.Empty<string>());
        }
        // Only a full undo can be redone: after a partial one the disk no longer matches either side.
        if (r.Success && r.Problems.Count == 0 && r.PartialMoves.Count == 0 && e.MakeRedo() is { } redo)
            lock (_gate)
            {
                _redo.AddFirst(redo);
                while (_redo.Count > Capacity) _redo.RemoveLast();
            }
        Changed?.Invoke();
        return r;
    }

    /// <summary>Does the last undone step again (Ctrl+Y); what it did goes back on the undo stack.</summary>
    public UndoResult Redo(CancellationToken ct = default)
    {
        RedoEntry? e;
        lock (_gate)
        {
            e = _redo.First?.Value;
            if (e != null) _redo.RemoveFirst();
        }
        if (e == null) return new UndoResult(false, "Nothing to redo.", Array.Empty<string>());
        UndoResult r;
        UndoEntry? again = null;
        try { (r, again) = e.Redo(_fs, ct); }
        catch (Exception ex)
        {
            CoreLog.Error("Redo failed", ex);
            r = new UndoResult(false, "Redo failed: " + ErrorText.Friendly(ex), Array.Empty<string>());
        }
        if (again != null) lock (_gate) AddUndo(again);
        Changed?.Invoke();
        return r;
    }

    public IReadOnlyList<string> History()
    {
        lock (_gate) return _stack.Select(e => e.Description).ToList();
    }
}
