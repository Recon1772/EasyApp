using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using EasyStart.ViewModels;

namespace EasyStart.Services;

/// <summary>
/// Builds the list of installed apps from both Start Menu\Programs folders (per-user and
/// all-users), then adds packaged/Store apps from shell:AppsFolder that have no shortcut.
/// Watches the folders and re-indexes when shortcuts are added or removed.
/// </summary>
public static class AppIndexService
{
    private static readonly string[] Roots =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
    };

    private static readonly string[] Extensions = { ".lnk", ".url", ".appref-ms" };
    private static readonly List<FileSystemWatcher> Watchers = new();
    private static Timer? _debounce;
    private static int _refreshing;

    public static IReadOnlyList<AppEntry> Apps { get; private set; } = Array.Empty<AppEntry>();

    /// <summary>App name -> AppUserModelID, from shell:AppsFolder (shortcut apps included).</summary>
    public static IReadOnlyDictionary<string, string> AppIds { get; private set; } = new Dictionary<string, string>();

    /// <summary>Raised on the UI thread after the index changes.</summary>
    public static event Action? IndexChanged;

    public static void Start()
    {
        _ = RefreshAsync();
        foreach (var root in Roots.Where(Directory.Exists))
        {
            try
            {
                var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, EnableRaisingEvents = true };
                w.Created += (_, _) => ScheduleRefresh();
                w.Deleted += (_, _) => ScheduleRefresh();
                w.Renamed += (_, _) => ScheduleRefresh();
                Watchers.Add(w);
            }
            catch (Exception ex) { Log.Warn($"Cannot watch {root}: {ex.Message}"); }
        }
    }

    private static void ScheduleRefresh()
    {
        _debounce?.Dispose();
        _debounce = new Timer(_ => _ = RefreshAsync(), null, 2000, Timeout.Infinite);
    }

    public static async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try
        {
            var sw = Stopwatch.StartNew();
            var byName = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);

            await Task.Run(() =>
            {
                foreach (var root in Roots)
                    ScanFolder(root, byName);
            });

            // Packaged apps (Calculator, Settings, Store apps...) live only in shell:AppsFolder.
            try
            {
                var shellApps = await StaWorker.Shell.Invoke(EnumerateAppsFolder);
                // Parsing names in shell:AppsFolder are the apps' AppUserModelIDs (jump lists are kept per ID).
                var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, parsing) in shellApps) ids.TryAdd(name, parsing);
                AppIds = ids;
                foreach (var (name, parsing) in shellApps)
                {
                    if (byName.ContainsKey(name) || IsJunk(name)) continue;
                    byName[name] = new AppEntry { Name = name, Target = @"shell:AppsFolder\" + parsing, Folder = "", Keywords = parsing };
                }
            }
            catch (Exception ex) { Log.Warn($"AppsFolder enumeration failed: {ex.Message}"); }

            var list = byName.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Application.Current.Dispatcher.Invoke(() =>
            {
                Apps = list;
                IndexChanged?.Invoke();
            });
            Log.Info($"Indexed {list.Count} apps in {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            Log.Error("App indexing failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private static void ScanFolder(string root, Dictionary<string, AppEntry> byName)
    {
        if (!Directory.Exists(root)) return;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(root, "*", opts).ToList(); }
        catch (Exception ex) { Log.Warn($"Scanning {root} failed: {ex.Message}"); return; }

        foreach (var file in files)
        {
            try
            {
                string ext = Path.GetExtension(file);
                if (!Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileNameWithoutExtension(file);
                if (IsJunk(name) || byName.ContainsKey(name)) continue;
                string rel = Path.GetRelativePath(root, Path.GetDirectoryName(file) ?? root);
                byName[name] = new AppEntry { Name = name, Target = file, Folder = rel == "." ? "" : rel, Keywords = rel };
            }
            catch { /* never fail the whole index on one odd file */ }
        }
    }

    private static bool IsJunk(string name)
    {
        string n = name.ToLowerInvariant();
        return n.Contains("uninstall") || n.StartsWith("readme") || n == "desktop" || n.EndsWith(" help") || n.EndsWith(" website");
    }

    /// <summary>Runs on the shell STA thread. Uses the Shell.Application automation object.</summary>
    private static List<(string Name, string Parsing)> EnumerateAppsFolder()
    {
        var result = new List<(string, string)>();
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return result;
        dynamic? shell = Activator.CreateInstance(type);
        if (shell == null) return result;
        try
        {
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            dynamic items = folder.Items();
            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);
                    string name = item.Name;
                    string path = item.Path;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path) && !path.Contains("://"))
                        result.Add((name, path));
                }
                catch { }
            }
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        return result;
    }

    public static AppEntry? Find(string target) =>
        Apps.FirstOrDefault(a => string.Equals(a.Target, target, StringComparison.OrdinalIgnoreCase));

    public static AppEntry? FindByName(string name) =>
        Apps.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Launches through ShellExecute so shortcuts, URLs and shell: paths all work. "runas" is
    /// the documented verb that shows the UAC prompt; the user cancelling it is error 1223.
    /// </summary>
    public static bool Launch(AppEntry app, bool admin)
    {
        try
        {
            if (!app.IsShellApp && !File.Exists(app.Target))
            {
                Log.Warn($"Shortcut missing: {app.Target}");
                _ = RefreshAsync();
                return false;
            }
            var psi = new ProcessStartInfo(app.Target) { UseShellExecute = true };
            if (admin && app.CanRunAsAdmin) psi.Verb = "runas";
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // UAC cancelled
        }
        catch (Exception ex)
        {
            Log.Error($"Launching {app.Name} failed", ex);
            return false;
        }
    }

    public static void OpenFileLocation(AppEntry app)
    {
        if (app.IsShellApp) return;
        ShellService.SelectInExplorer(app.Target);
    }
}
