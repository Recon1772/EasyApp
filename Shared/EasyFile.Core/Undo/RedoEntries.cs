using EasyFile.Core.IO;
using EasyFile.Core.Operations;

namespace EasyFile.Core.Undo;

/// <summary>
/// One step that can be done again after it was undone (Ctrl+Y). Like undo, it checks the disk first and never
/// overwrites. It returns the undo step for what it did, which goes back on the undo stack.
/// </summary>
public abstract class RedoEntry
{
    public abstract string Description { get; }
    public abstract (UndoResult Result, UndoEntry? Undo) Redo(IFileSystem fs, CancellationToken ct);
    /// <summary>True when an item moves to another drive (slow): the UI runs that redo as a cancellable task.</summary>
    public virtual bool CrossesDrives => false;

    protected UndoResult Finish(int ok, List<string> problems) =>
        problems.Count == 0
            ? UndoResult.Ok($"Redid {Description}.")
            : new UndoResult(ok > 0, ok > 0 ? $"Partly redid {Description}: {problems.Count} item(s) could not be done again." : $"Could not redo {Description}.", problems);
}

/// <summary>Redo a rename (also a batch): the same names again, through BatchRename's planner so swaps work.</summary>
public sealed class RenameRedo : RedoEntry
{
    private readonly IReadOnlyList<(string From, string To)> _pairs;
    public RenameRedo(IReadOnlyList<(string From, string To)> pairs) { _pairs = pairs; }

    public override string Description => new RenameUndo(_pairs).Description;

    public override (UndoResult, UndoEntry?) Redo(IFileSystem fs, CancellationToken ct)
    {
        // Undoing the opposite rename is exactly "rename again", with the same checks.
        var r = new RenameUndo(_pairs.Select(p => (p.To, p.From)).ToList()).Undo(fs);
        if (!r.Success) return (new UndoResult(false, $"Could not redo {Description}.", r.Problems), null);
        return (UndoResult.Ok($"Redid {Description}."), new RenameUndo(_pairs));
    }
}

/// <summary>Redo a move: what the move had replaced goes to the bin again, then every item moves again.</summary>
public sealed class MoveRedo : RedoEntry
{
    private readonly IReadOnlyList<(string From, string To)> _moves;
    private readonly IReadOnlyList<string> _removedSourceDirs, _replaced, _createdDestDirs;

    public MoveRedo(IReadOnlyList<(string From, string To)> moves, IReadOnlyList<string> removedSourceDirs,
        IReadOnlyList<string> replaced, IReadOnlyList<string> createdDestDirs)
    {
        _moves = moves; _removedSourceDirs = removedSourceDirs; _replaced = replaced; _createdDestDirs = createdDestDirs;
    }

    public override string Description => new MoveUndo(_moves).Description;
    public override bool CrossesDrives => _moves.Any(m => !RealFileSystem.SameVolume(m.From, m.To));

    public override (UndoResult, UndoEntry?) Redo(IFileSystem fs, CancellationToken ct)
    {
        var problems = new List<string>();
        var replaced = new List<(string, DateTime)>();
        foreach (var p in _replaced.Where(fs.Exists))
        {
            var when = DateTime.UtcNow;
            if (fs.RecycleBin.Recycle(new[] { p }, out var err)) replaced.Add((p, when));
            else problems.Add($"Kept \"{Path.GetFileName(p)}\" (it could not go to the Recycle Bin), so the item meant to replace it stays where it is. {err}");
        }
        var done = new List<(string, string)>();
        foreach (var (from, to) in _moves)
        {
            if (ct.IsCancellationRequested) { problems.Add($"Redo cancelled: {_moves.Count - done.Count} item(s) were not moved."); break; }
            if (!fs.Exists(from)) { problems.Add($"\"{Path.GetFileName(from)}\" is no longer where it was."); continue; }
            if (fs.Exists(to)) { problems.Add($"\"{Path.GetFileName(to)}\" already exists at the destination."); continue; }
            try
            {
                fs.Move(from, to, ct);
                done.Add((from, to));
            }
            catch (PartialMoveException pm)
            {
                problems.Add(pm.Message);
                problems.AddRange(pm.MoveBack()); // put back what got across, so nothing is split between two drives
            }
            catch (Exception ex) { problems.Add(ErrorText.Friendly(ex, from)); }
        }
        var removed = new List<string>();
        foreach (var d in _removedSourceDirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (!fs.DirectoryExists(d)) continue;
                fs.DeleteEmptyDirectory(d);
                if (!fs.DirectoryExists(d)) removed.Add(d);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add(ErrorText.Friendly(ex, d)); }
        }
        UndoEntry? undo = done.Count > 0 || replaced.Count > 0 ? new MoveUndoWithCleanup(done, removed, replaced, _createdDestDirs) : null;
        return (Finish(done.Count, problems), undo);
    }
}

