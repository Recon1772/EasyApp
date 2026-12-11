using System.Globalization;
using System.Text.RegularExpressions;
using EasyFile.Core.IO;

namespace EasyFile.Core.Search;

/// <summary>
/// The quick filter / search language: plain words match the name, plus optional filters such as
/// <c>type:video size:&gt;1GB modified:thisweek ext:pdf</c>. Used to filter a folder as you type and,
/// on Enter, to search its subfolders.
/// </summary>
public sealed class FileQuery
{
    public List<string> NameWords { get; } = new();
    public List<Regex> NamePatterns { get; } = new();
    private readonly List<string> _patternText = new();
    public HashSet<FileCategory> Types { get; } = new();
    public HashSet<string> Extensions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public long? MinSize { get; private set; }
    public long? MaxSize { get; private set; }
    public DateTime? After { get; private set; }
    public DateTime? Before { get; private set; }
    /// <summary>Plain words for the date filter, e.g. "this week".</summary>
    public string? DateText { get; private set; }
    /// <summary>Parts that could not be understood; they are ignored and shown to the user.</summary>
    public List<string> Problems { get; } = new();

    public bool IsEmpty => NameWords.Count == 0 && NamePatterns.Count == 0 && Types.Count == 0 && Extensions.Count == 0
                           && MinSize == null && MaxSize == null && After == null && Before == null;

