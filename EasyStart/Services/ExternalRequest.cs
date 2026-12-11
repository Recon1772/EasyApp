namespace EasyStart.Services;

public enum ExternalKind { Action, Workspace, Search }

/// <summary>
/// A request from outside the app: the command line (<c>EasyStart.exe action theme.dark</c>,
/// <c>workspace "Thesis"</c>, <c>search "notes"</c>) or a <c>easystart://action/theme.dark</c> link.
/// Links can come from a web page, so <see cref="FromLink"/> requests are confirmed before they act.
/// </summary>
public sealed record ExternalRequest(ExternalKind Kind, string Value, bool FromLink)
{
    public const string Scheme = "easystart";
    private const int MaxLength = 500;

    /// <summary>The request in the command line, or null when there is none (or it is malformed).</summary>
    public static ExternalRequest? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return null;
        if (args.Count == 1 && args[0].StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase)) return ParseLink(args[0]);
        if (args.Count != 2) return null;
        var kind = KindOf(args[0]);
        return kind == null ? null : Make(kind.Value, args[1], fromLink: false);
    }

    /// <summary>easystart://action/&lt;id&gt;, easystart://workspace/&lt;name&gt;, easystart://search/&lt;text&gt; (percent-encoded).</summary>
    public static ExternalRequest? ParseLink(string link)
    {
        if (link.Length > MaxLength * 3 || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var kind = KindOf(uri.Host);
        if (kind == null) return null;
        string value;
        try { value = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/').TrimEnd('/')); }
        catch { return null; }
        return Make(kind.Value, value, fromLink: true);
    }

    private static ExternalKind? KindOf(string word) => word.ToLowerInvariant() switch
    {
        "action" => ExternalKind.Action,
        "workspace" => ExternalKind.Workspace,
        "search" => ExternalKind.Search,
        _ => null,
    };

    private static ExternalRequest? Make(ExternalKind kind, string value, bool fromLink)
    {
        value = value.Trim();
        if (value.Length is 0 or > MaxLength || value.Any(char.IsControl)) return null;
        return new ExternalRequest(kind, value, fromLink);
    }

    /// <summary>One line per field, for the pipe to the running copy.</summary>
    public string ToMessage() => $"{Kind}\n{(FromLink ? 1 : 0)}\n{Value}";

    public static ExternalRequest? FromMessage(string message)
    {
        var parts = message.Split('\n', 3);
        if (parts.Length != 3 || !Enum.TryParse<ExternalKind>(parts[0], out var kind)) return null;
        return Make(kind, parts[2], parts[1] == "1");
    }
}