/// <summary>Redo a delete to the Recycle Bin: the same items go to the bin again.</summary>
public sealed class RecycleRedo : RedoEntry
{
    private readonly IReadOnlyList<string> _paths;
    public RecycleRedo(IReadOnlyList<string> paths) { _paths = paths; }

    public override string Description => new RecycleUndo(_paths, default).Description;

    public override (UndoResult, UndoEntry?) Redo(IFileSystem fs, CancellationToken ct)
    {
        var problems = new List<string>();
        var existing = _paths.Where(fs.Exists).ToList();
        foreach (var p in _paths.Except(existing)) problems.Add($"\"{Path.GetFileName(p)}\" is no longer there.");
        if (existing.Count == 0) return (Finish(0, problems), null);
        var start = DateTime.UtcNow;
        if (!fs.RecycleBin.Recycle(existing, out var err))
        {
            // The bin may have taken some before it failed: those can be undone again.
            var gone = existing.Where(p => !fs.Exists(p)).ToList();
            problems.Add(err ?? "The Recycle Bin refused the items.");
            return (Finish(gone.Count, problems), gone.Count > 0 ? new RecycleUndo(gone, start) : null);
        }
        return (Finish(existing.Count, problems), new RecycleUndo(existing, start));
    }
}

/// <summary>Redo "new folder" after its undo removed it while empty: the folder is made again.</summary>
public sealed class CreateFolderRedo : RedoEntry
{
    private readonly string _path;
    public CreateFolderRedo(string path) { _path = path; }

    public override string Description => new CreateUndo(_path, true).Description;

    public override (UndoResult, UndoEntry?) Redo(IFileSystem fs, CancellationToken ct)
    {
        if (fs.Exists(_path)) return (new UndoResult(false, $"Could not redo {Description}.", new[] { "An item with this name exists again." }), null);
        try { fs.CreateDirectory(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new UndoResult(false, $"Could not redo {Description}.", new[] { ErrorText.Friendly(ex, _path) }), null);
        }
        return (UndoResult.Ok($"Redid {Description}."), new CreateUndo(_path, true));
    }
}

/// <summary>Redo "new folder" / "new file" after its undo sent it (with content) to the bin: it comes back from there.</summary>
public sealed class RestoreCreatedRedo : RedoEntry
{
    private readonly string _path;
    private readonly bool _isDirectory;
    private readonly DateTime _recycledUtc;

    public RestoreCreatedRedo(string path, bool isDirectory, DateTime recycledUtc) { _path = path; _isDirectory = isDirectory; _recycledUtc = recycledUtc; }

    public override string Description => new CreateUndo(_path, _isDirectory).Description;

    public override (UndoResult, UndoEntry?) Redo(IFileSystem fs, CancellationToken ct)
    {
        if (fs.Exists(_path)) return (new UndoResult(false, $"Could not redo {Description}.", new[] { "An item with this name exists again." }), null);
        if (!fs.RecycleBin.TryRestore(_path, _recycledUtc, out var err))
            return (new UndoResult(false, $"Could not redo {Description}.", new[] { err ?? "It is no longer in the Recycle Bin." }), null);
        return (UndoResult.Ok($"Redid {Description}."), new CreateUndo(_path, _isDirectory));
    }
}
