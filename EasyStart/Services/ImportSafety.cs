using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>
/// Settings import: drops pins, workspace items, pinned folders and aliases from the file that could start
/// something unexpected under a familiar name, or make Windows contact a network server (security review 4, 7).
/// Anything this PC already has is kept as it is. Changes the incoming config only.
/// </summary>
public static class ImportSafety
{
    private const string NotLocal = "not an installed app or a file on this PC outside Downloads/Temp";
    private const string Network = "network path";

    /// <summary>What was dropped (preview lines) and which top-level config keys changed.</summary>
    public sealed record Result(List<string> Lines, HashSet<string> ChangedKeys);

    public static Result DropUnsafe(AppConfig incoming, AppConfig current)
    {
        var curProfiles = (current.Profiles ?? new()).Where(p => p != null).ToList();
        var knownPins = (current.Pins ?? new()).Concat(curProfiles.SelectMany(p => p.Pins ?? new()))
            .Where(p => p != null).Select(PinKey).ToHashSet();
        var knownFolders = (current.PinnedFolders ?? new()).Concat(curProfiles.SelectMany(p => p.PinnedFolders ?? new()))
            .Where(f => f != null).Select(f => f.ToUpperInvariant()).ToHashSet();
        var knownItems = (current.Workspaces ?? new()).Where(w => w != null).SelectMany(w => w.Items ?? new())
            .Where(i => i != null).Select(ItemKey).ToHashSet();
        var knownAliases = (current.SearchAliases ?? new()).Where(a => a != null).Select(a => a.Key.ToUpperInvariant()).ToHashSet();

        var pins = new List<string>(); var folders = new List<string>(); var items = new List<string>(); var aliases = new List<string>();
        var keys = new HashSet<string>();

        if (DropPins(incoming.Pins)) keys.Add("pins");
        if (DropFolders(incoming.PinnedFolders)) keys.Add("pinnedFolders");
        foreach (var p in (incoming.Profiles ?? new()).Where(p => p != null))
            if (DropPins(p.Pins) | DropFolders(p.PinnedFolders)) keys.Add("profiles");

        foreach (var w in (incoming.Workspaces ?? new()).Where(w => w != null))
        {
            int before = w.Items?.Count ?? 0;
            w.Items?.RemoveAll(i =>
            {
                if (i == null || knownItems.Contains(ItemKey(i))) return false;
                string? why = i.Kind switch
                {
                    WorkspaceService.KindApp or WorkspaceService.KindFile => TargetProblem(i.Target),
                    WorkspaceService.KindFolder when ImportCheck.IsNetworkPath(i.Target) => Network,
                    _ => null, // web addresses are checked when the config is loaded
                };
                if (why != null) items.Add($"\"{w.Name}\": {Show(i.Target)} ({why})");
                return why != null;
            });
            if ((w.Items?.Count ?? 0) != before) keys.Add("workspaces");
        }

        int aliasCount = incoming.SearchAliases?.Count ?? 0;
        incoming.SearchAliases?.RemoveAll(a =>
        {
            if (a == null || knownAliases.Contains((a.Key ?? "").ToUpperInvariant())) return false;
            string key = a.Key ?? "";
            string? why = key.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? TargetProblem(key[5..]) : null;
            if (why != null) aliases.Add($"\"{a.Alias}\" → {Show(key[5..])} ({why})");
            return why != null;
        });
        if ((incoming.SearchAliases?.Count ?? 0) != aliasCount) keys.Add("searchAliases");

        var lines = new List<string>();
        Add("Pins", pins); Add("Workspace items", items); Add("Pinned folders", folders); Add("Search aliases", aliases);
        return new Result(lines, keys);

        void Add(string what, List<string> dropped)
        {
            if (dropped.Count == 0) return;
            lines.Add($"{what} skipped for safety ({dropped.Count}): " + string.Join("; ", dropped.Take(8)) + (dropped.Count > 8 ? "; …" : ""));
        }

        bool DropPins(List<PinEntry>? list)
        {
            int n = list?.RemoveAll(p =>
            {
                if (p == null || knownPins.Contains(PinKey(p))) return false;
                string? why = PinProblem(p);
                if (why != null) pins.Add($"\"{p.Name}\" → {Show(p.Target)} ({why})");
                return why != null;
            }) ?? 0;
            return n > 0;
        }

        bool DropFolders(List<string>? list)
        {
            int n = list?.RemoveAll(f =>
            {
                if (f == null || knownFolders.Contains(f.ToUpperInvariant()) || !ImportCheck.IsNetworkPath(f)) return false;
                folders.Add(Show(f));
                return true;
            }) ?? 0;
            return n > 0;
        }
    }

    private static string? PinProblem(PinEntry p) => p.Kind switch
    {
        PinLayout.Url => PinLayout.NormalizeUrl(p.Target) == null ? "not a web address" : null,
        PinLayout.Workspace => null, // the id of a workspace in the same file
        PinLayout.Folder => ImportCheck.IsNetworkPath(p.Target) ? Network : null,
        _ => TargetProblem(p.Target), // app, and unknown kinds (they become apps)
    };

    /// <summary>Null when <paramref name="target"/> is an installed app or a local file that is safe to start.</summary>
    public static string? TargetProblem(string? target)
    {
        string t = (target ?? "").Trim();
        const string apps = @"shell:AppsFolder\";
        if (t.StartsWith(apps, StringComparison.OrdinalIgnoreCase))
        {
            string id = t[apps.Length..];
            // A packaged app id has no slashes; anything else must be in this PC's app list.
            bool ok = id.Length > 0 && (id.IndexOfAny(new[] { '\\', '/' }) < 0
                || AppIndexService.Apps.Any(a => a.Target.Equals(t, StringComparison.OrdinalIgnoreCase)));
            return ok ? null : NotLocal;
        }
        if (ImportCheck.IsNetworkPath(t)) return Network;
        return ImportCheck.IsSafeLocalTarget(t) ? null : NotLocal;
    }

    private static string PinKey(PinEntry p) => $"{p.Kind ?? PinLayout.App}|{p.Target}".ToUpperInvariant();
    private static string ItemKey(WorkspaceItem i) => $"{i.Kind}|{i.Target}".ToUpperInvariant();
    private static string Show(string? s) { s ??= ""; return s.Length > 70 ? s[..70] + "…" : s; }
}
