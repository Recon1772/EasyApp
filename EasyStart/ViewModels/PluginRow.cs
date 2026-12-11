using EasyApp.Plugins;

namespace EasyStart.ViewModels;

/// <summary>One plugin in Settings > Plugins: who made it, what it adds, whether it is on, and why not.</summary>
public sealed class PluginRow
{
    public PluginRow(PluginInfo p)
    {
        Plugin = p;
        var m = p.Manifest;
        Title = m == null ? p.Name : $"{m.Name}  {m.Version}";
        On = PluginHost.IsSwitchedOn(p);
        var details = new List<string>();
        if (m != null)
        {
            details.Add("by " + m.Author);
            details.Add(p.KindText);
            if (p.ProvidesText.Length > 0) details.Add(p.ProvidesText);
            if (m.Apps?.Contains(PluginApps.Files) == true) details.Add(m.Apps.Contains(PluginApps.Start) ? "EasyStart and Files" : "Files only");
        }
        details.Add(p.Bundled ? "comes with EasyStart" : "folder " + Path.GetFileName(p.Folder));
        Details = string.Join(" · ", details);
        Description = m?.Description ?? "";
        Status = p.Problem is { } problem ? "Can't be used: " + problem : On ? "" : PluginHost.StateOf(p).OffReason;
    }

    public PluginInfo Plugin { get; }
    public string Title { get; }
    public string Details { get; }
    public string Description { get; }
    public bool HasDescription => Description.Length > 0;
    public string Status { get; }
    public bool HasStatus => Status.Length > 0;
    public bool On { get; }
    public string ToggleText => On ? "Turn off" : "Turn on";
    public string ToggleName => $"{ToggleText} {Plugin.Name}";
    public bool CanToggle => !Plugin.IsBroken || On;
    public bool CanRemove => !Plugin.Bundled;
    public string RemoveName => "Remove " + Plugin.Name;
}
