namespace EasyApp.Common;

/// <summary>
/// Link clicks (easystart://, easyfile://) start the exe as <c>"exe" --link "%1"</c>. A launcher that doesn't
/// escape quotes could split one link into several arguments, so a link start keeps only the link itself: switches
/// such as --exit or --safe-mode that came with it are never honoured.
/// </summary>
public static class LinkArgs
{
    public const string Switch = "--link";

    /// <summary>The arguments to act on: just the link for a link start, else <paramref name="args"/> unchanged.</summary>
    public static string[] Clean(IReadOnlyList<string> args, string scheme)
    {
        if (args.Count > 0 && args[0].Equals(Switch, StringComparison.OrdinalIgnoreCase))
            return args.Count > 1 && IsLink(args[1], scheme) ? new[] { args[1] } : Array.Empty<string>();
        // The older registration ("exe" "%1") put the link first.
        if (args.Count > 0 && IsLink(args[0], scheme)) return new[] { args[0] };
        return args.ToArray();
    }

    private static bool IsLink(string arg, string scheme) => arg.StartsWith(scheme + ":", StringComparison.OrdinalIgnoreCase);
}
