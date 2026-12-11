using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyStart.Services;

public sealed class BackupClip
{
    public string Text { get; set; } = "";
    public DateTime Copied { get; set; }
    /// <summary>Text-expansion code; null when none (and in backups made before v2.7.0).</summary>
    public string? Code { get; set; }
}

/// <summary>
/// One ".easybackup" file: EasyStart's config.json (pins, theme, accent, shortcuts and the
/// rest), notes, optional pinned clipboard snippets and EasyFile's config.json. Local files only.
/// </summary>
public sealed class BackupFile
{
    public string Format { get; set; } = BackupService.FormatId;
    public int Version { get; set; } = BackupService.CurrentVersion;
    public DateTime Created { get; set; }
    public string AppVersion { get; set; } = "";
    /// <summary>EasyStart's config.json as JSON, so settings added later round-trip untouched.</summary>
    /// <remarks>Saved under its name from before the rename, so old and new backups read the same.</remarks>
    [System.Text.Json.Serialization.JsonPropertyName("nothingStart")]
    public JsonObject? EasyStart { get; set; }
    public string? Notes { get; set; }
    /// <summary>Null when the user chose not to include them (they are stored readable, not encrypted).</summary>
    public List<BackupClip>? PinnedClips { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("nothingFiles")]
    public JsonObject? EasyFile { get; set; }
}

/// <summary>Builds, reads, compares and applies settings backups. Everything but <see cref="Apply"/> is side-effect free.</summary>
public static class BackupService
{
    public const string FormatId = "nothing-settings-backup";
    /// <summary>Bump when the format changes, and teach <see cref="Migrate"/> to upgrade the older one.</summary>
    public const int CurrentVersion = 1;
    public const string Extension = ".easybackup";
    /// <summary>Backups made before the rename (NothingStart); same content, still imported.</summary>
    public const string OldExtension = ".nothingbackup";

    public static string FilesConfigPath => Path.Combine(EasyApp.Common.AppPaths.Roaming("EasyFile"), "config.json");

    public static string BackupDir => Path.Combine(ConfigService.DataDir, "backups");

    /// <summary>
    /// Settings an import never changes: machine-specific ones (they need Task Scheduler / admin to take effect) and
    /// text expansion on/off + its "Never expand in" list, so a file can't switch it on or un-exclude password managers.
    /// </summary>
    public static readonly string[] KeptOnImport = { "startAtLogin", "textExpansion", "textExpansionExcludedApps" };

    // ---- build / read ----------------------------------------------------------------------

    public static BackupFile Build(AppConfig start, string? notes, IEnumerable<ClipEntry>? pinnedClips, JsonObject? files, string appVersion, DateTime now)
    {
        // Profiles travel inside the config; bring the active one up to date with the live fields first.
        if (start.Profiles.Count > 0) ProfileService.CaptureActive(start);
        return Make(start, notes, pinnedClips, files, appVersion, now);
    }

    private static BackupFile Make(AppConfig start, string? notes, IEnumerable<ClipEntry>? pinnedClips, JsonObject? files, string appVersion, DateTime now) => new()
    {
        Created = now,
        AppVersion = appVersion,
        EasyStart = JsonSerializer.SerializeToNode(start, ConfigService.Json) as JsonObject,
        Notes = notes,
        PinnedClips = pinnedClips?.Where(c => c.Pinned).Select(c => new BackupClip { Text = c.Text, Copied = c.Copied, Code = c.Code }).ToList(),
        EasyFile = files,
    };

    public static string Serialize(BackupFile b) => JsonSerializer.Serialize(b, ConfigService.Json);

    /// <summary>
    /// Reads a backup, upgrading older versions. Also accepts a plain config.json from either app
    /// (what EasyFile's old Export wrote) as "version 0". Throws <see cref="InvalidDataException"/>
    /// with a message for the user when the file can't be used.
    /// </summary>
    public static BackupFile Parse(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("The file is not a settings backup."); }
        catch (JsonException) { throw new InvalidDataException("The file is not valid JSON, so it is not a settings backup."); }

