using System.Text.Json;
using System.Text.RegularExpressions;

namespace EasyApp.Plugins;

/// <summary>plugin.json, as written by the plugin's author (see PLUGINS.md). Field names are the public API: never rename one.</summary>
public sealed class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public int ApiVersion { get; set; }
    public PluginRun? Run { get; set; }
    /// <summary>"start" (EasyStart) and/or "files" (EasyFile). Missing = ["start"].</summary>
    public List<string>? Apps { get; set; }
    public PluginProvides? Provides { get; set; }
}

public sealed class PluginRun
{
    /// <summary>exe | powershell | python</summary>
    public string Type { get; set; } = "";
    /// <summary>File inside the plugin's folder, e.g. "colour.exe" or "main.ps1".</summary>
    public string Entry { get; set; } = "";
}

public sealed class PluginProvides
{
    public PluginSearchInfo? Search { get; set; }
    public List<PluginActionInfo>? Actions { get; set; }
    public PluginWidgetInfo? Widget { get; set; }
}

public sealed class PluginSearchInfo
{
    /// <summary>1 to 3 symbols; the plugin answers alone when the query starts with it. Null = no prefix.</summary>
    public string? Prefix { get; set; }
    /// <summary>Also asked on plain searches (without the prefix).</summary>
    public bool WithoutPrefix { get; set; }
    /// <summary>Optional regular expression: plain searches that don't match it never start the plugin.</summary>
    public string? Match { get; set; }
    /// <summary>Time limit per search, 100 to 3000 ms. 0 = the default.</summary>
    public int TimeoutMs { get; set; }
}

public sealed class PluginActionInfo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>"start" (command palette in EasyStart) or "files" (palette in EasyFile, gets the selected paths).</summary>
    public string App { get; set; } = PluginApps.Start;
}

public sealed class PluginWidgetInfo
{
    public string Title { get; set; } = "";
}

public static class PluginApps
{
    public const string Start = "start", Files = "files";
}

public enum PluginKind { Exe, PowerShell, Python }

/// <summary>A plugin folder as found on disk: its manifest, or why it can't be used.</summary>
public sealed class PluginInfo
{
    public required string Folder { get; init; }
    /// <summary>Shipped with the app (the plugins folder next to the exe): on by default and no first-run warning.</summary>
    public bool Bundled { get; init; }
    /// <summary>Null when <see cref="Problem"/> is set.</summary>
    public PluginManifest? Manifest { get; init; }
    public string? Problem { get; init; }
    public string EntryPath { get; init; } = "";
    public PluginKind Kind { get; init; }

    public string Id => Manifest?.Id ?? "folder:" + Path.GetFileName(Folder);
    public string Name => Manifest?.Name is { Length: > 0 } n ? n : Path.GetFileName(Folder);
    public bool IsBroken => Problem != null;
    public bool ForApp(string app) => Manifest?.Apps?.Contains(app) == true;

    public PluginSearchInfo? Search => Manifest?.Provides?.Search;
    public PluginWidgetInfo? Widget => Manifest?.Provides?.Widget;
    public IEnumerable<PluginActionInfo> ActionsFor(string app) => (Manifest?.Provides?.Actions ?? new()).Where(a => a.App == app);

    public int SearchTimeoutMs => Search is { TimeoutMs: > 0 } s ? s.TimeoutMs : PluginManifestLoader.DefaultSearchTimeoutMs;

    /// <summary>A PowerShell or Python script: run by the system's interpreter, with a stronger first-run warning.</summary>
    public bool IsScript => Kind is PluginKind.PowerShell or PluginKind.Python;
    public string KindText => Kind switch { PluginKind.PowerShell => "PowerShell script", PluginKind.Python => "Python script", _ => "Program" };

