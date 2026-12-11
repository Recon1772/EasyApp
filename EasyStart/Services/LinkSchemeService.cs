using Microsoft.Win32;

namespace EasyStart.Services;

/// <summary>
/// Registers easystart:// (this exe) and easyfile:// (EasyFile.exe next to it) for the current user
/// while config "linkScheme" is on (off by default); removes them again when it is turned off. Only keys that
/// point at this copy's folder are removed. The uninstaller removes them too.
/// </summary>
public static class LinkSchemeService
{
    private const string Classes = @"Software\Classes\";

    public static void Apply(bool on)
    {
        if (SafeMode.IsOn) return;
        string? exe = Environment.ProcessPath;
        if (exe == null) return;
        string folder = Path.GetDirectoryName(exe)!;
        string files = Path.Combine(folder, "EasyFile.exe");
        try
        {
            Set("easystart", "URL:EasyStart link", exe, on);
            Set("easyfile", "URL:EasyFile link", files, on && File.Exists(files));
        }
        catch (Exception ex) { Log.Warn("Link schemes: " + ex.Message); }

        void Set(string scheme, string title, string target, bool register)
        {
            string key = Classes + scheme;
            string command = $"\"{target}\" {EasyApp.Common.LinkArgs.Switch} \"%1\"";
            if (register)
            {
                using var k = Registry.CurrentUser.CreateSubKey(key);
                k.SetValue("", title);
                k.SetValue("URL Protocol", "");
                using var cmd = Registry.CurrentUser.CreateSubKey(key + @"\shell\open\command");
                if (cmd.GetValue("") as string != command) { cmd.SetValue("", command); Log.Info($"Registered {scheme}:// links"); }
                return;
            }
            using (var existing = Registry.CurrentUser.OpenSubKey(key + @"\shell\open\command"))
                if (existing?.GetValue("") is not string current || !current.Contains(folder, StringComparison.OrdinalIgnoreCase)) return;
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            Log.Info($"Removed {scheme}:// links");
        }
    }
}
