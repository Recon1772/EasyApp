using System.Text.Json;
using System.Text.Json.Nodes;
using EasyApp.Common;

namespace EasyFile.Services;

/// <summary>
/// Settings import (Files' own and EasyStart's backup): drops network paths this PC doesn't already have, since
/// opening one makes Windows send the sign-in hash to that server, and never lets a connection from the file arrive
/// with a trusted server key or with the Id of a saved password (security review 6, 7). Changes the incoming config only.
/// </summary>
public static class FilesImportSafety
{
    /// <summary>Cleans <paramref name="incoming"/> against this PC's <paramref name="current"/>; returns preview lines.</summary>
    public static List<string> Clean(AppConfig incoming, AppConfig current)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Know(string? p) { if (!string.IsNullOrWhiteSpace(p)) known.Add(p.Trim()); }
        Know(current.LeftStartFolder); Know(current.RightStartFolder);
        foreach (var p in current.Bookmarks ?? new()) Know(p);
        foreach (var p in current.NetworkLocations ?? new()) Know(p);
        foreach (var s in (current.SyncPairs ?? new()).Where(s => s != null)) { Know(s.Left); Know(s.Right); }
        foreach (var r in (current.RemoteConnections ?? new()).Where(r => r != null)) Know(r.KeyFile);
        foreach (var w in (current.Workspaces ?? new()).Where(w => w != null))
            foreach (var t in (w.Panes ?? new()).Where(p => p != null).SelectMany(p => p.Tabs ?? new())) Know(t);
        foreach (var s in (current.SavedSearches ?? new()).Where(s => s != null)) Know(s.Root);

        var skipped = new List<string>();
        bool Drop(string? p)
        {
            if (string.IsNullOrWhiteSpace(p) || !ImportCheck.IsNetworkPath(p) || known.Contains(p.Trim())) return false;
            skipped.Add(p.Length > 60 ? p[..60] + "…" : p);
            return true;
        }

        if (Drop(incoming.LeftStartFolder)) incoming.LeftStartFolder = "";
        if (Drop(incoming.RightStartFolder)) incoming.RightStartFolder = "";
        incoming.Bookmarks?.RemoveAll(Drop);
        incoming.NetworkLocations?.RemoveAll(Drop);
        incoming.SyncPairs?.RemoveAll(s => s != null && (Drop(s.Left) | Drop(s.Right)));
        incoming.SavedSearches?.RemoveAll(s => s != null && Drop(s.Root));
        foreach (var w in (incoming.Workspaces ?? new()).Where(w => w != null))
            foreach (var pane in (w.Panes ?? new()).Where(p => p != null)) pane.Tabs?.RemoveAll(Drop);

        var lines = new List<string>();
        var untrusted = new List<string>();
        foreach (var c in (incoming.RemoteConnections ?? new()).Where(c => c != null))
        {
            if (Drop(c.KeyFile)) c.KeyFile = "";
            var mine = (current.RemoteConnections ?? new()).FirstOrDefault(x => x != null && x.Id == c.Id);
            bool sameServer = mine != null && mine.Protocol == c.Protocol && mine.Port == c.Port
                && string.Equals(mine.Host?.Trim(), c.Host?.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(mine.User?.Trim(), c.User?.Trim(), StringComparison.Ordinal);
            if (sameServer)
            {
                // Keep what this PC trusts, never what the file says.
                c.HostKey = mine!.HostKey; c.TrustedCert = mine.TrustedCert;
                continue;
            }
            // A new Id: a password saved for another connection is never sent to this server.
            c.Id = Guid.NewGuid().ToString("N");
            if (!string.IsNullOrEmpty(c.HostKey) || !string.IsNullOrEmpty(c.TrustedCert)) untrusted.Add($"\"{c.Name}\" ({c.Host})");
            c.HostKey = ""; c.TrustedCert = "";
        }
        if (untrusted.Count > 0)
            lines.Add("Connections: the server key from the file is not trusted for " + string.Join(", ", untrusted) + "; you'll be asked to check it on first connect");
        if (skipped.Count > 0)
            lines.Insert(0, $"Network paths skipped for safety ({skipped.Count}): " + string.Join("; ", skipped.Take(8)) + (skipped.Count > 8 ? "; …" : ""));
        return lines;
    }

    /// <summary>
    /// The same for Files' config.json as JSON (EasyStart's backup). Returns a cleaned copy in which only the
    /// fields this touches are rewritten, so everything else round-trips untouched.
    /// </summary>
    public static JsonObject CleanJson(JsonObject incoming, JsonObject? current, List<string> lines)
    {
        AppConfig Read(JsonObject o)
        {
            try { return o.Deserialize<AppConfig>(ConfigService.Json) ?? new AppConfig(); }
            catch (JsonException ex) { throw new InvalidDataException("EasyFile's settings in the backup don't fit this version: " + ex.Message); }
        }
        var cfg = Read(incoming);
        var before = JsonSerializer.SerializeToNode(cfg, ConfigService.Json) as JsonObject ?? new JsonObject();
        lines.AddRange(Clean(cfg, current != null ? Read(current) : new AppConfig()));
        var after = JsonSerializer.SerializeToNode(cfg, ConfigService.Json) as JsonObject ?? new JsonObject();

        var copy = (JsonObject)incoming.DeepClone();
        foreach (var (key, value) in after)
            if (copy.ContainsKey(key) && !JsonNode.DeepEquals(before[key], value)) copy[key] = value?.DeepClone();
        return copy;
    }
}
