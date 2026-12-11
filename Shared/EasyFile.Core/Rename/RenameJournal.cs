using System.Text;
using System.Text.Json;
using EasyApp.Common;
using EasyFile.Core.IO;

namespace EasyFile.Core.Rename;

/// <summary>One item of a batch: its old name, its temporary name (null when the batch needs none) and its new name.</summary>
public sealed record RenameJournalItem(string Old, string? Temp, string Final);

/// <summary>An interrupted batch found on start.</summary>
public sealed record RenameLeftover(string File, DateTime Started, IReadOnlyList<RenameJournalItem> Items);

public sealed record RenameRecovery(int Done, IReadOnlyList<string> Problems);

/// <summary>A batch rename that failed and could not be fully rolled back. The journal is kept for the next start.</summary>
public sealed class RenameIncompleteException(string message, Exception inner) : IOException(message, inner);

/// <summary>
/// Journal of a batch rename, so a batch interrupted between its two steps (app killed, failed rollback) can be
/// finished or undone on the next start instead of leaving items with ~nf-….tmp names.
/// File format (append-only, one line each): the items as JSON; "phase2" once temp → final moves start;
/// "at [..]" with every item's current path after a failed rollback. The file stays open (others may only read)
/// while the batch runs, so another running copy of Files never takes it for a leftover.
/// </summary>
public sealed class RenameJournal : IDisposable
{
    /// <summary>Tests point this at a temporary folder.</summary>
    internal static string? FolderOverride;
    public static string Folder => FolderOverride ?? Path.Combine(AppPaths.Roaming("EasyFile"), "rename-journal");

    private readonly FileStream _stream;
    private readonly string _path;

    private RenameJournal(FileStream stream, string path) { _stream = stream; _path = path; }

