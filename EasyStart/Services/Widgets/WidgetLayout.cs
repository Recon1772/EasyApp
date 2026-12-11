namespace EasyStart.Services;

/// <summary>One widget's place in the row: saved in config as <c>widgets</c>, in display order.</summary>
public sealed class WidgetSetting
{
    public string Id { get; set; } = "";
    public bool Visible { get; set; } = true;
}

/// <summary>The known widgets and the rules for their saved order. Ids are saved in config, so never rename one.</summary>
public static class WidgetLayout
{
    public const string Calendar = "calendar", Media = "media", Weather = "weather", System = "system", FocusTimer = "focusTimer",
        DotClock = "dotClock";

    /// <summary>Every widget, in default order, with its Settings name and whether it starts on.</summary>
    public static readonly (string Id, string Name, bool DefaultVisible)[] All =
    {
        (Calendar, "Calendar and agenda", true),
        (Media, "Media controls (hidden while nothing plays)", true),
        (Weather, "Weather (uses the network)", false),
        (System, "System use: CPU, GPU and disk", true),
        (FocusTimer, "Focus timer (work and break rounds)", true),
        (DotClock, "Dot-matrix clock", false),
    };

    public static string NameOf(string id) => All.FirstOrDefault(w => w.Id == id).Name ?? id;

    /// <summary>
    /// Keeps known ids once each in their saved order, drops unknown ones, and adds widgets the list
    /// doesn't have yet (new in this version) at the end with their default visibility.
    /// </summary>
    public static List<WidgetSetting> Normalize(List<WidgetSetting>? saved)
    {
        var result = new List<WidgetSetting>();
        foreach (var w in saved ?? new())
        {
            if (w == null || !All.Any(k => k.Id == w.Id) || result.Any(r => r.Id == w.Id)) continue;
            result.Add(new WidgetSetting { Id = w.Id, Visible = w.Visible });
        }
        foreach (var k in All.Where(k => !result.Any(r => r.Id == k.Id)))
            result.Add(new WidgetSetting { Id = k.Id, Visible = k.DefaultVisible });
        return result;
    }
}
