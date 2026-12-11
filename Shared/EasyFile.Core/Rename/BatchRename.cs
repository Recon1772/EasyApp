using System.Globalization;
using System.Text.RegularExpressions;
using EasyFile.Core.IO;

namespace EasyFile.Core.Rename;

public enum CaseMode { None, Lower, Upper, Title, Sentence }

public sealed class RenameOptions
{
    /// <summary>
    /// Name template. Tokens: {name} original name without extension, {ext} extension without dot,
    /// {n} counter, {n:000} zero-padded counter, {date} / {date:yyyyMMdd} modified date,
    /// {cdate:...} created date, {today:...} today, {parent} containing folder name.
    /// </summary>
    public string Template { get; set; } = "{name}";
    public string Find { get; set; } = "";
    public string Replace { get; set; } = "";
    public bool UseRegex { get; set; }
    public bool MatchCase { get; set; }
    /// <summary>When true, find/replace and case changes also apply to the extension.</summary>
    public bool IncludeExtension { get; set; }
    public CaseMode Case { get; set; } = CaseMode.None;
    /// <summary>null keeps the extension; "" removes it; "jpg" or ".jpg" replaces it.</summary>
    public string? NewExtension { get; set; }
    public int NumberStart { get; set; } = 1;
    public int NumberStep { get; set; } = 1;
}

public sealed record RenameInput(string FullPath, bool IsDirectory, DateTime Modified, DateTime Created)
{
    public static RenameInput FromPath(string path)
    {
        bool dir = Directory.Exists(path);
        FileSystemInfo fi = dir ? new DirectoryInfo(path) : new FileInfo(path);
        return new RenameInput(path, dir, fi.Exists ? fi.LastWriteTime : DateTime.Now, fi.Exists ? fi.CreationTime : DateTime.Now);
    }
}

public sealed record RenamePreview(string FullPath, string OldName, string NewName, string? Error)
{
    public bool Changed => !string.Equals(OldName, NewName, StringComparison.Ordinal);
    public string NewPath => Path.Combine(Path.GetDirectoryName(FullPath) ?? "", NewName);
    public bool Ok => Error == null;
}

public static class BatchRename
{
    private static readonly Regex Token = new(@"\{(name|ext|n|date|cdate|today|parent)(?::([^}]*))?\}", RegexOptions.IgnoreCase);

