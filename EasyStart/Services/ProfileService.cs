using System.Globalization;
using System.Text.Json;

namespace EasyStart.Services;

/// <summary>
/// A saved set of pins, groups, folders, widgets, layout and theme. The active profile's values live in the
/// ordinary top-level config fields (so the rest of the app just reads those); this holds the other profiles'
/// values, and the active one's as of the last switch. Field names match <see cref="AppConfig"/>: never rename.
/// </summary>
public sealed class Profile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<PinEntry>? Pins { get; set; }
    public List<PinGroup> PinGroups { get; set; } = new();
    public List<string> PinnedFolders { get; set; } = new();
    public Dictionary<string, List<JumpPin>> JumpListPins { get; set; } = new();
    public bool ShowWidgets { get; set; } = true;
    public List<WidgetSetting> Widgets { get; set; } = new();
    public int GridColumns { get; set; } = 6;
    public string Theme { get; set; } = "auto";
    public string Accent { get; set; } = "#D71921";
    public bool AccentFromWallpaper { get; set; }
    public MenuLayoutConfig Layout { get; set; } = new();
    public string IconPack { get; set; } = "";
    public bool IconPackAll { get; set; } = true;
    public Dictionary<string, string> IconOverrides { get; set; } = new();
}

/// <summary>Switch to a profile automatically from <see cref="From"/> to <see cref="To"/> ("HH:mm", local time).</summary>
public sealed class ProfileRule
{
    public string ProfileId { get; set; } = "";
    public string From { get; set; } = "09:00";
    public string To { get; set; } = "17:00";
}

/// <summary>Profiles: migration from a config without them, switching, copies, and the time-of-day rules.</summary>
public static class ProfileService
{
    public const string FirstProfileName = "Personal";

