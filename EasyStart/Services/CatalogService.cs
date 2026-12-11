using EasyStart.Interop;
using EasyStart.ViewModels;

namespace EasyStart.Services;

/// <summary>The fixed catalogue: right-column shortcuts and searchable Settings pages.</summary>
public static class CatalogService
{
    public const string CleanTempId = "cleantemp";
    public const string ClipboardId = "clipboard";

    public static readonly IReadOnlyList<ShortcutItem> Shortcuts = new List<ShortcutItem>
    {
        // System
        S("files", "Files", "", "System", () => FilesLauncher.Open(), "file manager explorer folders browse easyfile"),
        S("settings", "Settings", "", "System", () => ShellService.Open("ms-settings:"), "preferences options"),
        S("taskmgr", "Task Manager", "", "System", () => ShellService.Open("taskmgr.exe"), "processes performance kill"),
        S("control", "Control Panel", "", "System", () => ShellService.Open("control.exe"), "classic"),
        S("devmgmt", "Device Manager", "", "System", () => ShellService.Open("devmgmt.msc"), "drivers hardware"),
        S("diskmgmt", "Disk Management", "", "System", () => ShellService.Open("diskmgmt.msc"), "partitions drives volumes"),
        S("services", "Services", "", "System", () => ShellService.Open("services.msc"), "services.msc"),
        S("eventvwr", "Event Viewer", "", "System", () => ShellService.Open("eventvwr.msc"), "logs errors"),
        S("run", "Run dialog", "", "System", ShellService.OpenRunDialog, "win+r execute"),
        S("terminal", "Terminal", "", "System", () => ShellService.OpenTerminal(false), "powershell cmd console shell"),
        S("terminaladmin", "Terminal (Admin)", "", "System", () => ShellService.OpenTerminal(true), "powershell cmd elevated administrator"),

        // Tools
        S("iconstudio", "Icon Studio", "", "Tools", IconStudioLauncher.Open, "icons customize folder drive desktop file type shortcut patch win11iconstudio"),
        // Opens the menu's own Clipboard view (handled in MainWindow.RunShortcut).
        S(ClipboardId, "Clipboard history", "", "Tools", () => { }, "paste copied history snippets"),
        S("snip", "Snipping Tool", "", "Tools", ShellService.OpenSnippingTool, "screenshot capture"),
        S("cleanmgr", "Disk Cleanup", "", "Tools", () => ShellService.Open("cleanmgr.exe"), "free space"),
        S(CleanTempId, "Clean temp files", "", "Tools", () => { }, "temporary delete free space"),
        S("network", "Network settings", "", "Tools", () => ShellService.Open("ms-settings:network"), "wifi ethernet internet"),
        S("netreset", "Reset network", "", "Tools", () => ShellService.Open("ms-settings:network-advancedsettings"), "network reset adapters"),
        S("desktopicons", "Show/hide desktop icons", "", "Tools", ShellService.ToggleDesktopIcons, "desktop icons"),
        S("thememode", "Toggle dark/light mode", "", "Tools", ThemeService.ToggleWindowsMode, "theme dark light colour"),
        S("focus", "Focus / Do not disturb", "", "Tools", () => ShellService.Open("ms-settings:notifications"), "dnd quiet notifications"),

        // Power
        S("lock", "Lock", "", "Power", PowerService.Lock, "lock screen"),
        S("sleep", "Sleep", "", "Power", PowerService.Sleep, "suspend standby"),
        new ShortcutItem { Id = "signout", Name = "Sign out", GlyphCode = "", Group = "Power", Execute = PowerService.SignOut,
            Keywords = "log off logout", Confirm = "Sign out of Windows? Unsaved work in open apps may be lost." },
        new ShortcutItem { Id = "restart", Name = "Restart", GlyphCode = "", Group = "Power", Execute = PowerService.Restart,
            Keywords = "reboot", Confirm = "Restart the PC now? Unsaved work in open apps may be lost." },
        new ShortcutItem { Id = "bios", Name = "Restart to BIOS/UEFI", Short = "To BIOS", GlyphCode = "", Group = "Power", Execute = PowerService.RestartToFirmware,
            Keywords = "uefi firmware setup bios", Confirm = "Restart straight into the BIOS/UEFI setup? Windows will ask for administrator permission." },
        new ShortcutItem { Id = "shutdown", Name = "Shut down", GlyphCode = "", Group = "Power", Execute = PowerService.ShutDown,
            Keywords = "power off turn off", Confirm = "Shut down the PC now? Unsaved work in open apps may be lost." },
    };