        if (root["format"]?.GetValue<string>() != FormatId)
            return FromPlainConfig(root);

        int version = root["version"] is JsonValue v && v.TryGetValue(out int n) ? n : -1;
        if (version > CurrentVersion)
            throw new InvalidDataException($"This backup was made by a newer EasyStart (format {version}). Update EasyStart, then import it.");
        if (version < 1)
            throw new InvalidDataException("This backup has no valid format version.");
        Migrate(root, version);

        var b = root.Deserialize<BackupFile>(ConfigService.Json) ?? throw new InvalidDataException("The backup is empty.");
        if (b.EasyStart == null && b.EasyFile == null && b.Notes == null && b.PinnedClips == null)
            throw new InvalidDataException("The backup contains no settings.");
        if (b.EasyStart != null) ReadStartConfig(b.EasyStart); // throws if it doesn't fit
        return b;
    }

    /// <summary>Upgrades an older backup in place to <see cref="CurrentVersion"/>. Version 1 is the first, so nothing to do yet.</summary>
    private static void Migrate(JsonObject root, int version)
    {
        // Example for a future version 2: if (version < 2) { rename or move fields in root; }
        root["version"] = CurrentVersion;
    }

    private static BackupFile FromPlainConfig(JsonObject root)
    {
        // EasyFile's Export (2.12.0+): {"format":"NothingFiles.settings","version":1,"settings":{…}}.
        if (root["format"] is JsonValue fv && fv.TryGetValue(out string? format) && format == "NothingFiles.settings")
        {
            int version = root["version"] is JsonValue v && v.TryGetValue(out int n) ? n : -1;
            if (version > 1) throw new InvalidDataException("This file was exported by a newer EasyFile. Update EasyStart, then import it.");
            root = root["settings"] as JsonObject ?? throw new InvalidDataException("This EasyFile export contains no settings.");
            root.Parent?.AsObject().Remove("settings"); // detach so it can be stored on its own
        }
        // EasyFile config.json (its old Export) or EasyStart config.json.
        bool files = root.ContainsKey("singlePane") || root.ContainsKey("bookmarks");
        bool start = root.ContainsKey("winKeyTakeover") || root.ContainsKey("pins") || root.ContainsKey("gridColumns");
        if (files == start)
            throw new InvalidDataException("This file is not an EasyStart settings backup or config.json.");
        var b = new BackupFile { Version = 0, EasyFile = files ? root : null, EasyStart = start ? root : null };
        if (b.EasyStart != null) ReadStartConfig(b.EasyStart);
        return b;
    }

    public static AppConfig ReadStartConfig(JsonObject o)
    {
        ConfigService.Upgrade(o);
        try { return o.Deserialize<AppConfig>(ConfigService.Json) ?? throw new InvalidDataException("EasyStart's settings in the backup are empty."); }
        catch (JsonException ex) { throw new InvalidDataException("EasyStart's settings in the backup don't fit this version: " + ex.Message); }
    }

    // ---- preview ---------------------------------------------------------------------------

    /// <summary>One line per change an import would make, compared with <paramref name="current"/>. Empty = nothing changes.</summary>
    public static List<string> Describe(BackupFile incoming, BackupFile current)
    {
        var lines = new List<string>();
        var skipped = new List<string>();
        var start = incoming.EasyStart is { } s ? SafeStart(s, current.EasyStart, skipped) : null;
        if (start != null)
        {
            var before = current.EasyStart ?? new JsonObject();
            foreach (var key in start.Select(p => p.Key))
            {
                if (KeptOnImport.Contains(key) || key == "recentCommands" || key == "jumpListPins") continue;
                var a = before[key]; var b = start[key];
                if (JsonNode.DeepEquals(a, b)) continue;
                lines.Add(key switch
                {
                    "pins" => "Pins: " + ListChange(Names(a), Names(b)),
                    "pinGroups" => "Pin groups: " + ListChange(Names(a), Names(b)),
                    "workspaces" => "Workspaces: " + (Names(a).SequenceEqual(Names(b)) ? "changed" : ListChange(Names(a), Names(b))),
                    "pinnedFolders" => "Pinned folders: " + ListChange(Strings(a), Strings(b)),
                    "hiddenShortcuts" => "Hidden shortcut tiles: " + ListChange(Strings(a), Strings(b)),
                    "keyBindings" => $"Keyboard shortcuts: {CountChanged(a as JsonObject, b as JsonObject)} changed",
                    _ => $"{Label(key)}: {Show(a)} → {Show(b)}",
                });
            }
        }
        if (incoming.EasyStart != null) DescribeJumpPins(incoming.EasyStart, current.EasyStart, lines);
        if (incoming.Notes != null && incoming.Notes != (current.Notes ?? ""))
            lines.Add($"Notes: replaced ({(current.Notes ?? "").Length} → {incoming.Notes.Length} characters)");
        if (incoming.PinnedClips != null)
        {
            var have = (current.PinnedClips ?? new()).Select(c => c.Text).ToHashSet();
            int add = incoming.PinnedClips.Count(c => !have.Contains(c.Text));
            if (add > 0) lines.Add($"Clipboard: {add} pinned snippet(s) added (nothing is deleted)");
            lines.AddRange(DescribeCodes(incoming.PinnedClips, current.PinnedClips ?? new()));
        }
        if (incoming.EasyFile != null)
        {
            var files = FilesLauncher.CleanImportedSettings(incoming.EasyFile, current.EasyFile, skipped);
            var before = current.EasyFile ?? new JsonObject();
            var changed = files.Select(p => p.Key)
                .Where(k => !JsonNode.DeepEquals(before[k], files[k])).Select(Label).ToList();
            if (changed.Count > 0) lines.Add("Files settings: " + string.Join(", ", changed));
        }
        lines.AddRange(skipped);
        return lines;
    }

    /// <summary>A copy of the incoming EasyStart settings with <see cref="ImportSafety.DropUnsafe"/> applied.</summary>
    private static JsonObject SafeStart(JsonObject incoming, JsonObject? current, List<string> skipped)
    {
        var cfg = ReadStartConfig(incoming);
        var r = ImportSafety.DropUnsafe(cfg, current != null ? ReadStartConfig(current) : new AppConfig());
        skipped.AddRange(r.Lines);
        var copy = (JsonObject)incoming.DeepClone();
        if (r.ChangedKeys.Count == 0) return copy;
        var all = (JsonObject)JsonSerializer.SerializeToNode(cfg, ConfigService.Json)!;
        foreach (var k in r.ChangedKeys) copy[k] = all[k]?.DeepClone();
        return copy;
    }

    /// <summary>
    /// One line per text-expansion code the import would add, with the text it types: a code fires in every app, so
    /// the user sees each one before importing (same rules as <see cref="ClipboardStore.AddPinned"/>).
    /// </summary>
    private static IEnumerable<string> DescribeCodes(List<BackupClip> incoming, List<BackupClip> current)
    {
        foreach (var c in incoming.Where(c => c != null && !string.IsNullOrEmpty(c.Code) && TextExpansion.CodeProblem(c.Code) == null))
        {
            if (current.Any(e => e.Code == c.Code)) continue; // already here, or taken by another snippet (not imported)
            if (current.Any(e => e.Text == c.Text && e.Code != null)) continue; // that snippet keeps its own code
            string text = c.Text.Replace("\r", "").Replace("\n", " ⏎ ");
            if (text.Length > 60) text = text[..60] + "…";
            bool clip = c.Text.Contains("{clipboard}", StringComparison.OrdinalIgnoreCase);
            yield return $"Text expansion code \"{c.Code}\" types \"{text}\"" + (clip ? " (pastes whatever is on your clipboard)" : "");
        }
    }

    /// <summary>The jump-list lines: pins from the file that are skipped (see <see cref="DropNewJumpPins"/>) and whether any are removed.</summary>
    private static void DescribeJumpPins(JsonObject incomingStart, JsonObject? currentStart, List<string> lines)
    {
        var incoming = ReadStartConfig(incomingStart);
        var current = currentStart != null ? ReadStartConfig(currentStart) : new AppConfig();
        int dropped = DropNewJumpPins(incoming, current);
        var after = JsonSerializer.SerializeToNode(incoming.JumpListPins, ConfigService.Json);
        var before = JsonSerializer.SerializeToNode(current.JumpListPins ?? new(), ConfigService.Json);
        if (!JsonNode.DeepEquals(after, before)) lines.Add("Jump list pins: changed");
        if (dropped > 0) lines.Add($"Jump list pins: {dropped} from the file skipped for safety (pin them again by hand)");
    }

    /// <summary>
    /// Jump-list pins can start a program with arguments (or open a document through its handler), and a backup can't
    /// show where they came from. Keeps only the incoming pins this PC already has (top level or any profile; same app,
    /// path and arguments) and returns how many were dropped. Changes <paramref name="incoming"/> only.
    /// </summary>
    public static int DropNewJumpPins(AppConfig incoming, AppConfig current)
    {
        var known = new[] { current.JumpListPins }.Concat((current.Profiles ?? new()).Select(p => p?.JumpListPins))
            .Where(d => d != null)
            .SelectMany(d => d!.SelectMany(kv => (kv.Value ?? new()).Where(p => p != null).Select(p => JumpKey(kv.Key, p))))
            .ToHashSet();
        int dropped = 0;
        incoming.JumpListPins = Keep(incoming.JumpListPins);
        foreach (var p in incoming.Profiles ?? new())
            if (p != null) p.JumpListPins = Keep(p.JumpListPins);
        return dropped;

        Dictionary<string, List<JumpPin>> Keep(Dictionary<string, List<JumpPin>>? pins)
        {
            var kept = new Dictionary<string, List<JumpPin>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (app, list) in pins ?? new())
            {
                var all = (list ?? new()).Where(p => p != null).ToList();
                var ok = all.Where(p => known.Contains(JumpKey(app, p))).ToList();
                dropped += all.Count - ok.Count;
                if (ok.Count == 0) continue;
                if (kept.TryGetValue(app, out var existing)) existing.AddRange(ok); else kept[app] = ok;
            }
            return kept;
        }
    }

    private static string JumpKey(string app, JumpPin p) =>
        $"{app.ToUpperInvariant()}|{(p.Path ?? "").ToUpperInvariant()}|{p.Arguments ?? ""}";

    private static IEnumerable<string> Names(JsonNode? pins) =>
        (pins as JsonArray)?.Select(p => p?["name"]?.GetValue<string>() ?? "").Where(n => n.Length > 0) ?? Enumerable.Empty<string>();

    private static IEnumerable<string> Strings(JsonNode? list) =>
        (list as JsonArray)?.Select(p => p?.ToString() ?? "") ?? Enumerable.Empty<string>();

    private static string ListChange(IEnumerable<string> before, IEnumerable<string> after)
    {
        var a = before.ToList(); var b = after.ToList();
        var added = b.Except(a).ToList(); var removed = a.Except(b).ToList();
        var parts = new List<string>();
        if (added.Count > 0) parts.Add($"+{added.Count} ({Short(added)})");
        if (removed.Count > 0) parts.Add($"−{removed.Count} ({Short(removed)})");
        return parts.Count > 0 ? string.Join(", ", parts) : "new order";
    }

    private static string Short(List<string> items) => string.Join(", ", items.Take(4)) + (items.Count > 4 ? ", …" : "");

    private static int CountChanged(JsonObject? a, JsonObject? b)
    {
        a ??= new JsonObject(); b ??= new JsonObject();
        return a.Select(p => p.Key).Union(b.Select(p => p.Key)).Count(k => !JsonNode.DeepEquals(a[k], b[k]));
    }

    /// <summary>"gridColumns" -> "Grid columns".</summary>
    private static string Label(string key)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(key, "(?<=[a-z])([A-Z])", " $1").ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static string Show(JsonNode? n)
    {
        if (n == null) return "(none)";
        if (n is JsonValue v && v.TryGetValue(out bool on)) return on ? "on" : "off";
        if (n is JsonValue) { string s = n.ToString(); return s.Length > 40 ? s[..40] + "…" : s; }
        return "changed";
    }

    // ---- apply -----------------------------------------------------------------------------

    /// <summary>
    /// Writes the imported settings. <paramref name="current"/> is saved first to the backups folder
    /// (returned path). Machine-specific settings (<see cref="KeptOnImport"/>) are kept.
    /// </summary>
    public static string Apply(BackupFile incoming, BackupFile current, Action<string> writeNotes, Func<IEnumerable<(string, DateTime, string?)>, int> addClips)
    {
        EnsureFilesPartBackedUp(current, FilesConfigPath);
        Directory.CreateDirectory(BackupDir);
        string safety = Path.Combine(BackupDir, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}{Extension}");
        File.WriteAllText(safety, Serialize(current));
        Log.Info($"Settings import: current settings saved to {safety}");

        if (incoming.EasyStart != null)
        {
            var cfg = ReadStartConfig(incoming.EasyStart);
            int dropped = DropNewJumpPins(cfg, ConfigService.Current);
            if (dropped > 0) Log.Info($"Settings import: {dropped} jump list pin(s) from the file skipped");
            var unsafeItems = ImportSafety.DropUnsafe(cfg, ConfigService.Current);
            if (unsafeItems.Lines.Count > 0) Log.Info($"Settings import: {string.Join(", ", unsafeItems.ChangedKeys)}: items skipped for safety");
            cfg.StartAtLogin = ConfigService.Current.StartAtLogin;
            cfg.TextExpansion = ConfigService.Current.TextExpansion;
            cfg.TextExpansionExcludedApps = new(ConfigService.Current.TextExpansionExcludedApps ?? new());
            ConfigService.Replace(cfg);
        }
        if (incoming.Notes != null) writeNotes(incoming.Notes);
        if (incoming.PinnedClips != null) addClips(incoming.PinnedClips.Select(c => (c.Text, c.Copied, c.Code)));
        if (incoming.EasyFile != null)
        {
            var skipped = new List<string>();
            var files = FilesLauncher.CleanImportedSettings(incoming.EasyFile, current.EasyFile, skipped);
            if (skipped.Count > 0) Log.Info($"Settings import: {skipped.Count} Files setting(s) made safe");
            WriteFilesConfig(files, FilesConfigPath);
        }
        return safety;
    }

    /// <summary>
    /// Refuses (before anything changes) when Files' config.json exists but isn't in <paramref name="current"/>,
    /// i.e. it couldn't be read: the safety copy must always hold the Files part.
    /// </summary>
    public static void EnsureFilesPartBackedUp(BackupFile current, string filesConfigPath)
    {
        if (current.EasyFile == null && File.Exists(filesConfigPath))
            throw new InvalidDataException("EasyFile's settings (config.json) could not be read, so they can't go into the safety copy. " +
                "Nothing was changed. Close EasyFile and anything else that may be using the file, then import again.");
    }

    /// <summary>
    /// Writes Files' config.json under the same lock Files uses for its saves, so a running Files merges its own later
    /// changes on top instead of overwriting the import.
    /// </summary>
    public static void WriteFilesConfig(JsonObject files, string path) =>
        EasyApp.Common.SharedSettingsFile.Write(path, files.ToJsonString(ConfigService.Json));

    /// <summary>EasyFile's config.json as JSON, or null if it doesn't exist or can't be read (after a short retry).</summary>
    public static JsonObject? ReadFilesConfig() => ReadFilesConfig(FilesConfigPath);

    public static JsonObject? ReadFilesConfig(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(EasyApp.Common.SharedSettingsFile.ReadWithRetry(path)) as JsonObject : null; }
        catch (Exception ex) { Log.Warn($"Could not read EasyFile config for backup: {ex.Message}"); return null; }
    }
}