    /// <summary>
    /// Makes sure there is at least one profile and that the active one exists. A config from before profiles
    /// gets one profile, "Personal", holding exactly its current setup. Never loses the live setup: an active id
    /// that matches no profile gets a profile made from the live fields.
    /// </summary>
    public static void Normalize(AppConfig c)
    {
        c.Profiles = (c.Profiles ?? new()).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id))
            .DistinctBy(p => p.Id).ToList();
        foreach (var p in c.Profiles)
        {
            p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Profile" : p.Name.Trim();
            p.PinGroups ??= new();
            p.PinnedFolders ??= new();
            p.JumpListPins ??= new();
            p.Widgets ??= new();
            p.Layout ??= new();
            p.IconPack ??= "";
            p.IconOverrides ??= new();
            p.Theme ??= "auto";
            p.Accent ??= "#D71921";
        }
        if (c.Profiles.Count == 0)
        {
            var first = Snapshot(c, NewId(c), FirstProfileName);
            c.Profiles.Add(first);
            c.ActiveProfile = first.Id;
        }
        else if (Find(c, c.ActiveProfile) == null)
        {
            string id = string.IsNullOrWhiteSpace(c.ActiveProfile) ? NewId(c) : c.ActiveProfile.Trim();
            c.Profiles.Add(Snapshot(c, id, UniqueName(c, "Restored")));
            c.ActiveProfile = id;
        }
        c.ProfileSchedule = (c.ProfileSchedule ?? new())
            .Where(r => r != null && Find(c, r.ProfileId) != null && ParseTime(r.From) != null && ParseTime(r.To) != null)
            .ToList();
        c.LastProfileRule ??= "";
    }

    public static Profile? Find(AppConfig c, string? id) => id == null ? null : c.Profiles.FirstOrDefault(p => p.Id == id);

    public static Profile Active(AppConfig c) => Find(c, c.ActiveProfile) ?? c.Profiles[0];

    /// <summary>Saves the live fields into the active profile (before switching, exporting or copying).</summary>
    public static void CaptureActive(AppConfig c)
    {
        var a = Active(c);
        var s = Snapshot(c, a.Id, a.Name);
        int i = c.Profiles.IndexOf(a);
        c.Profiles[i] = s;
    }

    /// <summary>Makes <paramref name="id"/> the active profile. False when it is already active or unknown.</summary>
    public static bool Switch(AppConfig c, string id)
    {
        var target = Find(c, id);
        if (target == null || id == c.ActiveProfile) return false;
        CaptureActive(c);
        Load(c, target);
        c.ActiveProfile = id;
        ConfigService.Sanitize(c);
        return true;
    }

    /// <summary>Adds a profile that starts as a copy of the current setup (not switched to).</summary>
    public static Profile Create(AppConfig c, string name)
    {
        CaptureActive(c);
        var p = Snapshot(c, NewId(c), UniqueName(c, string.IsNullOrWhiteSpace(name) ? "Profile" : name.Trim()));
        c.Profiles.Add(p);
        return p;
    }

    public static bool Rename(AppConfig c, string id, string name)
    {
        if (Find(c, id) is not { } p || string.IsNullOrWhiteSpace(name)) return false;
        p.Name = name.Trim();
        return true;
    }

    /// <summary>Removes a profile (never the last one). Deleting the active profile switches to another first.</summary>
    public static bool Delete(AppConfig c, string id)
    {
        if (c.Profiles.Count < 2 || Find(c, id) is not { } p) return false;
        if (id == c.ActiveProfile) Switch(c, c.Profiles.First(o => o.Id != id).Id);
        c.Profiles.Remove(p);
        c.ProfileSchedule.RemoveAll(r => r.ProfileId == id);
        return true;
    }

    // ---- Time of day -------------------------------------------------------------------------

    public static TimeSpan? ParseTime(string? text) =>
        TimeSpan.TryParseExact((text ?? "").Trim(), new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out var t)
        && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1) ? t : null;

    /// <summary>
    /// The rule whose time window contains <paramref name="now"/> (the first, if several do), and when that
    /// window began. From = To means all day. Windows that pass midnight (22:00–06:00) work too.
    /// </summary>
    public static (ProfileRule Rule, DateTime Start)? Match(IEnumerable<ProfileRule> rules, DateTime now)
    {
        foreach (var r in rules)
        {
            if (ParseTime(r.From) is not { } from || ParseTime(r.To) is not { } to) continue;
            var t = now.TimeOfDay;
            if (from == to) return (r, now.Date + from <= now ? now.Date + from : now.Date.AddDays(-1) + from);
            if (from < to)
            {
                if (t >= from && t < to) return (r, now.Date + from);
            }
            else if (t >= from) return (r, now.Date + from);
            else if (t < to) return (r, now.Date.AddDays(-1) + from);
        }
        return null;
    }

    /// <summary>
    /// The profile the schedule wants now, or null. It only answers once per rule window (remembered in
    /// <see cref="AppConfig.LastProfileRule"/>), so switching by hand sticks until the next window begins.
    /// </summary>
    public static string? DueSwitch(AppConfig c, DateTime now)
    {
        if (!c.ProfileAutoSwitch || Match(c.ProfileSchedule, now) is not { } m) return null;
        string key = $"{m.Rule.ProfileId}|{m.Rule.From}|{m.Rule.To}|{m.Start:yyyy-MM-ddTHH:mm}";
        if (key == c.LastProfileRule) return null;
        c.LastProfileRule = key;
        return m.Rule.ProfileId;
    }

    // ---- Copying -----------------------------------------------------------------------------

    /// <summary>A deep copy of the live fields as a profile.</summary>
    public static Profile Snapshot(AppConfig c, string id, string name) => new()
    {
        Id = id,
        Name = name,
        Pins = Clone(c.Pins),
        PinGroups = Clone(c.PinGroups) ?? new(),
        PinnedFolders = Clone(c.PinnedFolders) ?? new(),
        JumpListPins = Clone(c.JumpListPins) ?? new(),
        ShowWidgets = c.ShowWidgets,
        Widgets = Clone(c.Widgets) ?? new(),
        GridColumns = c.GridColumns,
        Theme = c.Theme,
        Accent = c.Accent,
        AccentFromWallpaper = c.AccentFromWallpaper,
        Layout = Clone(c.Layout) ?? new(),
        IconPack = c.IconPack,
        IconPackAll = c.IconPackAll,
        IconOverrides = Clone(c.IconOverrides) ?? new(),
    };

    /// <summary>Copies a profile into the live fields (deep copy; <see cref="ConfigService.Sanitize"/> repairs it after).</summary>
    private static void Load(AppConfig c, Profile p)
    {
        c.Pins = Clone(p.Pins);
        c.PinGroups = Clone(p.PinGroups) ?? new();
        c.PinnedFolders = Clone(p.PinnedFolders) ?? new();
        c.JumpListPins = Clone(p.JumpListPins) ?? new();
        c.ShowWidgets = p.ShowWidgets;
        c.Widgets = Clone(p.Widgets) ?? new();
        c.GridColumns = p.GridColumns;
        c.Theme = p.Theme;
        c.Accent = p.Accent;
        c.AccentFromWallpaper = p.AccentFromWallpaper;
        c.Layout = Clone(p.Layout) ?? new();
        c.IconPack = p.IconPack;
        c.IconPackAll = p.IconPackAll;
        c.IconOverrides = Clone(p.IconOverrides) ?? new();
    }

    private static T? Clone<T>(T? value) where T : class =>
        value == null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, ConfigService.Json), ConfigService.Json);

    public static string NewId(AppConfig c)
    {
        string id;
        do id = "p" + Guid.NewGuid().ToString("N")[..8]; while (Find(c, id) != null);
        return id;
    }

    private static string UniqueName(AppConfig c, string name)
    {
        string n = name;
        for (int i = 2; c.Profiles.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)); i++) n = $"{name} {i}";
        return n;
    }
}