    /// <summary>Writes the journal (flushed to disk) before the first move.</summary>
    public static RenameJournal Begin(IReadOnlyList<RenameJournalItem> items)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        var j = new RenameJournal(stream, path);
        try { j.Append(JsonSerializer.Serialize(items)); }
        catch { j.Dispose(); try { File.Delete(path); } catch { } throw; }
        return j;
    }

    public void MarkPhase2() => Append("phase2");

    /// <summary>Records where each item is now (after a rollback that did not fully succeed).</summary>
    public void RecordPositions(IReadOnlyList<string> at) => Append("at " + JsonSerializer.Serialize(at));

    /// <summary>The batch finished (or was fully rolled back): the journal is no longer needed.</summary>
    public void Complete()
    {
        _stream.Dispose();
        try { File.Delete(_path); } catch (Exception ex) { CoreLog.Error("Could not delete rename journal " + _path, ex); }
    }

    public void Dispose() => _stream.Dispose();

    private void Append(string line)
    {
        _stream.Seek(0, SeekOrigin.End);
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        _stream.Write(bytes);
        _stream.Flush(flushToDisk: true);
    }

    // ---- reading and recovery ----

    private sealed record State(List<RenameJournalItem> Items, bool Phase2, List<string>? At);

    /// <summary>A partly written last line (crash while appending) is ignored. null when even the items can't be read.</summary>
    private static State? Parse(string text)
    {
        var lines = text.Split('\n');
        List<RenameJournalItem>? items;
        try { items = JsonSerializer.Deserialize<List<RenameJournalItem>>(lines[0]); }
        catch (JsonException) { return null; }
        if (items == null || items.Count == 0) return null;
        bool phase2 = false;
        List<string>? at = null;
        foreach (var line in lines.Skip(1))
        {
            if (line == "phase2") phase2 = true;
            else if (line.StartsWith("at ", StringComparison.Ordinal))
            {
                try
                {
                    var a = JsonSerializer.Deserialize<List<string>>(line[3..]);
                    if (a != null && a.Count == items.Count) at = a;
                }
                catch (JsonException) { }
            }
        }
        return new State(items, phase2, at);
    }

    /// <summary>
    /// Where item <paramref name="i"/> is now. A temp name is unique, so if it exists the item is there; otherwise
    /// the phase says: before "phase2" items not yet moved are at their old name, after it at their new name.
    /// </summary>
    private static string Locate(State s, int i, IFileSystem fs)
    {
        if (s.At != null) return s.At[i];
        var it = s.Items[i];
        if (it.Temp != null) return fs.Exists(it.Temp) ? it.Temp : s.Phase2 ? it.Final : it.Old;
        // A batch without temp names has no overlap between old and new names.
        return fs.Exists(it.Old) ? it.Old : it.Final;
    }

    /// <summary>Journals left by interrupted batches (not ones another running copy still holds open). Touches only the data folder.</summary>
    public static List<RenameLeftover> FindLeftovers()
    {
        var result = new List<RenameLeftover>();
        if (!Directory.Exists(Folder)) return result;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            string text;
            try
            {
                using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                using var r = new StreamReader(s, Encoding.UTF8);
                text = r.ReadToEnd();
            }
            catch (IOException) { continue; } // still in use by a running batch
            catch (UnauthorizedAccessException) { continue; }
            var state = Parse(text);
            if (state == null)
            {
                // The items line is written and flushed before the first move, so nothing was renamed.
                CoreLog.Info("Removing unreadable rename journal (no items were renamed): " + file);
                try { File.Delete(file); } catch { }
                continue;
            }
            result.Add(new RenameLeftover(file, File.GetCreationTime(file), state.Items));
        }
        return result;
    }

    /// <summary>
    /// Puts every item of an interrupted batch at its new name (<paramref name="finish"/>) or back at its old name.
    /// Moves go through fresh temp names so swaps work. An item whose name is now taken by something outside the
    /// batch stays where it was and is reported. Touches the items' folders: call it off the UI thread.
    /// </summary>
    public static RenameRecovery Recover(string file, bool finish, IFileSystem? fs = null)
    {
        fs ??= RealFileSystem.Instance;
        var problems = new List<string>();
        int done = 0;
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            string text;
            using (var r = new StreamReader(stream, Encoding.UTF8, leaveOpen: true)) text = r.ReadToEnd();
            var state = Parse(text);
            if (state != null)
            {
                var j = new RenameJournal(stream, file);
                int n = state.Items.Count;
                var at = new string[n];
                var moving = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    var it = state.Items[i];
                    at[i] = Locate(state, i, fs);
                    string goal = finish ? it.Final : it.Old;
                    if (!fs.Exists(at[i])) { problems.Add($"\"{Path.GetFileName(it.Old)}\" (new name \"{Path.GetFileName(it.Final)}\") was not found."); continue; }
                    if (string.Equals(at[i], goal, StringComparison.Ordinal)) { done++; continue; }
                    moving.Add(i);
                }
                // Pass 1: everything that must move goes to a fresh temp name, freeing the names inside the batch.
                var from = new Dictionary<int, string>();
                foreach (int i in moving.ToList())
                {
                    string dir = Path.GetDirectoryName(at[i]) ?? "";
                    string temp = Path.Combine(dir, $"~nf-{Guid.NewGuid():N}.tmp");
                    try { fs.Move(at[i], temp); from[i] = at[i]; at[i] = temp; }
                    catch (Exception ex) { moving.Remove(i); problems.Add($"\"{Path.GetFileName(at[i])}\": {ErrorText.Friendly(ex)}"); }
                }
                j.RecordPositions(at);
                // Pass 2: temp → goal, unless something outside the batch took the name meanwhile.
                foreach (int i in moving)
                {
                    var it = state.Items[i];
                    string goal = finish ? it.Final : it.Old;
                    if (!fs.Exists(goal))
                    {
                        try { fs.Move(at[i], goal); at[i] = goal; done++; continue; }
                        catch (Exception ex) { CoreLog.Error($"Rename recovery: {at[i]} -> {goal}", ex); }
                    }
                    // Name taken (or the move failed): put it back where it was if that is still free.
                    if (!fs.Exists(from[i])) { try { fs.Move(at[i], from[i]); at[i] = from[i]; } catch { } }
                    problems.Add($"\"{Path.GetFileName(goal)}\" is taken, so this item is still called \"{Path.GetFileName(at[i])}\" (in {Path.GetDirectoryName(at[i])}).");
                }
                for (int i = 0; i < n; i++)
                    CoreLog.Info($"Rename recovery ({(finish ? "finish" : "undo")}): old \"{state.Items[i].Old}\", new \"{state.Items[i].Final}\", now \"{at[i]}\"");
            }
        }
        try { File.Delete(file); } catch (Exception ex) { CoreLog.Error("Could not delete rename journal " + file, ex); }
        return new RenameRecovery(done, problems);
    }
}