    /// <summary>
    /// The shortcuts in the saved order: ids in <paramref name="order"/> first, by their place there; the rest
    /// (new ones, or none saved) after them in catalog order. Unknown ids are ignored.
    /// </summary>
    public static List<ShortcutItem> Ordered(IReadOnlyList<string> order)
    {
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in order) rank.TryAdd(id, rank.Count);
        return Shortcuts.Select((s, i) => (s, key: rank.TryGetValue(s.Id, out int r) ? r : rank.Count + i))
            .OrderBy(x => x.key).Select(x => x.s).ToList();
    }

    private static ShortcutItem S(string id, string name, string glyph, string group, Action run, string keywords = "") =>
        new() { Id = id, Name = name, GlyphCode = glyph, Group = group, Execute = run, Keywords = keywords };

    public static readonly IReadOnlyList<SettingsPageItem> SettingsPages = new (string Name, string Uri, string Keys)[]
    {
        ("Display", "ms-settings:display", "screen resolution scale monitor brightness"),
        ("Night light", "ms-settings:nightlight", "blue light warm"),
        ("Graphics", "ms-settings:display-advancedgraphics", "gpu"),
        ("Sound", "ms-settings:sound", "audio volume speakers microphone"),
        ("Notifications", "ms-settings:notifications", "do not disturb focus"),
        ("Power & battery", "ms-settings:powersleep", "sleep energy"),
        ("Battery saver", "ms-settings:batterysaver", "energy saver"),
        ("Storage", "ms-settings:storagesense", "disk space"),
        ("Multitasking", "ms-settings:multitasking", "snap windows"),
        ("Clipboard settings", "ms-settings:clipboard", "history"),
        ("About this PC", "ms-settings:about", "system info specs rename"),
        ("Bluetooth & devices", "ms-settings:bluetooth", "pair headphones"),
        ("Printers & scanners", "ms-settings:printers", "print"),
        ("Mouse", "ms-settings:mousetouchpad", "pointer cursor"),
        ("Touchpad", "ms-settings:devices-touchpad", "gestures"),
        ("Typing", "ms-settings:typing", "keyboard autocorrect"),
        ("Network & internet", "ms-settings:network", "online"),
        ("Wi-Fi", "ms-settings:network-wifi", "wireless"),
        ("Ethernet", "ms-settings:network-ethernet", "wired lan"),
        ("VPN", "ms-settings:network-vpn", ""),
        ("Proxy", "ms-settings:network-proxy", ""),
        ("Mobile hotspot", "ms-settings:network-mobilehotspot", "tethering"),
        ("Advanced network settings", "ms-settings:network-advancedsettings", "network reset adapters"),
        ("Personalisation", "ms-settings:personalization", "personalization"),
        ("Background", "ms-settings:personalization-background", "wallpaper"),
        ("Colours", "ms-settings:personalization-colors", "colors accent dark light mode"),
        ("Themes", "ms-settings:themes", ""),
        ("Lock screen", "ms-settings:lockscreen", ""),
        ("Taskbar", "ms-settings:taskbar", ""),
        ("Fonts", "ms-settings:fonts", ""),
        ("Installed apps", "ms-settings:appsfeatures", "uninstall programs"),
        ("Default apps", "ms-settings:defaultapps", "browser file associations"),
        ("Startup apps", "ms-settings:startupapps", "login boot"),
        ("Optional features", "ms-settings:optionalfeatures", ""),
        ("Your info", "ms-settings:yourinfo", "account"),
        ("Sign-in options", "ms-settings:signinoptions", "pin password hello"),
        ("Date & time", "ms-settings:dateandtime", "clock timezone"),
        ("Language & region", "ms-settings:regionlanguage", "keyboard input"),
        ("Gaming", "ms-settings:gaming-gamebar", "game bar"),
        ("Accessibility", "ms-settings:easeofaccess", "narrator magnifier"),
        ("Privacy & security", "ms-settings:privacy", "permissions"),
        ("Windows Security", "windowsdefender:", "antivirus defender"),
        ("Windows Update", "ms-settings:windowsupdate", "updates patches"),
        ("Recovery", "ms-settings:recovery", "reset this pc advanced startup"),
        ("Activation", "ms-settings:activation", "product key licence"),
        ("For developers", "ms-settings:developers", "developer mode"),
        ("Volume mixer", "ms-settings:apps-volume", "sound app volume"),
        ("Airplane mode", "ms-settings:network-airplanemode", "flight mode wireless"),
        ("Data usage", "ms-settings:datausage", "network traffic"),
        ("Nearby sharing", "ms-settings:crossdevice", "share phone link"),
        ("AutoPlay", "ms-settings:autoplay", "usb removable"),
        ("USB", "ms-settings:usb", "devices"),
        ("Pen & Windows Ink", "ms-settings:pen", "stylus"),
        ("Start", "ms-settings:personalization-start", "start menu"),
        ("Video playback", "ms-settings:videoplayback", "hdr"),
        ("Email & accounts", "ms-settings:emailandaccounts", "mail"),
        ("Family", "ms-settings:family-group", "parental"),
        ("Windows Backup", "ms-settings:backup", "onedrive"),
        ("Speech", "ms-settings:speech", "voice"),
        ("Troubleshoot", "ms-settings:troubleshoot", "fix problems"),
        ("Remote Desktop", "ms-settings:remotedesktop", "rdp"),
        ("Projecting to this PC", "ms-settings:project", "miracast"),
        ("Camera privacy", "ms-settings:privacy-webcam", "webcam"),
        ("Microphone privacy", "ms-settings:privacy-microphone", "mic"),
        ("Location", "ms-settings:privacy-location", "gps"),
        ("Search permissions", "ms-settings:search-permissions", "safe search"),
        ("Text size", "ms-settings:easeofaccess-display", "bigger font accessibility"),
        ("Contrast themes", "ms-settings:easeofaccess-highcontrast", "high contrast accessibility"),
        ("Mouse pointer and touch", "ms-settings:easeofaccess-mousepointer", "cursor size accessibility"),
        ("Narrator", "ms-settings:easeofaccess-narrator", "screen reader accessibility"),
        ("Magnifier", "ms-settings:easeofaccess-magnifier", "zoom accessibility"),
    }.Select(p => new SettingsPageItem { Name = p.Name, Uri = p.Uri, Keywords = p.Keys }).ToList();

    /// <summary>Last N files from the Windows Recent folder, resolved on the shell STA thread.</summary>
    public static Task<List<RecentItem>> RecentFilesAsync(int count) => StaWorker.Shell.Invoke(() =>
    {
        var list = new List<RecentItem>();
        try
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            var links = new DirectoryInfo(dir).EnumerateFiles("*.lnk")
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(count * 4).ToList();
            var type = Type.GetTypeFromProgID("WScript.Shell");
            dynamic? wsh = type == null ? null : Activator.CreateInstance(type);
            foreach (var l in links)
            {
                if (list.Count >= count) break;
                try
                {
                    string target = wsh?.CreateShortcut(l.FullName).TargetPath ?? "";
                    if (string.IsNullOrEmpty(target) || !File.Exists(target)) continue; // skip folders and missing files
                    list.Add(new RecentItem { Name = Path.GetFileName(target), LinkPath = l.FullName, Target = target, When = Ago(l.LastWriteTime) });
                }
                catch { }
            }
            if (wsh != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(wsh);
        }
        catch (Exception ex) { Log.Warn($"Recent files failed: {ex.Message}"); }
        return list;
    });

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}m";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours}h";
        return $"{(int)d.TotalDays}d";
    }
}