    /// <summary>What the plugin adds, in words for the plugin manager.</summary>
    public string ProvidesText
    {
        get
        {
            if (Manifest?.Provides is not { } p) return "";
            var parts = new List<string>();
            if (p.Search is { } s)
                parts.Add("Search results" + (s.Prefix is { Length: > 0 } pre ? $" (prefix {pre}" + (s.WithoutPrefix ? ", also plain searches)" : ")") : ""));
            int start = ActionsFor(PluginApps.Start).Count(), files = ActionsFor(PluginApps.Files).Count();
            if (start > 0) parts.Add($"{start} action{(start == 1 ? "" : "s")}");
            if (files > 0) parts.Add($"{files} Files action{(files == 1 ? "" : "s")}");
            if (p.Widget != null) parts.Add("a widget");
            return string.Join(", ", parts);
        }
    }
}

/// <summary>Reads and checks plugin.json. Anything wrong gives a <see cref="PluginInfo.Problem"/> instead of an exception.</summary>
public static class PluginManifestLoader
{
    public const string FileName = "plugin.json";
    public const int ApiVersion = 1;
    public const int DefaultSearchTimeoutMs = 1500, MaxSearchTimeoutMs = 3000, MinSearchTimeoutMs = 100;
    private const int MaxManifestBytes = 64 * 1024;

    private static readonly Regex IdRx = new("^[a-z0-9][a-z0-9-]{1,39}$", RegexOptions.CultureInvariant);
    private static readonly Regex ActionIdRx = new("^[a-z0-9][a-z0-9.-]{0,39}$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static PluginInfo Load(string folder, bool bundled)
    {
        folder = Path.GetFullPath(folder);
        PluginInfo Broken(string problem) => new() { Folder = folder, Bundled = bundled, Problem = problem };

        string file = Path.Combine(folder, FileName);
        PluginManifest? m;
        try
        {
            var fi = new FileInfo(file);
            if (!fi.Exists) return Broken($"No {FileName} in the folder.");
            if (fi.Length > MaxManifestBytes) return Broken($"{FileName} is larger than 64 KB.");
            m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(file), Json);
        }
        catch (JsonException ex) { return Broken($"{FileName} is not valid JSON: {ex.Message}"); }
        catch (Exception ex) { return Broken($"{FileName} can't be read: {ex.Message}"); }
        if (m == null) return Broken($"{FileName} is empty.");

        string? problem = Validate(m, folder, out string entry, out var kind);
        return problem != null
            ? Broken(problem)
            : new PluginInfo { Folder = folder, Bundled = bundled, Manifest = m, EntryPath = entry, Kind = kind };
    }

