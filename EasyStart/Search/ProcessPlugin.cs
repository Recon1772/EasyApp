using System.Diagnostics;
using System.Runtime.InteropServices;
using EasyStart.Interop;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>A running app as the process search shows it: all processes of one exe together.</summary>
public sealed record RunningApp(string Name, string ProcessName, string? ExePath, IReadOnlyList<int> ProcessIds, long Memory, bool HasWindow);

/// <summary>Pure rules of the process search (unit tested).</summary>
public static class ProcessSearch
{
    /// <summary>
    /// Windows processes that are never listed or ended, whatever the query: ending one logs the user
    /// off, crashes Windows or breaks the desktop until restart. Checked again just before ending.
    /// </summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "secure system", "memory compression", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "lsaiso", "lsm", "svchost", "dwm", "fontdrvhost", "sihost", "ctfmon", "conhost",
        "taskhostw", "spoolsv", "msmpeng", "nissrv", "securityhealthservice", "sgrmbroker", "wudfhost", "dashost",
        "audiodg", "searchindexer", "runtimebroker", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "lockapp", "logonui", "userinit", "dllhost", "wmiprvse", "vmmem", "vmcompute", "mpdefendercoreservice",
    };

    public static bool IsProtected(string processName) => Protected.Contains(processName);

    /// <summary>"kill chrome" / "end  Teams" → the name typed ("" for "kill " alone); null when the query isn't one.</summary>
    public static string? ParseQuery(string query)
    {
        foreach (var verb in new[] { "kill ", "end " })
            if (query.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) return query[verb.Length..].Trim();
        return null;
    }

    /// <summary>
    /// Restart starts the exe again, so it needs one that can be started directly: not a Store app
    /// (WindowsApps folder, or the ApplicationFrameHost that shows Store apps' windows).
    /// </summary>
    public static bool CanRestart(string? exe, bool hasWindow) =>
        hasWindow && exe != null
        && !exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
        && !Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    public static string FormatMemory(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    /// <summary>Matching apps, best match first, then by memory. An empty name lists the biggest ones.</summary>
    public static List<RunningApp> Match(IEnumerable<RunningApp> apps, string name) =>
        apps.Select(a => (App: a, Score: name.Length == 0 ? 1 : Math.Max(SearchRanker.Score(a.Name, a.ProcessName, name), SearchRanker.Score(a.ProcessName, "", name))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenByDescending(x => x.App.Memory)
            .Select(x => x.App).ToList();
}

/// <summary>
/// "kill chrome" or "end teams" lists matching running apps with their memory; Enter ends one after a
/// confirmation, and apps with a window also get "Restart" (closed politely, then started again).
/// Critical Windows processes, other users' and service processes (session 0) and EasyStart
/// itself are never listed.
/// </summary>
public sealed class ProcessPlugin : ISearchPlugin
{
    public const string PluginId = "processes";
    private const int MaxApps = 15;

    /// <summary>Set by the main window: a confirmation dialog (title, message, button) and an information dialog.</summary>
    public static Func<string, string, string, bool>? Confirm { get; set; }
    public static Action<string, string>? Inform { get; set; }

    public string Id => PluginId;
    public string Name => "Running apps (kill / end)";
    public string Description => "Type kill or end and an app name to end or restart it.";
    public string? DefaultPrefix => null;
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => true;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (ProcessSearch.ParseQuery(text) is not { } name) return Array.Empty<SearchHit>();
        var apps = ProcessSearch.Match(Snapshot(ct), name).Take(MaxApps).ToList();
        if (apps.Count == 0) return new[] { new SearchHit(PluginResult.MakeNotice(name.Length == 0 ? "No apps to end" : $"No running app matches \"{name}\""), 1) };

        var hits = new List<SearchHit>();
        for (int i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            string count = app.ProcessIds.Count == 1 ? "1 process" : $"{app.ProcessIds.Count} processes";
            string kind = $"{ProcessSearch.FormatMemory(app.Memory)} · {count}";
            // Scores stay below an exact match (never "Top result") and keep each app's two rows together.
            hits.Add(new SearchHit(new PluginResult
            {
                Name = "End " + app.Name, KindText = kind, IconPath = app.ExePath, GlyphCode = "",
                ResultGroup = SearchGroup.Processes, Execute = () => End(app),
            }, 990 - 2 * i));
            if (ProcessSearch.CanRestart(app.ExePath, app.HasWindow))
                hits.Add(new SearchHit(new PluginResult
                {
                    Name = "Restart " + app.Name, KindText = kind, IconPath = app.ExePath, GlyphCode = "",
                    ResultGroup = SearchGroup.Processes, Execute = () => Restart(app),
                }, 989 - 2 * i));
        }
        return hits;
    }

    /// <summary>The user's own running apps, grouped by exe, without protected and critical processes.</summary>
    public static List<RunningApp> Snapshot(CancellationToken ct = default)
    {
        int self = Environment.ProcessId;
        int session;
        using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        var windowed = new HashSet<string>(WindowSwitcherPlugin.List().Where(w => w.ExePath != null).Select(w => w.ExePath!), StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, (string Name, string ProcessName, string? Exe, List<int> Ids, long Memory)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (p.Id == self || p.SessionId != session || ProcessSearch.IsProtected(p.ProcessName)) continue;
                    if (!CanEnd(p.Id, out string? exe)) continue;
                    string key = exe ?? p.ProcessName;
                    if (!groups.TryGetValue(key, out var g))
                        g = (AppName(exe, p.ProcessName), p.ProcessName, exe, new List<int>(), 0);
                    g.Ids.Add(p.Id);
                    g.Memory += p.WorkingSet64;
                    groups[key] = g;
                }
                catch { } // exited meanwhile
            }
        }
        return groups.Values.Select(g => new RunningApp(g.Name, g.ProcessName, g.Exe, g.Ids, g.Memory, g.Exe != null && windowed.Contains(g.Exe))).ToList();
    }

    /// <summary>False for processes we can't open, and for those Windows marks critical (ending one crashes Windows).</summary>
    private static bool CanEnd(int pid, out string? exe)
    {
        exe = null;
        IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            if (IsProcessCritical(h, out bool critical) && critical) return false;
            exe = WindowSwitcherPlugin.ExePath((uint)pid);
            return true;
        }
        finally { NativeMethods.CloseHandle(h); }
    }

    private static string AppName(string? exe, string processName)
    {
        if (exe != null)
            try { if (FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() is { Length: > 0 } d) return d; } catch { }
        return processName;
    }

    /// <summary>Processes of the app that are still the same ones (a reused process id gets a different name).</summary>
    private static List<Process> StillRunning(RunningApp app)
    {
        var list = new List<Process>();
        foreach (int id in app.ProcessIds)
        {
            try
            {
                var p = Process.GetProcessById(id);
                if (p.ProcessName.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase) && !ProcessSearch.IsProtected(p.ProcessName) && CanEnd(id, out _)) list.Add(p);
                else p.Dispose();
            }
            catch { } // already gone
        }
        return list;
    }

    private static string Describe(RunningApp app) =>
        app.ProcessIds.Count == 1 ? $"{app.Name} uses {ProcessSearch.FormatMemory(app.Memory)}" : $"{app.Name} has {app.ProcessIds.Count} processes using {ProcessSearch.FormatMemory(app.Memory)}";

    private static bool End(RunningApp app)
    {
        if (Confirm?.Invoke("END APP", $"End {app.Name} now? {Describe(app)}. Anything not saved in it is lost.", "End") != true) return false;
        var procs = StillRunning(app);
        int failed = 0;
        foreach (var p in procs)
        {
            using (p)
            {
                try { p.Kill(); }
                catch (Exception ex) { failed++; Log.Warn($"Ending {app.ProcessName} ({p.Id}) failed: {ex.Message}"); }
            }
        }
        Log.Info($"Ended {app.ProcessName}: {procs.Count - failed} of {procs.Count} processes");
        if (failed > 0)
            Inform?.Invoke("END APP", $"{failed} of {procs.Count} processes of {app.Name} couldn't be ended. It may run as administrator.");
        return true;
    }

    private static bool Restart(RunningApp app)
    {
        if (Confirm?.Invoke("RESTART APP", $"Restart {app.Name}? It is asked to close (it may ask you to save first), then started again. {Describe(app)}.", "Restart") != true)
            return false;
        var procs = StillRunning(app);
        var ui = System.Windows.Application.Current.Dispatcher;
        Task.Run(() =>
        {
            // Close politely: only windows are asked; nothing is forced.
            foreach (var p in procs) try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
            var deadline = DateTime.UtcNow.AddSeconds(5);
            foreach (var p in procs)
                try { p.WaitForExit((int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds)); } catch { }
            bool closed = procs.All(p => { try { return p.HasExited; } catch { return true; } });
            foreach (var p in procs) p.Dispose();
            ui.BeginInvoke(() =>
            {
                if (!closed)
                {
                    Log.Info($"Restart {app.ProcessName}: it didn't close within 5 s");
                    Inform?.Invoke("RESTART APP", $"{app.Name} didn't close (it may be asking you something). Nothing was forced; close it yourself, or use End.");
                    return;
                }
                try { Process.Start(new ProcessStartInfo(app.ExePath!) { UseShellExecute = true }); Log.Info($"Restarted {app.ProcessName}"); }
                catch (Exception ex)
                {
                    Log.Warn($"Restart {app.ProcessName}: starting failed: {ex.Message}");
                    Inform?.Invoke("RESTART APP", $"{app.Name} closed, but couldn't be started again: {ex.Message}");
                }
            });
        });
        return true;
    }

    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool critical);
}
