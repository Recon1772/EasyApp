using System.IO;
using System.Text.Json;
using EasyStart.IconStudio.Models;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// batch-in-progress.json in Icon Studio's data folder: written before a batch changes anything, deleted when it
/// has finished or been rolled back. Still there at the next start = the process ended halfway through a batch.
/// </summary>
public sealed class BatchJournal
{
    public const string FileName = "batch-in-progress.json";

    public string GroupId { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Targets that already had a patch before the batch ("Type|Key"); undoing the batch leaves those.</summary>
    public List<string> PatchedBefore { get; set; } = new();

    public static string Key(PatchTargetType type, string targetKey) => $"{type}|{targetKey.ToLowerInvariant()}";

    public void Save(string dataDir)
    {
        string path = Path.Combine(dataDir, FileName);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(temp, path, overwrite: true);
    }

    public static BatchJournal? Load(string dataDir)
    {
        string path = Path.Combine(dataDir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<BatchJournal>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: nothing to offer; the batch's entries are still in Backups as one action.
            IconStudioLog.Error($"Could not read {path}; deleting it", ex);
            Delete(dataDir);
            return null;
        }
    }

    public static void Delete(string dataDir)
    {
        string path = Path.Combine(dataDir, FileName);
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind: the next start asks about a batch that had in fact finished; the user can keep it.
            IconStudioLog.Warn($"Could not delete {path}: {ex.Message}");
        }
    }
}
