namespace EasyStart.Services;

/// <summary>Rules for the pinned grid's saved layout: pin kinds, groups (pages) and the upgrade of older configs.</summary>
public static class PinLayout
{
    public const string App = "app", Folder = "folder", Url = "url", Workspace = "workspace";
    public const string DefaultGroupId = "pinned", DefaultGroupName = "Pinned";

    /// <summary>
    /// Makes a loaded or imported config consistent. Configs from before v1.5.0 have no groups and pins
    /// without kind/group: they get one "Pinned" group holding every pin, in the same order.
    /// </summary>
    public static void Normalize(AppConfig c)
    {
        var groups = new List<PinGroup>();
        foreach (var g in c.PinGroups ?? new())
        {
            if (g == null) continue;
            g.Id = string.IsNullOrWhiteSpace(g.Id) ? NewGroupId() : g.Id.Trim();
            if (groups.Any(x => x.Id == g.Id)) g.Id = NewGroupId();
            g.Name = string.IsNullOrWhiteSpace(g.Name) ? DefaultGroupName : g.Name.Trim();
            groups.Add(g);
        }
        if (groups.Count == 0) groups.Add(new PinGroup { Id = DefaultGroupId, Name = DefaultGroupName });
        c.PinGroups = groups;

        if (c.Pins == null) return; // first run: RebuildPins picks the default apps
        c.Pins.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Target));
        // A workspace pin goes when its workspace was deleted.
        c.Pins.RemoveAll(p => p.Kind == Workspace && !(c.Workspaces ?? new()).Any(w => w.Id == p.Target));
        foreach (var p in c.Pins)
        {
            p.Name ??= "";
            if (p.Kind is not (App or Folder or Url or Workspace)) p.Kind = App;
            if (p.Kind == Url && NormalizeUrl(p.Target) is not { } url) p.Kind = App; // never open odd schemes
            else if (p.Kind == Url) p.Target = NormalizeUrl(p.Target)!;
            if (p.Group == null || !groups.Any(g => g.Id == p.Group)) p.Group = groups[0].Id;
        }
    }

    public static string NewGroupId() => "g" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>"github.com" -> "https://github.com/". Only http and https are accepted; anything else gives null.</summary>
    public static string? NormalizeUrl(string? text)
    {
        string s = (text ?? "").Trim();
        if (s.Length == 0 || s.Any(char.IsWhiteSpace)) return null;
        if (!s.Contains("://")) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(uri.Host) || !uri.Host.Contains('.') && uri.Host != "localhost") return null;
        return uri.AbsoluteUri;
    }

    /// <summary>A short tile name for an address: the host without "www.".</summary>
    public static string UrlName(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : url;

    /// <summary>A tile name for a folder: its own name, or the path for a drive root.</summary>
    public static string FolderName(string path) =>
        Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path;
}
