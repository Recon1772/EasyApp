using System.Text.Json;
using System.Text.Json.Nodes;
using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>
/// Settings only, as one .json file (Settings > Privacy &amp; data): preferences without pins, profiles, macros or other
/// data, and without what belongs to this PC. The full backup (<see cref="BackupService"/>) is the way to move everything.
/// </summary>
public static class SettingsExport
{
    public const string Format = "NothingStart.settings";
    /// <summary>The export file's own layout; the settings inside carry config.json's "schemaVersion".</summary>
    public const int Version = 1;

    /// <summary>
    /// config.json keys that are data, history or specific to this PC: never exported, and kept as they are on import
    /// (start at login and text expansion stay per PC, as with a backup import; an icon pack is a folder on this PC).
    /// </summary>
    public static readonly HashSet<string> NotSettings = new(StringComparer.Ordinal)
    {
        "pins", "pinGroups", "pinnedFolders", "jumpListPins", "workspaces", "profiles", "activeProfile", "profileSchedule",
        "lastProfileRule", "macros", "searchAliases", "searchHistory", "recentCommands", "iconOverrides", "iconPack",
        "snapLayouts", "activeSnapLayout", "settingsPlacement", "iconStudioPlacement", "startAtLogin",
        "textExpansion", "textExpansionExcludedApps",
    };

    public static JsonObject Build(AppConfig c, string appVersion, DateTime now)
    {
        var all = JsonSerializer.SerializeToNode(c, ConfigService.Json)!.AsObject();
        var settings = new JsonObject();
        foreach (var (key, value) in all)
            if (!NotSettings.Contains(key)) settings[key] = value?.DeepClone();
        return new JsonObject
        {
            ["format"] = Format,
            ["version"] = Version,
            ["appVersion"] = appVersion,
            ["exported"] = now,
            ["settings"] = settings,
        };
    }

    /// <summary>
    /// Reads an export and returns <paramref name="current"/> with the file's settings on top (data untouched), upgraded and
    /// repaired, plus one readable line per setting that would change. Throws <see cref="InvalidDataException"/> with a
    /// message for the user when the file can't be used.
    /// </summary>
    public static (AppConfig Result, List<string> Changes) Read(string text, AppConfig current)
    {
        JsonObject root;
        try { root = JsonNode.Parse(text) as JsonObject ?? throw NotSettingsFile(); }
        catch (JsonException) { throw NotSettingsFile(); }
        if (root["format"] is not JsonValue fv || !fv.TryGetValue(out string? format) || format != Format) throw NotSettingsFile();
        int version = root["version"] is JsonValue v && v.TryGetValue(out int n) ? n : -1;
        if (version > Version)
            throw new InvalidDataException("This file was exported by a newer EasyStart. Update EasyStart, then import it. Nothing was changed.");
        if (version < 1) throw new InvalidDataException("This settings file has no valid version. Nothing was changed.");
        if (root["settings"] is not JsonObject settings || settings.Count == 0)
            throw new InvalidDataException("This settings file contains no settings. Nothing was changed.");

        settings = (JsonObject)settings.DeepClone();
        ConfigService.Upgrade(settings); // a file from an older version gets the same upgrade steps as config.json
        var now = JsonSerializer.SerializeToNode(current, ConfigService.Json)!.AsObject();
        var next = (JsonObject)now.DeepClone();
        foreach (var (key, value) in settings)
            if (!NotSettings.Contains(key) && key != SettingsMigration.VersionField && now.ContainsKey(key)) next[key] = value?.DeepClone();

        AppConfig result;
        try { result = next.Deserialize<AppConfig>(ConfigService.Json) ?? throw NotSettingsFile(); }
        catch (JsonException ex) { throw new InvalidDataException("These settings don't fit this version of EasyStart (" + ex.Message + "). Nothing was changed."); }
        ConfigService.Sanitize(result);

        var after = JsonSerializer.SerializeToNode(result, ConfigService.Json)!.AsObject();
        var changes = after.Where(p => !NotSettings.Contains(p.Key) && p.Key != SettingsMigration.VersionField && !JsonNode.DeepEquals(now[p.Key], p.Value))
            .Select(p => Label(p.Key)).ToList();
        return (result, changes);
    }

    private static InvalidDataException NotSettingsFile() =>
        new("This file is not an EasyStart settings file, so nothing was changed. Choose a file made with \"Export settings…\" in EasyStart's Settings. A full backup (.easybackup) is imported with \"Import…\" instead.");

    /// <summary>"gridColumns" → "Grid columns".</summary>
    public static string Label(string key)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(key, "(?<=[a-z])([A-Z])", " $1").ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>Saves the current config to <paramref name="backupDir"/> (returned path), then makes <paramref name="c"/> the config.</summary>
    public static string Apply(AppConfig c, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        string safety = Path.Combine(backupDir, $"before-settings-import-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(safety, JsonSerializer.Serialize(ConfigService.Current, ConfigService.Json));
        Log.Info($"Settings import: current settings saved to {safety}");
        ConfigService.Replace(c);
        return safety;
    }
}
