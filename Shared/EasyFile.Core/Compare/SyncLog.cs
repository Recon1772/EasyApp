using System.Text;
using EasyFile.Core.Operations;

namespace EasyFile.Core.Compare;

/// <summary>Plain-text log of one sync (or dry run): what was planned, and what happened to each action.</summary>
public static class SyncLog
{
    public static string Describe(SyncAction a) => a.Kind switch
    {
        SyncActionKind.CopyLeftToRight => a.Overwrites ? "UPDATE  →" : "COPY    →",
        SyncActionKind.CopyRightToLeft => a.Overwrites ? "UPDATE  ←" : "COPY    ←",
        SyncActionKind.DeleteRight => "DELETE  right",
        SyncActionKind.DeleteLeft => "DELETE  left",
        _ => "CONFLICT",
    };

    /// <summary>
    /// Builds the log. <paramref name="errors"/> is null for a dry run (nothing was done); otherwise each
    /// ticked action is "ok" unless an error names its source or target.
    /// </summary>
    public static string Format(string left, string right, string mode, DateTime when, IReadOnlyList<SyncAction> actions,
        IReadOnlyList<JobError>? errors, bool cancelled = false)
    {
        bool dry = errors == null;
        var sb = new StringBuilder();
        sb.AppendLine($"EasyFile sync{(dry ? " (DRY RUN: nothing was changed)" : "")}");
        sb.AppendLine($"Date:  {when:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Left:  {left}");
        sb.AppendLine($"Right: {right}");
        sb.AppendLine($"Mode:  {mode}");
        int copies = actions.Count(a => a.Enabled && a.IsCopy && !a.Overwrites), updates = actions.Count(a => a.Enabled && a.IsCopy && a.Overwrites);
        int deletes = actions.Count(a => a.Enabled && a.IsDelete), skipped = actions.Count(a => !a.Enabled);
        sb.AppendLine($"Plan:  {copies} copy, {updates} update, {deletes} delete, {skipped} skipped");
        if (cancelled) sb.AppendLine("Result: CANCELLED part-way; actions without a result below may not have run.");
        sb.AppendLine("Updated and deleted files go to the Recycle Bin.");
        sb.AppendLine();
        foreach (var a in actions)
        {
            string result;
            if (!a.Enabled) result = a.Kind == SyncActionKind.Conflict ? "skipped (conflict: " + a.Reason + ")" : "skipped (unticked)";
            else if (dry) result = "would run";
            else
            {
                var err = errors!.FirstOrDefault(e => e.Path.Length > 0 && (Same(e.Path, a.Source) || Same(e.Path, a.Target)));
                result = err != null ? "ERROR: " + err.Message : cancelled ? "?" : "ok";
            }
            sb.AppendLine($"{Describe(a),-14} {a.RelativePath}{(a.IsDirectory ? "\\" : "")}  [{result}]");
        }
        if (errors != null)
            foreach (var e in errors.Where(e => e.Path.Length == 0)) sb.AppendLine("ERROR: " + e.Message);
        return sb.ToString();
    }

    private static bool Same(string a, string? b) => b != null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes the log as "sync-yyyyMMdd-HHmmss.txt" in <paramref name="folder"/> and returns its path.</summary>
    public static string Save(string folder, DateTime when, string text)
    {
        Directory.CreateDirectory(folder);
        string path = IO.PathParser.MakeUnique(folder, $"sync-{when:yyyyMMdd-HHmmss}{(text.Contains("DRY RUN") ? "-dry" : "")}.txt");
        // With a BOM, so Notepad and PowerShell 5.1 show the arrows correctly.
        File.WriteAllText(path, text, new UTF8Encoding(true));
        return path;
    }
}
