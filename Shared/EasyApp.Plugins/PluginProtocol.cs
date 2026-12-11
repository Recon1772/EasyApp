using System.Text.Json;
using System.Text.Json.Serialization;

namespace EasyApp.Plugins;

/// <summary>What a result or an action reply asks the app to do. A plugin can never hand the app a command line to run.</summary>
public enum PluginVerb { None, Copy, Paste, Open, Action }

/// <summary>One search result from a plugin, already checked.</summary>
public sealed record PluginItem(string Title, string Subtitle, string? Glyph, string? Swatch, int Score, PluginVerb Verb, string Value);

/// <summary>A widget card's text, already checked.</summary>
public sealed record PluginWidgetData(string Title, string Value, IReadOnlyList<string> Lines);

/// <summary>The answer to an action: an optional message, and optionally something to copy or open.</summary>
public sealed record PluginActionReply(string? Message, PluginVerb Verb, string Value);

/// <summary>The one JSON object written to the plugin's standard input.</summary>
public sealed class PluginRequest
{
    public int Api { get; init; } = PluginManifestLoader.ApiVersion;
    /// <summary>search | action | widget</summary>
    public string Type { get; init; } = "";
    /// <summary>start | files</summary>
    public string App { get; init; } = PluginApps.Start;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Query { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Prefixed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Action { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? Paths { get; init; }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>A reply that broke the protocol (counts as a failure of the plugin).</summary>
public sealed class PluginReplyException(string message) : Exception(message);

/// <summary>Reads plugin replies. Invalid results are dropped one by one; a reply that isn't a JSON object throws.</summary>
public static class PluginProtocol
{
    public const int MaxResults = 50, MaxWidgetLines = 4;

    public static List<PluginItem> ParseSearch(string json, PluginInfo plugin, Action<string>? log = null)
    {
        using var doc = Parse(json);
        var items = new List<PluginItem>();
        if (!doc.RootElement.TryGetProperty("results", out var results)) return items;
        if (results.ValueKind != JsonValueKind.Array) throw new PluginReplyException("\"results\" is not a list.");
        var actions = plugin.ActionsFor(PluginApps.Start).Select(a => a.Id).ToHashSet();
        int i = 0;
        foreach (var r in results.EnumerateArray())
        {
            if (items.Count >= MaxResults) break;
            i++;
            if (ReadItem(r, actions, out var item, out string? why)) items.Add(item!);
            else log?.Invoke($"Plugin {plugin.Id}: result {i} skipped: {why}");
        }
        return items;
    }

    public static PluginWidgetData ParseWidget(string json, PluginInfo plugin)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        var lines = new List<string>();
        if (root.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Array)
            foreach (var line in l.EnumerateArray().Take(MaxWidgetLines))
                if (line.ValueKind == JsonValueKind.String) lines.Add(Clip(line.GetString(), 80));
        return new PluginWidgetData(Clip(Str(root, "title"), 40) is { Length: > 0 } t ? t : plugin.Widget?.Title ?? plugin.Name, Clip(Str(root, "value"), 24), lines);
    }

    public static PluginActionReply ParseAction(string json)
    {
        using var doc = Parse(json);
        var root = doc.RootElement;
        string message = Clip(Str(root, "message"), 500);
        var (verb, value) = ReadVerb(root, allowAction: false, actions: null, out _);
        return new PluginActionReply(message.Length > 0 ? message : null, verb, value);
    }

    private static JsonDocument Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 16 }); }
        catch (JsonException ex) { throw new PluginReplyException("The reply is not valid JSON: " + ex.Message); }
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            doc.Dispose();
            throw new PluginReplyException("The reply is not a JSON object.");
        }
        return doc;
    }

    private static bool ReadItem(JsonElement r, HashSet<string> actions, out PluginItem? item, out string? why)
    {
        item = null;
        if (r.ValueKind != JsonValueKind.Object) { why = "not an object"; return false; }
        string title = Clip(Str(r, "title"), 200);
        if (title.Length == 0) { why = "no title"; return false; }
        var (verb, value) = ReadVerb(r, allowAction: true, actions, out why);
        if (verb == PluginVerb.None) { why ??= "needs one of copy, paste, open or action"; return false; }
        string? glyph = Str(r, "glyph") is { Length: > 0 and <= 2 } g ? g : null;
        string? swatch = Str(r, "swatch") is { Length: > 0 } s && IsHexColour(s) ? s : null;
        int score = r.TryGetProperty("score", out var sc) && sc.TryGetInt32(out int n) ? Math.Clamp(n, 0, 999) : 0;
        item = new PluginItem(title, Clip(Str(r, "subtitle"), 300), glyph, swatch, score, verb, value);
        return true;
    }

    /// <summary>Exactly one of copy / paste / open / action. "open" only takes a web address or a full local path.</summary>
    private static (PluginVerb, string) ReadVerb(JsonElement r, bool allowAction, HashSet<string>? actions, out string? why)
    {
        why = null;
        var found = new List<(PluginVerb, string)>();
        foreach (var (name, verb) in new[] { ("copy", PluginVerb.Copy), ("paste", PluginVerb.Paste), ("open", PluginVerb.Open), ("action", PluginVerb.Action) })
            if (r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
                found.Add((verb, s));
        if (found.Count == 0) return (PluginVerb.None, "");
        if (found.Count > 1) { why = "more than one of copy, paste, open or action"; return (PluginVerb.None, ""); }
        var (vb, val) = found[0];
        switch (vb)
        {
            case PluginVerb.Copy or PluginVerb.Paste when val.Length > 100_000:
                why = "text longer than 100,000 characters"; return (PluginVerb.None, "");
            case PluginVerb.Paste when !allowAction:
                return (PluginVerb.Copy, val); // an action reply can't paste (the menu is gone): copy instead
            case PluginVerb.Open when !IsSafeOpenTarget(val):
                why = "open takes only an http(s) address or a full local path"; return (PluginVerb.None, "");
            case PluginVerb.Action when !allowAction || actions == null || !actions.Contains(val):
                why = $"action \"{val}\" is not one of the plugin's actions"; return (PluginVerb.None, "");
        }
        return (vb, val);
    }

    /// <summary>http/https addresses and fully qualified local paths (C:\…). No other schemes, no relative paths, no arguments.</summary>
    public static bool IsSafeOpenTarget(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            return !target.Any(char.IsControl);
        return target.Length < 1024 && target.Length >= 3 && char.IsAsciiLetter(target[0]) && target[1] == ':' && target[2] == '\\'
            && Path.IsPathFullyQualified(target) && target.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !target.Contains('"');
    }

    public static bool IsHexColour(string s) =>
        s.Length is 4 or 7 or 9 && s[0] == '#' && s.Skip(1).All(char.IsAsciiHexDigit);

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Clip(string? s, int max)
    {
        s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }
}