    private static readonly Dictionary<string, FileCategory> TypeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image"] = FileCategory.Image, ["images"] = FileCategory.Image, ["picture"] = FileCategory.Image, ["pictures"] = FileCategory.Image, ["photo"] = FileCategory.Image, ["photos"] = FileCategory.Image,
        ["video"] = FileCategory.Video, ["videos"] = FileCategory.Video, ["movie"] = FileCategory.Video, ["movies"] = FileCategory.Video,
        ["audio"] = FileCategory.Audio, ["music"] = FileCategory.Audio, ["sound"] = FileCategory.Audio,
        ["document"] = FileCategory.Document, ["documents"] = FileCategory.Document, ["doc"] = FileCategory.Document, ["docs"] = FileCategory.Document, ["text"] = FileCategory.Document,
        ["code"] = FileCategory.Code, ["source"] = FileCategory.Code,
        ["archive"] = FileCategory.Archive, ["archives"] = FileCategory.Archive, ["zip"] = FileCategory.Archive,
        ["exe"] = FileCategory.Executable, ["app"] = FileCategory.Executable, ["apps"] = FileCategory.Executable, ["program"] = FileCategory.Executable, ["programs"] = FileCategory.Executable,
        ["folder"] = FileCategory.Folder, ["folders"] = FileCategory.Folder, ["dir"] = FileCategory.Folder,
    };

    private static readonly Dictionary<FileCategory, string> TypePlural = new()
    {
        [FileCategory.Image] = "images", [FileCategory.Video] = "videos", [FileCategory.Audio] = "audio files",
        [FileCategory.Document] = "documents", [FileCategory.Code] = "code files", [FileCategory.Archive] = "archives",
        [FileCategory.Executable] = "programs", [FileCategory.Folder] = "folders",
    };

    public static FileQuery Parse(string? text) => Parse(text, DateTime.Now);

    public static FileQuery Parse(string? text, DateTime now)
    {
        var q = new FileQuery();
        foreach (Match m in Regex.Matches(text ?? "", "\"([^\"]*)\"?|(\\S+)"))
        {
            if (m.Groups[1].Success) { if (m.Groups[1].Value.Trim().Length > 0) q.NameWords.Add(m.Groups[1].Value.Trim()); continue; }
            string tok = m.Groups[2].Value;
            int colon = tok.IndexOf(':');
            // "C:" style drive letters and words without a key are name words.
            if (colon <= 1 || colon == tok.Length - 1) { q.AddName(tok); continue; }
            string key = tok[..colon].ToLowerInvariant(), val = tok[(colon + 1)..];
            switch (key)
            {
                case "type": case "kind": q.ParseTypes(val); break;
                case "ext": q.ParseExtensions(val); break;
                case "size": q.ParseSize(val); break;
                case "modified": case "date": case "changed": q.ParseDate(val, now); break;
                case "name": q.AddName(val); break;
                default: q.Problems.Add(tok); break;
            }
        }
        return q;
    }

    private void AddName(string word)
    {
        if (word.IndexOfAny(new[] { '*', '?' }) >= 0) { NamePatterns.Add(Wildcard.ToRegex(word)); _patternText.Add(word); }
        else NameWords.Add(word);
    }

    private void ParseTypes(string val)
    {
        foreach (var t in val.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (TypeNames.TryGetValue(t, out var c)) Types.Add(c); else Problems.Add("type:" + t);
    }

    private void ParseExtensions(string val)
    {
        foreach (var e in val.Split(',', StringSplitOptions.RemoveEmptyEntries)) Extensions.Add("." + e.TrimStart('.', '*'));
    }

    private void ParseSize(string val)
    {
        try
        {
            int range = val.IndexOf("..", StringComparison.Ordinal);
            if (range >= 0)
            {
                MinSize = Bytes(val[..range]);
                MaxSize = Bytes(val[(range + 2)..]);
            }
            else if (val.StartsWith(">=")) MinSize = Bytes(val[2..]);
            else if (val.StartsWith("<=")) MaxSize = Bytes(val[2..]);
            else if (val.StartsWith('>')) MinSize = Bytes(val[1..]) + 1;
            else if (val.StartsWith('<')) MaxSize = Bytes(val[1..]) - 1;
            else { long b = Bytes(val); MinSize = b; MaxSize = b; }
        }
        catch (FormatException) { Problems.Add("size:" + val); }
    }

    /// <summary>"500KB", "1.5gb", "2M", "100" (bytes). Units are 1024-based, like the rest of the app.</summary>
    public static long Bytes(string s)
    {
        var m = Regex.Match(s.Trim().ToUpperInvariant(), @"^(\d+(?:\.\d+)?)(B|K|KB|M|MB|G|GB|T|TB)?$");
        if (!m.Success) throw new FormatException(s);
        double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        string u = m.Groups[2].Value;
        double mult = u.StartsWith('K') ? 1024 : u.StartsWith('M') ? 1024 * 1024 : u.StartsWith('G') ? 1024d * 1024 * 1024 : u.StartsWith('T') ? 1024d * 1024 * 1024 * 1024 : 1;
        return (long)(v * mult);
    }

    private void ParseDate(string val, DateTime now)
    {
        DateTime today = now.Date;
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        DateTime weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)firstDay + 7) % 7));
        string v = val.ToLowerInvariant();
        switch (v)
        {
            case "today": After = today; DateText = "today"; return;
            case "yesterday": After = today.AddDays(-1); Before = today; DateText = "yesterday"; return;
            case "thisweek": After = weekStart; DateText = "this week"; return;
            case "lastweek": After = weekStart.AddDays(-7); Before = weekStart; DateText = "last week"; return;
            case "thismonth": After = new DateTime(today.Year, today.Month, 1); DateText = "this month"; return;
            case "lastmonth": After = new DateTime(today.Year, today.Month, 1).AddMonths(-1); Before = new DateTime(today.Year, today.Month, 1); DateText = "last month"; return;
            case "thisyear": After = new DateTime(today.Year, 1, 1); DateText = "this year"; return;
            case "lastyear": After = new DateTime(today.Year - 1, 1, 1); Before = new DateTime(today.Year, 1, 1); DateText = "last year"; return;
        }
        var rel = Regex.Match(v, @"^(\d+)(d|w|m|y)$");
        if (rel.Success)
        {
            int n = int.Parse(rel.Groups[1].Value, CultureInfo.InvariantCulture);
            (After, DateText) = rel.Groups[2].Value switch
            {
                "d" => (today.AddDays(-n + 1), n == 1 ? "today" : $"in the last {n} days"),
                "w" => (today.AddDays(-7 * n), $"in the last {n} week{(n == 1 ? "" : "s")}"),
                "m" => (today.AddMonths(-n), $"in the last {n} month{(n == 1 ? "" : "s")}"),
                _ => (today.AddYears(-n), $"in the last {n} year{(n == 1 ? "" : "s")}"),
            };
            return;
        }
        string op = v.StartsWith('>') ? ">" : v.StartsWith('<') ? "<" : "";
        if (DateTime.TryParseExact(v[op.Length..], new[] { "yyyy-MM-dd", "yyyy-MM", "yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
        {
            string shown = v[op.Length..];
            DateTime end = shown.Length == 4 ? d.AddYears(1) : shown.Length == 7 ? d.AddMonths(1) : d.AddDays(1);
            if (op == ">") { After = end; DateText = "after " + shown; }
            else if (op == "<") { Before = d; DateText = "before " + shown; }
            else { After = d; Before = end; DateText = "on " + shown; }
            return;
        }
        Problems.Add("modified:" + val);
    }

    /// <summary>True when the entry passes every filter. Size filters never match folders.</summary>
    public bool Matches(string name, bool isDirectory, long size, DateTime modified)
    {
        foreach (var w in NameWords) if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0) return false;
        foreach (var p in NamePatterns) if (!p.IsMatch(name)) return false;
        if (Types.Count > 0 && !Types.Contains(FileTypes.Classify(name, isDirectory))) return false;
        if (Extensions.Count > 0 && (isDirectory || !Extensions.Contains(Path.GetExtension(name)))) return false;
        if (MinSize != null || MaxSize != null)
        {
            if (isDirectory || size < 0) return false;
            if (MinSize is long min && size < min) return false;
            if (MaxSize is long max && size > max) return false;
        }
        if (After is DateTime a && modified < a) return false;
        if (Before is DateTime b && modified >= b) return false;
        return true;
    }

    /// <summary>What the filter means, in plain words: "Videos larger than 1 GB, changed this week, name contains "trip"".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        string what = Types.Count > 0 ? string.Join(" or ", Types.Select(t => TypePlural.GetValueOrDefault(t, t.ToString().ToLowerInvariant())))
                    : Extensions.Count > 0 ? string.Join(" or ", Extensions.Select(e => e.ToUpperInvariant().TrimStart('.'))) + " files"
                    : MinSize != null || MaxSize != null ? "files" : "items";
        if (Types.Count > 0 && Extensions.Count > 0) what += " (" + string.Join(", ", Extensions) + ")";
        string size = (MinSize, MaxSize) switch
        {
            (long a, long b) when a == b => $" of exactly {Format.Size(a)}",
            (long a, long b) => $" between {Format.Size(a)} and {Format.Size(b)}",
            (long a, null) => $" larger than {Format.Size(Math.Max(0, a - 1))}",
            (null, long b) => $" smaller than {Format.Size(b + 1)}",
            _ => "",
        };
        parts.Add(char.ToUpperInvariant(what[0]) + what[1..] + size);
        if (DateText != null) parts.Add("changed " + DateText);
        var names = NameWords.Select(w => $"\"{w}\"").ToList();
        if (names.Count > 0) parts.Add("name contains " + string.Join(" and ", names));
        if (_patternText.Count > 0) parts.Add("name matches " + string.Join(" and ", _patternText));
        string text = string.Join(", ", parts);
        if (Problems.Count > 0) text += $". Not understood (ignored): {string.Join(" ", Problems)}";
        return text;
    }
}
