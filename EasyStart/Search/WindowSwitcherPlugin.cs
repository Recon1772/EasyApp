using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using EasyStart.Interop;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>An open top-level window, as Alt+Tab would show it.</summary>
public sealed record OpenWindow(IntPtr Handle, string Title, string AppName, string? ExePath);

/// <summary>
/// Lists open windows, searchable by title or app name; picking one brings it to the front (restoring
/// it if minimised). The list is taken in the background each time the menu opens, not per key press.
/// </summary>
public sealed class WindowSwitcherPlugin : ISearchPlugin
{
    public const string PluginId = "windows";

    private static readonly ConcurrentDictionary<string, string> AppNames = new(StringComparer.OrdinalIgnoreCase);
    private static Task<List<OpenWindow>>? _snapshot;

    public string Id => PluginId;
    public string Name => "Open windows";
    public string Description => "Switches to an open window, found by its title or app name.";
    public string? DefaultPrefix => "@";
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => false;

    /// <summary>Takes a fresh list in the background (called when the menu opens).</summary>
    public static void Refresh() => _snapshot = Task.Run(List);

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        List<OpenWindow> windows;
        try { windows = (_snapshot ??= Task.Run(List)).Result; } // usually finished long before the first key press
        catch (Exception ex) { Log.Warn($"Listing windows failed: {ex.Message}"); yield break; }

        if (prefixed && windows.Count == 0) yield return new SearchHit(PluginResult.MakeNotice("No open windows"), 1);
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            int score = text.Length == 0
                ? 900 - i // keep Alt+Tab order (most recently used first)
                : Math.Max(SearchRanker.Score(w.Title, w.AppName, text), Math.Min(SearchRanker.Score(w.AppName, "", text), 900));
            if (score <= 0) continue;
            yield return new SearchHit(new PluginResult
            {
                Name = w.Title,
                Keywords = w.AppName,
                KindText = w.AppName,
                IconPath = w.ExePath,
                GlyphCode = "", // window
                ResultGroup = SearchGroup.Windows,
                Execute = () => Activate(w.Handle),
            }, score);
        }
    }

    /// <summary>Brings the window to the front, restoring it if minimised. False if it has closed since.</summary>
    public static bool Activate(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd)) return false;
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        NativeMethods.ForceForeground(hwnd); // allowed: the menu owns the foreground right now
        return true;
    }

    /// <summary>Visible, unowned, uncloaked windows with a title, top of the Z-order first.</summary>
    public static List<OpenWindow> List()
    {
        var list = new List<OpenWindow>();
        var exeByPid = new Dictionary<uint, string?>();
        var sb = new StringBuilder(512);
        NativeMethods.EnumWindows((h, _) =>
        {
            if (!IsSwitchable(h, sb)) return true;
            int len = NativeMethods.GetWindowTextLength(h);
            if (len == 0) return true;
            sb.Clear().EnsureCapacity(len + 1);
            NativeMethods.GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString();
            if (title.Length == 0) return true;

            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (!exeByPid.TryGetValue(pid, out var exe)) exeByPid[pid] = exe = ExePath(pid);
            // Store apps live inside ApplicationFrameHost; its name and icon would be misleading.
            bool frameHost = exe != null && Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            list.Add(new OpenWindow(h, title, frameHost ? "Windows app" : AppName(exe), frameHost ? null : exe));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static bool IsSwitchable(IntPtr h, StringBuilder sb)
    {
        if (!NativeMethods.IsWindowVisible(h) || NativeMethods.GetWindow(h, NativeMethods.GW_OWNER) != IntPtr.Zero) return false;
        long ex = NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((ex & NativeMethods.WS_EX_TOOLWINDOW) != 0 && (ex & NativeMethods.WS_EX_APPWINDOW) == 0) return false;
        if ((ex & NativeMethods.WS_EX_NOACTIVATE) != 0) return false;
        if (NativeMethods.DwmGetWindowAttribute(h, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        sb.Clear().EnsureCapacity(64);
        NativeMethods.GetClassName(h, sb, sb.Capacity);
        return sb.ToString() != "Progman"; // the desktop
    }

    public static string? ExePath(uint pid)
    {
        IntPtr p = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            var path = new StringBuilder(1024);
            int size = path.Capacity;
            return NativeMethods.QueryFullProcessImageName(p, 0, path, ref size) ? path.ToString() : null;
        }
        finally { NativeMethods.CloseHandle(p); }
    }

    /// <summary>The exe's description ("Google Chrome"), else its file name.</summary>
    private static string AppName(string? exe)
    {
        if (exe == null) return "";
        return AppNames.GetOrAdd(exe, e =>
        {
            try
            {
                string? d = FileVersionInfo.GetVersionInfo(e).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(d)) return d;
            }
            catch { }
            return Path.GetFileNameWithoutExtension(e);
        });
    }
}