    /// <summary>Why the manifest can't be used, or null. Fills in defaults (apps, trimmed text) on success.</summary>
    public static string? Validate(PluginManifest m, string folder, out string entryPath, out PluginKind kind)
    {
        entryPath = "";
        kind = PluginKind.Exe;
        m.Id = (m.Id ?? "").Trim();
        m.Name = (m.Name ?? "").Trim();
        m.Version = (m.Version ?? "").Trim();
        m.Author = (m.Author ?? "").Trim();
        m.Description = (m.Description ?? "").Trim();

        if (m.ApiVersion != ApiVersion) return $"apiVersion must be {ApiVersion} (it is {m.ApiVersion}).";
        if (!IdRx.IsMatch(m.Id)) return "id must be 2 to 40 lowercase letters, digits or dashes.";
        if (m.Name.Length is 0 or > 60) return "name must be 1 to 60 characters.";
        if (m.Version.Length is 0 or > 30) return "version must be 1 to 30 characters.";
        if (m.Author.Length is 0 or > 60) return "author must be 1 to 60 characters.";
        if (m.Description.Length > 300) return "description must be at most 300 characters.";

        if (m.Run == null) return "run is missing.";
        switch ((m.Run.Type ?? "").Trim().ToLowerInvariant())
        {
            case "exe": kind = PluginKind.Exe; break;
            case "powershell": kind = PluginKind.PowerShell; break;
            case "python": kind = PluginKind.Python; break;
            default: return "run.type must be exe, powershell or python.";
        }
        string expected = kind switch { PluginKind.PowerShell => ".ps1", PluginKind.Python => ".py", _ => ".exe" };
        string entry = (m.Run.Entry ?? "").Trim();
        if (entry.Length == 0) return "run.entry is missing.";
        if (Path.IsPathRooted(entry)) return "run.entry must be a file inside the plugin's folder.";
        string full;
        try { full = Path.GetFullPath(Path.Combine(folder, entry)); }
        catch { return "run.entry is not a valid file name."; }
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "run.entry must be a file inside the plugin's folder.";
        if (!full.EndsWith(expected, StringComparison.OrdinalIgnoreCase)) return $"run.entry must be a {expected} file for run.type {m.Run.Type}.";
        if (!File.Exists(full)) return $"run.entry {entry} doesn't exist.";
        entryPath = full;

        m.Apps = (m.Apps is { Count: > 0 } apps ? apps : new List<string> { PluginApps.Start })
            .Select(a => (a ?? "").Trim().ToLowerInvariant()).Distinct().ToList();
        if (m.Apps.Any(a => a is not (PluginApps.Start or PluginApps.Files))) return "apps may only contain \"start\" and \"files\".";

        var p = m.Provides;
        if (p == null || (p.Search == null && (p.Actions == null || p.Actions.Count == 0) && p.Widget == null))
            return "provides must have search, actions or widget.";

        if (p.Search is { } s)
        {
            if (!m.Apps.Contains(PluginApps.Start)) return "search results need \"start\" in apps.";
            s.Prefix = string.IsNullOrEmpty(s.Prefix) ? null : s.Prefix;
            if (s.Prefix != null && PrefixProblem(s.Prefix) is { } pp) return "search.prefix: " + pp;
            if (s.Prefix == null && !s.WithoutPrefix) return "search needs a prefix, withoutPrefix: true, or both.";
            if (s.TimeoutMs != 0 && s.TimeoutMs is < MinSearchTimeoutMs or > MaxSearchTimeoutMs)
                return $"search.timeoutMs must be {MinSearchTimeoutMs} to {MaxSearchTimeoutMs}.";
            if (!string.IsNullOrEmpty(s.Match))
            {
                try { _ = new Regex(s.Match, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
                catch (ArgumentException) { return "search.match is not a valid regular expression."; }
            }
        }

        if (p.Actions is { } actions)
        {
            var seen = new HashSet<string>();
            foreach (var a in actions)
            {
                if (a == null) return "actions has an empty entry.";
                a.Id = (a.Id ?? "").Trim();
                a.Title = (a.Title ?? "").Trim();
                a.App = string.IsNullOrWhiteSpace(a.App) ? PluginApps.Start : a.App.Trim().ToLowerInvariant();
                if (!ActionIdRx.IsMatch(a.Id)) return $"action id \"{a.Id}\" must be 1 to 40 lowercase letters, digits, dots or dashes.";
                if (a.Title.Length is 0 or > 80) return $"action {a.Id}: title must be 1 to 80 characters.";
                if (a.App is not (PluginApps.Start or PluginApps.Files)) return $"action {a.Id}: app must be start or files.";
                if (!m.Apps.Contains(a.App)) return $"action {a.Id}: \"{a.App}\" is not in apps.";
                if (!seen.Add(a.App + "/" + a.Id)) return $"action {a.Id} is listed twice.";
            }
        }

        if (p.Widget is { } w)
        {
            if (!m.Apps.Contains(PluginApps.Start)) return "a widget needs \"start\" in apps.";
            w.Title = (w.Title ?? "").Trim();
            if (w.Title.Length is 0 or > 40) return "widget.title must be 1 to 40 characters.";
        }
        return null;
    }

    /// <summary>Same rule as the built-in search prefixes: 1 to 3 symbols, so a prefix never eats a normal search.</summary>
    public static string? PrefixProblem(string prefix)
    {
        if (prefix.Length is < 1 or > 3) return "use 1 to 3 symbols.";
        if (prefix.Any(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c))) return "use symbols only, no letters, digits or spaces.";
        return null;
    }
}
