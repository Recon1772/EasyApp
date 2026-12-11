using EasyStart.ViewModels;

namespace EasyStart.Search;

/// <summary>
/// Which extra actions a search result offers (open location, copy path, run as administrator, open with)
/// and what they act on. The actions themselves run in MainWindow (they hide the menu, open Files and so on).
/// </summary>
public static class ResultActions
{
    /// <summary>Files that "runas" (the UAC prompt) makes sense for.</summary>
    private static readonly HashSet<string> AdminTypes = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".bat", ".cmd", ".com", ".msc" };

    /// <summary>The file, folder or shortcut behind a result, or null (settings pages, tiles, packaged apps, …).</summary>
    public static string? PathOf(LaunchItem item) => item switch
    {
        AppEntry { IsShellApp: false } app => app.Target,
        PluginResult { IsNotice: false, LocationPath: { } path } => path,
        _ => null,
    };

    public static bool IsFolder(LaunchItem item) => item.DefaultGroup == SearchGroup.Folders;

    public static bool CanRunAsAdmin(LaunchItem item) => item switch
    {
        AppEntry app => app.CanRunAsAdmin,
        PluginResult { LocationPath: { } path } when !IsFolder(item) => AdminTypes.Contains(Path.GetExtension(path)),
        _ => false,
    };

    /// <summary>"Open with" is for files only.</summary>
    public static bool CanOpenWith(LaunchItem item) => item is PluginResult { IsNotice: false, LocationPath: not null } && !IsFolder(item);

    /// <summary>
    /// What to give Files for "Open file location": a file itself (Files opens its folder and selects it),
    /// or a folder's parent. A drive root stays itself.
    /// </summary>
    public static string LocationTarget(string path, bool folder)
    {
        if (!folder) return path;
        string trimmed = path.TrimEnd('\\', '/');
        return Path.GetDirectoryName(trimmed) is { Length: > 0 } parent ? parent : path;
    }
}
