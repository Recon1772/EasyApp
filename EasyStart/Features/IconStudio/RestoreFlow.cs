using System.Text;
using System.Windows;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Patching;

namespace EasyStart.IconStudio;

/// <summary>
/// P6: restores a set of backups, offers one UAC prompt for the protected ones, then shows
/// which were restored and which failed, with the reason for each.
/// </summary>
public static class RestoreFlow
{
    public static List<RestoreOutcome> Run(Window? owner, IconPatchService service, IReadOnlyList<PatchBackupEntry> entries)
    {
        var outcomes = service.RestoreEntries(entries);

        var protectedOnes = outcomes.Where(o => o.Result.NeedsAdmin).Select(o => o.Entry).ToList();
        if (protectedOnes.Count > 0)
        {
            string list = string.Join("\n", protectedOnes.Select(e => $"• {e.TargetDisplayName}  ({e.TargetKey})"));
            int answer = ReportDialog.Show(owner, "Icon Studio",
                $"{protectedOnes.Count} item(s) are protected and need administrator rights to restore:\n\n{list}\n\n" +
                "Restore them as administrator? Windows asks for permission once; the rest of EasyStart keeps running normally.",
                "Restore as administrator", "Skip them");
            if (answer == 0)
            {
                var elevated = Elevation.RunRestores(protectedOnes, service.Backups.BaseDataDirectory);
                outcomes = outcomes
                    .Select(o => elevated.TryGetValue(o.Entry.Id, out var r) ? o with { Result = r } : o)
                    .ToList();
                service.Backups.Load(); // the helper removed the entries it restored
            }
        }

        ReportDialog.Show(owner, "Icon Studio", Report(outcomes));
        return outcomes;
    }

    public static string Report(IReadOnlyList<RestoreOutcome> outcomes)
    {
        var ok = outcomes.Where(o => o.Result.Success).ToList();
        var failed = outcomes.Where(o => !o.Result.Success).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"Restored {ok.Count} of {outcomes.Count}.");
        if (ok.Count > 0)
        {
            sb.AppendLine().AppendLine("RESTORED");
            foreach (var o in ok) sb.AppendLine($"• {o.Entry.TargetDisplayName}  ({o.Entry.TargetKey})");
        }
        if (failed.Count > 0)
        {
            sb.AppendLine().AppendLine("NOT RESTORED (their backups are kept)");
            foreach (var o in failed) sb.AppendLine($"• {o.Entry.TargetDisplayName}  ({o.Entry.TargetKey})\n   {o.Result.Message}");
        }
        return sb.ToString().TrimEnd();
    }
}
