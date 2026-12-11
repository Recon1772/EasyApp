using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Rendering;

namespace EasyStart.IconStudio.Patching;

/// <summary>One protected change, done by a short-lived elevated copy of EasyStart.</summary>
public sealed class ElevatedJob
{
    public string Op { get; set; } = "";               // PatchFolder | PatchAppShortcut | Restore
    public string Target { get; set; } = "";           // folder path, shortcut path, or the backup's TargetKey
    public string DisplayName { get; set; } = "";
    public string IconId { get; set; } = "";
    public IconLookOptions Look { get; set; } = new();
    public string? CustomImagePath { get; set; }
    public bool TintCustomImage { get; set; }
    public string? RawIconPath { get; set; }
    public int RawIconIndex { get; set; }
    public bool Portable { get; set; }
    public string? EntryId { get; set; }               // Restore: the backup entry to restore
    public List<ElevatedRestore>? Restores { get; set; } // RestoreMany: the entries to restore, in one UAC prompt
    public string DataDir { get; set; } = "";          // the user's Icon Studio data folder
    public string ResultPath { get; set; } = "";
}

/// <summary>One entry of a RestoreMany job; the helper sends it back with Success and Message filled in.</summary>
public sealed class ElevatedRestore
{
    public string EntryId { get; set; } = "";
    public string Target { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>
/// Runs a single protected icon change elevated. EasyStart itself never runs elevated for this:
/// it starts "EasyStart.exe --iconstudio-elevated &lt;job&gt;" with a UAC prompt, that process does
/// the one change and exits. The job travels on the command line, which Windows shows in the UAC
/// prompt and which cannot be swapped after approval.
/// </summary>
public static class Elevation
{
    public const string Switch = "--iconstudio-elevated";

    private const string Declined = "Not changed: administrator permission was not given.";
    private static string NoReport => $"The administrator helper did not report back (details may be in {IconStudioLog.LogPath}).";

    private const string NotProtected = "Not changed: this needs administrator rights, and only a copy installed with the setup " +
        "program (in Program Files) asks for them. This copy is in a folder other programs can change.";

    /// <summary>True for an exe under Program Files (only administrators can change it), reached without links.</summary>
    public static bool IsProtectedInstall(string exe)
    {
        string full = Path.GetFullPath(exe);
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length > 0 && full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return !PathSafety.GoesThroughLink(full);
        }
        return false;
    }

    // Windows limits a command line to 32,767 characters; keep each job well under it.
    private const int MaxPayload = 30_000;

    /// <summary>Normal process: ask for elevation and wait for the helper. Blocks until it exits.</summary>
    public static PatchResult Run(ElevatedJob job)
    {
        var run = Launch(job);
        return new PatchResult(run.Success, run.Output);
    }

    /// <summary>
    /// P6: restores the protected entries with one UAC prompt (more only if the list is too long for one
    /// command line). Returns each entry's result by entry id. If the user declines, no further prompt follows.
    /// </summary>
    public static Dictionary<string, PatchResult> RunRestores(IReadOnlyList<PatchBackupEntry> entries, string dataDir)
    {
        var chunks = new List<List<ElevatedRestore>> { new() };
        foreach (var e in entries)
        {
            var item = new ElevatedRestore { EntryId = e.Id, Target = e.TargetKey };
            chunks[^1].Add(item);
            if (chunks[^1].Count > 1 && Encode(RestoreJob(chunks[^1], dataDir)).Length > MaxPayload)
            {
                chunks[^1].RemoveAt(chunks[^1].Count - 1);
                chunks.Add(new() { item });
            }
        }

        var results = new Dictionary<string, PatchResult>();
        bool declined = false;
        foreach (var chunk in chunks.Where(c => c.Count > 0))
        {
            if (declined)
            {
                foreach (var item in chunk) results[item.EntryId] = new PatchResult(false, Declined);
                continue;
            }

            var run = Launch(RestoreJob(chunk, dataDir));
            declined = run.Cancelled;
            List<ElevatedRestore>? reported = null;
            if (run.Started)
            {
                try { reported = JsonSerializer.Deserialize<List<ElevatedRestore>>(run.Output); }
                catch (JsonException)
                {
                    // The helper failed before restoring anything and wrote a plain message: it applies to every entry.
                }
            }
            foreach (var item in chunk)
            {
                var r = reported?.FirstOrDefault(x => x.EntryId == item.EntryId);
                results[item.EntryId] = r != null ? new PatchResult(r.Success, r.Message) : new PatchResult(false, run.Output);
            }
        }
        return results;
    }

    private static ElevatedJob RestoreJob(List<ElevatedRestore> items, string dataDir)
        => new() { Op = "RestoreMany", Restores = items, DataDir = dataDir, ResultPath = Path.Combine(Path.GetTempPath(), $"EasyStart-IconStudio-{Guid.NewGuid():N}.txt") };

    private static string Encode(ElevatedJob job) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(job)));

    private sealed record HelperRun(bool Started, bool Cancelled, bool Success, string Output);

    /// <summary>Starts the elevated helper for one job and waits; Output is what it reported, or why it did not run.</summary>
    private static HelperRun Launch(ElevatedJob job)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("No process path.");
        // An exe in a folder other programs can write could be swapped before the prompt (POLISH_Security #4).
        if (!IsProtectedInstall(exe)) return new HelperRun(false, false, false, NotProtected);
        job.ResultPath = Path.Combine(Path.GetTempPath(), $"EasyStart-IconStudio-{Guid.NewGuid():N}.txt");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, $"{Switch} {Encode(job)}") { UseShellExecute = true, Verb = "runas" })!;
            p.WaitForExit();
            string message = File.Exists(job.ResultPath) ? File.ReadAllText(job.ResultPath) : NoReport;
            return new HelperRun(true, false, p.ExitCode == 0, message);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            return new HelperRun(false, true, false, Declined);
        }
        catch (Exception ex)
        {
            IconStudioLog.Error("Starting the administrator helper failed", ex);
            return new HelperRun(false, false, false, "Could not start the administrator helper: " + ex.Message);
        }
        finally
        {
            try { File.Delete(job.ResultPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only a one-line result left in %TEMP%; Windows' temp cleanup removes it.
                IconStudioLog.Warn($"Could not delete the helper's result file {job.ResultPath}: {ex.Message}");
            }
        }
    }

    /// <summary>Elevated process: do the job, write a one-line result, return the exit code.</summary>
    public static int Execute(string payload)
    {
        ElevatedJob? job = null;
        PatchResult result;
        try
        {
            job = JsonSerializer.Deserialize<ElevatedJob>(Encoding.UTF8.GetString(Convert.FromBase64String(payload)))
                  ?? throw new InvalidDataException("Empty job.");
            // Anyone can start this helper with any job, so only trust what the normal process would send.
            if (!PathSafety.IsResultPath(job.ResultPath)) { job.ResultPath = ""; throw new InvalidDataException("Unexpected result file."); }
            if (!PathSafety.IsIconStudioDataDir(job.DataDir)) throw new InvalidDataException("Unexpected data folder: " + job.DataDir);
            CheckNoLinks(job.DataDir);
            var service = new IconPatchService(new BackupStore(job.DataDir));
            var icon = IconCatalog.GetById(job.IconId);
            var raw = job.RawIconPath != null ? new RawIconSource(job.RawIconPath, job.RawIconIndex) : null;
            var image = LoadImage(job.CustomImagePath);

            result = job.Op switch
            {
                "PatchFolder" => service.PatchFolder(job.Target, icon, job.Look, job.Portable, image, job.TintCustomImage, raw: raw),
                "PatchAppShortcut" => service.PatchAppShortcut(
                    new AppShortcutTargetItem { Name = job.DisplayName, ShortcutPath = job.Target, LocationGroup = "Elevated" },
                    icon, job.Look, copyToUserStartMenuIfProtected: false, image, job.TintCustomImage, raw: raw),
                "Restore" => Restore(service, job),
                "RestoreMany" => RestoreMany(service, job),
                _ => new PatchResult(false, "Unknown job: " + job.Op),
            };
        }
        catch (Exception ex)
        {
            result = new PatchResult(false, "Administrator helper failed: " + ex.Message);
        }

        if (job != null && !string.IsNullOrEmpty(job.ResultPath))
        {
            // CreateNew: never write through a file (or link) someone put there first.
            try
            {
                using var fs = new FileStream(job.ResultPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(Encoding.UTF8.GetBytes(result.Message));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The caller then reports "did not report back" and points at this log.
                IconStudioLog.Error($"Administrator helper could not write its result to {job.ResultPath} (result was: {result.Message})", ex);
            }
        }
        return result.Success ? 0 : 1;
    }

    private static PatchResult Restore(IconPatchService service, ElevatedJob job)
    {
        var entry = service.Backups.Entries.FirstOrDefault(e => e.Id == job.EntryId);
        // backups.json is user-writable, so only restore the target the user approved.
        if (entry == null || !string.Equals(entry.TargetKey, job.Target, StringComparison.OrdinalIgnoreCase))
            return new PatchResult(false, "That backup no longer matches; nothing was changed.");
        return service.RestoreEntry(entry);
    }

    /// <summary>Restores each listed entry; the message is the list with each result, as JSON.</summary>
    private static PatchResult RestoreMany(IconPatchService service, ElevatedJob job)
    {
        var items = job.Restores ?? new();
        foreach (var item in items)
        {
            var r = Restore(service, new ElevatedJob { EntryId = item.EntryId, Target = item.Target });
            item.Success = r.Success;
            item.Message = r.Message;
        }
        return new PatchResult(items.All(i => i.Success), JsonSerializer.Serialize(items));
    }

    /// <summary>
    /// The helper writes backups.json, its .bak/.tmp, icons and the log as admin: none of those folders or
    /// files may be a junction or symbolic link that sends the write somewhere else.
    /// </summary>
    public static void CheckNoLinks(string dataDir)
    {
        string? logDir = Path.GetDirectoryName(IconStudioLog.LogPath);
        foreach (string dir in new[] { dataDir, Path.Combine(dataDir, "PatchedIcons"), logDir ?? "" })
        {
            if (dir.Length > 0 && PathSafety.FolderHasLink(dir))
                throw new InvalidDataException($"\"{dir}\" is or contains a junction or symbolic link, so the administrator helper changed nothing.");
        }
    }

    private static BitmapImage? LoadImage(string? path)
        => string.IsNullOrEmpty(path) || !File.Exists(path) ? null : IconPatchService.LoadImageFile(path);
}