    /// <summary>Computes every new name without touching the disk (except to check for existing names).</summary>
    public static IReadOnlyList<RenamePreview> Preview(IReadOnlyList<RenameInput> items, RenameOptions o, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        Regex? find = null;
        string? regexError = null;
        if (o.Find.Length > 0)
        {
            try
            {
                find = new Regex(o.UseRegex ? o.Find : Regex.Escape(o.Find),
                    (o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException ex) { regexError = "Invalid regular expression: " + ex.Message; }
        }

        var names = new List<string>(items.Count);
        int counter = o.NumberStart;
        foreach (var item in items)
        {
            string oldName = Path.GetFileName(item.FullPath.TrimEnd('\\'));
            string stem = item.IsDirectory ? oldName : Path.GetFileNameWithoutExtension(oldName);
            string ext = item.IsDirectory ? "" : Path.GetExtension(oldName); // includes dot
            int n = counter;
            counter += o.NumberStep;

            string template = string.IsNullOrEmpty(o.Template) ? "{name}" : o.Template;
            string newStem = Token.Replace(template, m =>
            {
                string fmt = m.Groups[2].Success ? m.Groups[2].Value : "";
                return m.Groups[1].Value.ToLowerInvariant() switch
                {
                    "name" => stem,
                    "ext" => ext.TrimStart('.'),
                    "n" => fmt.Length > 0 && fmt.All(c => c == '0') ? n.ToString(new string('0', fmt.Length), CultureInfo.InvariantCulture) : n.ToString(CultureInfo.InvariantCulture),
                    "date" => item.Modified.ToString(fmt.Length > 0 ? fmt : "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "cdate" => item.Created.ToString(fmt.Length > 0 ? fmt : "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "today" => DateTime.Now.ToString(fmt.Length > 0 ? fmt : "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "parent" => Path.GetFileName(Path.GetDirectoryName(item.FullPath.TrimEnd('\\')) ?? ""),
                    _ => m.Value,
                };
            });

            // "work" is the part find/replace and case changes act on.
            string work = o.IncludeExtension ? newStem + ext : newStem;
            if (find != null)
            {
                try { work = find.Replace(work, o.UseRegex ? o.Replace : o.Replace.Replace("$", "$$")); }
                catch (RegexMatchTimeoutException) { }
            }
            work = ApplyCase(work, o.Case);

            string finalName;
            if (o.NewExtension != null && !item.IsDirectory)
            {
                string baseName = o.IncludeExtension ? StripExt(work) : work;
                string ne = o.NewExtension.Trim().TrimStart('.');
                finalName = ne.Length == 0 ? baseName : baseName + "." + ne;
            }
            else
            {
                finalName = o.IncludeExtension ? work : work + ext;
            }
            names.Add(finalName.Trim());
        }

        // Validate: bad names, duplicates inside the batch, clashes with files that are not being renamed.
        var sources = new HashSet<string>(items.Select(i => Norm(i.FullPath)), StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<RenamePreview>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            string dir = Path.GetDirectoryName(items[i].FullPath.TrimEnd('\\')) ?? "";
            string oldName = Path.GetFileName(items[i].FullPath.TrimEnd('\\'));
            string newName = names[i];
            string? error = regexError;
            string target = Path.Combine(dir, newName);
            if (error == null && !PathParser.IsValidFileName(newName, out var why)) error = why;
            if (error == null)
            {
                if (seen.TryGetValue(target, out int other)) error = $"Same new name as item {other + 1}.";
                else seen[target] = i;
            }
            if (error == null && !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase) &&
                !sources.Contains(Norm(target)) && exists(target))
                error = "An item with this name already exists.";
            result.Add(new RenamePreview(items[i].FullPath, oldName, newName, error));
        }
        return result;
    }

    private static string Norm(string p) => p.TrimEnd('\\');

    private static string StripExt(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    public static string ApplyCase(string s, CaseMode mode) => mode switch
    {
        CaseMode.Lower => s.ToLowerInvariant(),
        CaseMode.Upper => s.ToUpperInvariant(),
        CaseMode.Title => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant()),
        CaseMode.Sentence => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant(),
        _ => s,
    };

    /// <summary>
    /// Builds the ordered list of moves. Swaps (a->b, b->a), chains and case-only changes go through
    /// temporary names so no step ever collides with another item of the same batch.
    /// </summary>
    public static IReadOnlyList<(string From, string To)> PlanMoves(IReadOnlyList<RenamePreview> previews)
    {
        var changes = previews.Where(p => p.Ok && p.Changed).ToList();
        var sources = new HashSet<string>(changes.Select(c => c.FullPath.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
        bool needsTemp = changes.Any(c => sources.Contains(c.NewPath) ||
                                          string.Equals(c.OldName, c.NewName, StringComparison.OrdinalIgnoreCase));
        var steps = new List<(string, string)>();
        if (!needsTemp)
        {
            foreach (var c in changes) steps.Add((c.FullPath, c.NewPath));
            return steps;
        }
        var temps = new List<(string Temp, string Final)>();
        foreach (var c in changes)
        {
            string temp = Path.Combine(Path.GetDirectoryName(c.FullPath.TrimEnd('\\')) ?? "", $"~nf-{Guid.NewGuid():N}.tmp");
            steps.Add((c.FullPath, temp));
            temps.Add((temp, c.NewPath));
        }
        foreach (var t in temps) steps.Add((t.Temp, t.Final));
        return steps;
    }

    /// <summary>
    /// Executes the plan. On the first failure every completed step is rolled back, so a batch
    /// either fully applies or leaves the folder as it was. Returns the final (from, to) pairs.
    /// </summary>
    /// <param name="journal">Write a rename journal (default: only on the real file system).</param>
    public static IReadOnlyList<(string From, string To)> Apply(IReadOnlyList<RenamePreview> previews, IFileSystem? fs = null, bool? journal = null)
    {
        fs ??= RealFileSystem.Instance;
        var steps = PlanMoves(previews);
        // Item of each step: a temp plan is n moves old → temp, then n moves temp → new; otherwise one move per item.
        int n = previews.Count(p => p.Ok && p.Changed);
        bool viaTemp = steps.Count > n;
        int ItemOf(int step) => viaTemp && step >= n ? step - n : step;
        var at = new string[n];
        for (int i = 0; i < n; i++) at[i] = steps[i].From;

        RenameJournal? log = null;
        if (steps.Count > 0 && (journal ?? fs is RealFileSystem))
        {
            var items = Enumerable.Range(0, n).Select(i => viaTemp
                ? new RenameJournalItem(steps[i].From, steps[i].To, steps[n + i].To)
                : new RenameJournalItem(steps[i].From, null, steps[i].To)).ToList();
            try { log = RenameJournal.Begin(items); }
            catch (Exception ex) { CoreLog.Error("Could not write the rename journal; renaming without it", ex); }
        }
        var done = new List<int>();
        try
        {
            for (int s = 0; s < steps.Count; s++)
            {
                if (viaTemp && s == n) log?.MarkPhase2();
                fs.Move(steps[s].From, steps[s].To);
                at[ItemOf(s)] = steps[s].To;
                done.Add(s);
            }
        }
        catch (Exception failure)
        {
            bool allBack = true;
            for (int i = done.Count - 1; i >= 0; i--)
            {
                var (from, to) = steps[done[i]];
                try { fs.Move(to, from); at[ItemOf(done[i])] = from; }
                catch (Exception ex) { allBack = false; CoreLog.Error("Rename rollback step failed", ex); }
            }
            if (allBack) { log?.Complete(); throw; }
            for (int i = 0; i < n; i++)
                if (!string.Equals(at[i], steps[i].From, StringComparison.Ordinal))
                    CoreLog.Info($"Rename not rolled back: \"{steps[i].From}\" is now \"{at[i]}\"");
            if (log == null) throw;
            try { log.RecordPositions(at); } catch (Exception ex) { CoreLog.Error("Could not update the rename journal", ex); }
            log.Dispose();
            throw new RenameIncompleteException(
                ErrorText.Friendly(failure) + " Some items could not be put back. Files will offer to finish or undo this rename the next time it starts.", failure);
        }
        log?.Complete();
        return previews.Where(p => p.Ok && p.Changed).Select(p => (p.FullPath, p.NewPath)).ToList();
    }
}
