using System.Text.Json.Nodes;

namespace EasyApp.Common;

/// <summary>
/// Upgrades a settings file's JSON from the version it was written with to the app's current one, one step at a time.
/// The version is the file's "schemaVersion" field (missing = 0, files from before versions existed).
/// <c>steps[v]</c> upgrades version v to v + 1, so a file of any older version runs every step after it.
/// A file from a newer app is left as it is: unknown fields are ignored when it loads, and it keeps its number.
/// </summary>
public static class SettingsMigration
{
    public const string VersionField = "schemaVersion";

    /// <summary>The "schemaVersion" in <paramref name="o"/>, or 0 when it has none (or a value that isn't a number).</summary>
    public static int VersionOf(JsonObject o) =>
        o[VersionField] is JsonValue v && v.TryGetValue(out int n) && n >= 0 ? n : 0;

    /// <summary>
    /// Runs the steps <paramref name="o"/> still needs and sets its version to <paramref name="current"/>. Returns the
    /// version it had. Changes <paramref name="o"/> in place.
    /// </summary>
    public static int Upgrade(JsonObject o, int current, IReadOnlyList<Action<JsonObject>> steps)
    {
        if (steps.Count != current) throw new ArgumentException($"Need one step per version: {current} versions, {steps.Count} steps.", nameof(steps));
        int from = VersionOf(o);
        if (from > current) return from; // written by a newer app: keep its number so that app doesn't upgrade it again
        for (int v = from; v < current; v++) steps[v](o);
        o[VersionField] = current;
        return from;
    }
}
