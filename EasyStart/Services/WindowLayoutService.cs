using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using EasyStart.Interop;
using EasyStart.Search;
using static EasyStart.Interop.NativeMethods;

namespace EasyStart.Services;

/// <summary>
/// Where a workspace window goes: a monitor (device name) and a rectangle as fractions of that
/// monitor's work area, so it survives resolution and scaling changes.
/// </summary>
public sealed class WindowSpot
{
    public string Monitor { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 0.5;
    public double H { get; set; } = 0.5;
    public bool Maximized { get; set; }
}

/// <summary>A snap layout: columns (widths in percent) and how many equal rows each column has.</summary>
public sealed class SnapLayout
{
    public string Name { get; set; } = "";
    public List<int> Columns { get; set; } = new();
    public List<int> Rows { get; set; } = new();
}

/// <summary>A rectangle in physical pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
}

/// <summary>A rectangle as fractions (0..1) of a work area.</summary>
public readonly record struct Zone(double X, double Y, double W, double H);

public sealed record MonitorArea(string Device, PixelRect Work, bool Primary);

/// <summary>Saving and restoring window spots, snap layouts and their global hotkeys.</summary>
public static class WindowLayoutService
{
    private const uint MonitorNearest = 2;
    private const int MinSize = 120;

    // ---- Pure maths (tested) ---------------------------------------------------------------

    /// <summary>The monitor the spot was saved on, else the main one (missing monitor), else any.</summary>
    public static MonitorArea MonitorFor(WindowSpot s, IReadOnlyList<MonitorArea> monitors) =>
        monitors.FirstOrDefault(m => string.Equals(m.Device, s.Monitor, StringComparison.OrdinalIgnoreCase))
        ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];

    /// <summary>The spot in pixels on <paramref name="m"/>, kept on screen and at least a small size.</summary>
    public static PixelRect ToPixels(WindowSpot s, MonitorArea m)
    {
        var a = m.Work;
        int w = Math.Clamp((int)Math.Round(s.W * a.W), Math.Min(MinSize, a.W), a.W + 40);
        int h = Math.Clamp((int)Math.Round(s.H * a.H), Math.Min(MinSize, a.H), a.H + 40);
        // Window rectangles include a few invisible border pixels, so allow a little overhang.
        int x = Math.Clamp(a.X + (int)Math.Round(s.X * a.W), a.X - 40, Math.Max(a.X - 40, a.Right - MinSize));
        int y = Math.Clamp(a.Y + (int)Math.Round(s.Y * a.H), a.Y - 10, Math.Max(a.Y - 10, a.Bottom - MinSize));
        return new PixelRect(x, y, w, h);
    }

    public static WindowSpot FromPixels(PixelRect r, MonitorArea m, bool maximized)
    {
        var a = m.Work;
        if (maximized || a.W <= 0 || a.H <= 0) return new WindowSpot { Monitor = m.Device, X = 0, Y = 0, W = 1, H = 1, Maximized = maximized };
        return new WindowSpot
        {
            Monitor = m.Device,
            X = Math.Round((r.X - a.X) / (double)a.W, 4),
            Y = Math.Round((r.Y - a.Y) / (double)a.H, 4),
            W = Math.Round(r.W / (double)a.W, 4),
            H = Math.Round(r.H / (double)a.H, 4),
        };
    }

    /// <summary>The zones of a layout, column by column, top to bottom (zone 1 is top left).</summary>
    public static List<Zone> Zones(SnapLayout l)
    {
        var zones = new List<Zone>();
        double total = l.Columns.Sum();
        if (total <= 0) return zones;
        double x = 0;
        for (int c = 0; c < l.Columns.Count; c++)
        {
            double w = l.Columns[c] / total;
            int rows = c < l.Rows.Count ? Math.Max(1, l.Rows[c]) : 1;
            for (int r = 0; r < rows; r++) zones.Add(new Zone(x, r / (double)rows, w, 1.0 / rows));
            x += w;
        }
        return zones;
    }

    /// <summary>A zone in pixels inside a work area.</summary>
    public static PixelRect ZoneToPixels(Zone z, PixelRect work)
    {
        int x = work.X + (int)Math.Round(z.X * work.W), y = work.Y + (int)Math.Round(z.Y * work.H);
        int r = work.X + (int)Math.Round((z.X + z.W) * work.W), b = work.Y + (int)Math.Round((z.Y + z.H) * work.H);
        return new PixelRect(x, y, r - x, b - y);
    }

    /// <summary>"60 40", "60/40" or "60, 40" → [60, 40]. Null when a part isn't a whole number.</summary>
    public static List<int>? ParseNumbers(string text)
    {
        var parts = text.Split(new[] { ' ', ',', '/', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<int>();
        foreach (var p in parts)
        {
            if (!int.TryParse(p.Trim().TrimEnd('%'), out int n)) return null;
            list.Add(n);
        }
        return list;
    }

    /// <summary>Why these columns and rows can't make a layout, or null.</summary>
    public static string? LayoutProblem(List<int>? columns, List<int>? rows)
    {
        if (columns == null || columns.Count == 0) return "Type column widths, for example 60 40.";
        if (columns.Count > 6) return "Use at most 6 columns.";
        if (columns.Any(c => c < 5 || c > 95) && columns.Count > 1) return "Each column needs a width from 5 to 95.";
        if (rows == null) return "Type the rows in each column as numbers, for example 1 2.";
        if (rows.Count > columns.Count) return "There are more row numbers than columns.";
        if (rows.Any(r => r < 1 || r > 4)) return "Each column can have 1 to 4 rows.";
        return null;
    }

    public static List<SnapLayout> DefaultLayouts() => new()
    {
        new() { Name = "Halves", Columns = { 50, 50 }, Rows = { 1, 1 } },
        new() { Name = "60 / 40", Columns = { 60, 40 }, Rows = { 1, 1 } },
        new() { Name = "Three columns", Columns = { 33, 34, 33 }, Rows = { 1, 1, 1 } },
        new() { Name = "Big left, two right", Columns = { 60, 40 }, Rows = { 1, 2 } },
        new() { Name = "Grid 2×2", Columns = { 50, 50 }, Rows = { 2, 2 } },
    };

    /// <summary>Makes loaded or imported layouts and spots consistent. Null (first run) gets the default layouts.</summary>
    public static void Normalize(AppConfig c)
    {
        c.SnapLayouts ??= DefaultLayouts();
        c.SnapLayouts.RemoveAll(l => l == null || string.IsNullOrWhiteSpace(l.Name));
        foreach (var l in c.SnapLayouts)
        {
            l.Name = l.Name.Trim();
            l.Columns = (l.Columns ?? new()).Where(n => n > 0).Take(6).ToList();
            if (l.Columns.Count == 0) l.Columns.Add(100);
            l.Rows = (l.Rows ?? new()).Take(l.Columns.Count).Select(r => Math.Clamp(r, 1, 4)).ToList();
            while (l.Rows.Count < l.Columns.Count) l.Rows.Add(1);
        }
        c.SnapLayouts = c.SnapLayouts.DistinctBy(l => l.Name.ToLowerInvariant()).ToList();
        c.ActiveSnapLayout ??= "";
        foreach (var item in c.Workspaces.SelectMany(w => w.Items))
        {
            if (item.Window is not { } s) continue;
            s.Monitor ??= "";
            s.X = Clean(s.X, -0.1, 1); s.Y = Clean(s.Y, -0.1, 1);
            s.W = Clean(s.W, 0.05, 1.1); s.H = Clean(s.H, 0.05, 1.1);
        }
    }

    private static double Clean(double v, double min, double max) => double.IsFinite(v) ? Math.Clamp(v, min, max) : min;

    /// <summary>The layout the snap keys use: the chosen one, else the first.</summary>
    public static SnapLayout? Active
    {
        get
        {
            var all = ConfigService.Current.SnapLayouts ?? new();
            return all.FirstOrDefault(l => l.Name == ConfigService.Current.ActiveSnapLayout) ?? all.FirstOrDefault();
        }
    }

    // ---- Monitors and windows --------------------------------------------------------------

    public static List<MonitorArea> Monitors()
    {
        var list = new List<MonitorArea>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (mon, _, _, _) =>
        {
            if (Info(mon) is { } m) list.Add(m);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static MonitorArea? Info(IntPtr mon)
    {
        var mi = new MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfoEx(mon, ref mi)) return null;
        var w = mi.rcWork;
        return new MonitorArea(mi.szDevice ?? "", new PixelRect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top), (mi.dwFlags & MONITORINFOF_PRIMARY) != 0);
    }

    /// <summary>Where the window is now, or null when it is minimised or gone.</summary>
    public static WindowSpot? SpotOf(IntPtr hwnd)
    {
        if (!IsWindow(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var r)) return null;
        if (Info(MonitorFromWindow(hwnd, MonitorNearest)) is not { } m) return null;
        return FromPixels(new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), m, IsZoomed(hwnd));
    }

    /// <summary>Moves a window to its saved spot (the main monitor when that monitor is gone).</summary>
    public static void Place(IntPtr hwnd, WindowSpot spot)
    {
        var monitors = Monitors();
        if (monitors.Count == 0 || !IsWindow(hwnd)) return;
        var m = MonitorFor(spot, monitors);
        if (!string.Equals(m.Device, spot.Monitor, StringComparison.OrdinalIgnoreCase))
            Log.Info($"Workspace: monitor {spot.Monitor} not found, using {m.Device}");
        if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        MoveTo(hwnd, ToPixels(spot, m));
        if (spot.Maximized) ShowWindow(hwnd, SW_MAXIMIZE);
    }

    private static void MoveTo(IntPtr hwnd, PixelRect r)
    {
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE;
        if (!SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.W, r.H, flags))
        {
            Log.Warn($"Moving a window failed (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}); it may run as administrator");
            return;
        }
        // Moving onto a monitor with other scaling makes the window resize itself: set it again.
        SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.W, r.H, flags);
    }

    /// <summary>Puts a window into zone <paramref name="index"/> (0-based) of the active layout, on its own monitor.</summary>
    public static bool Snap(IntPtr hwnd, int index)
    {
        hwnd = GetAncestor(hwnd, GA_ROOT);
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow() || !IsSnappable(hwnd)) return false;
        if (Active is not { } layout) return false;
        var zones = Zones(layout);
        if (index < 0 || index >= zones.Count) return false;
        if (Info(MonitorFromWindow(hwnd, MonitorNearest)) is not { } m) return false;
        if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        var z = ZoneToPixels(zones[index], m.Work);
        // The visible frame is smaller than the window rectangle (invisible resize borders): make the frame fill the zone.
        if (GetWindowRect(hwnd, out var wr) && DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT fr, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0)
        {
            int l = fr.Left - wr.Left, t = fr.Top - wr.Top, r = wr.Right - fr.Right, b = wr.Bottom - fr.Bottom;
            if (l is >= 0 and < 40 && t is >= 0 and < 40 && r is >= 0 and < 40 && b is >= 0 and < 40)
                z = new PixelRect(z.X - l, z.Y - t, z.W + l + r, z.H + t + b);
        }
        MoveTo(hwnd, z);
        return true;
    }

    private static bool IsSnappable(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd)) return false;
        var sb = new StringBuilder(64);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    /// <summary>A top-level app window (not a splash screen, tooltip or owned dialog) that is on screen.</summary>
    public static bool IsAppWindow(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero || GetAncestor(hwnd, GA_ROOT) != hwnd) return false;
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((style & (WS_CAPTION | WS_THICKFRAME)) == 0) return false; // splash screens have neither
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
        return !(DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0);
    }

    // ---- Snap hotkeys (Win+Ctrl+Alt+1…9) -------------------------------------------------

    /// <summary>Set by the main window: windows the snap keys leave alone (the menu itself).</summary>
    public static Func<IntPtr, bool>? IsExcluded { get; set; }

    /// <summary>Puts the snap keys in the shortcut table to match config "snapHotkeys".</summary>
    public static void ApplyHotkeys()
    {
        var list = new List<EasyApp.Theme.Shortcut>();
        if (ConfigService.Current.SnapHotkeys)
            for (int i = 0; i < 9; i++)
            {
                int zone = i;
                list.Add(new EasyApp.Theme.Shortcut
                {
                    Id = $"snap.{i + 1}", Name = $"Snap to zone {i + 1}", Gesture = $"Win+Ctrl+Alt+{i + 1}", Kind = EasyApp.Theme.ShortcutKind.Global,
                    Run = () => SnapForeground(zone), Hint = "Snap keys can be turned off in the Layouts window.",
                });
            }
        HotkeyService.Manager.Set("snap", list);
    }

    /// <summary>True when all nine snap keys are registered.</summary>
    public static bool HotkeysWork => Enumerable.Range(1, 9).All(i => HotkeyService.Manager.Status($"snap.{i}").State == EasyApp.Theme.ShortcutState.Registered);

    /// <summary>Snaps the window in front (not the menu) into a zone of the active layout.</summary>
    public static void SnapForeground(int index)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || IsExcluded?.Invoke(fg) == true) return;
        if (!Snap(fg, index)) Log.Info($"Snap to zone {index + 1}: nothing to snap (no such zone, or the desktop)");
    }
}

/// <summary>
/// Places the windows of apps a workspace just started. Window events (shown, uncloaked, brought to
/// the front) are hooked only while there are windows to wait for, at most <see cref="Timeout"/>;
/// nothing polls. A new window belongs to an item when it comes from the process that was started
/// or matches the item's app (exe path or AppUserModelID).
/// </summary>
public sealed class LaunchWatcher
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static LaunchWatcher? _current;

    private sealed class Pending(WorkspaceItem item)
    {
        public WorkspaceItem Item { get; } = item;
        public uint? Pid { get; set; }
    }

    private readonly List<Pending> _pending;
    private readonly HashSet<IntPtr> _known;
    private readonly NativeMethods.WinEventDelegate _proc; // kept in a field so the GC never collects it
    private readonly List<IntPtr> _hooks = new();
    private readonly DispatcherTimer _timeout;

    private LaunchWatcher(IEnumerable<WorkspaceItem> items, IEnumerable<IntPtr> existing)
    {
        _pending = items.Select(i => new Pending(i)).ToList();
        _known = existing.ToHashSet();
        _proc = OnEvent;
        foreach (uint e in new[] { NativeMethods.EVENT_OBJECT_SHOW, NativeMethods.EVENT_OBJECT_UNCLOAKED, NativeMethods.EVENT_SYSTEM_FOREGROUND })
        {
            var h = NativeMethods.SetWinEventHook(e, e, IntPtr.Zero, _proc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
            if (h != IntPtr.Zero) _hooks.Add(h);
        }
        _timeout = new DispatcherTimer { Interval = Timeout };
        _timeout.Tick += (_, _) => Stop();
        _timeout.Start();
    }

    /// <summary>Starts waiting for these items' windows (before they are started, so no window is missed). Stops an earlier wait.</summary>
    public static LaunchWatcher Begin(IEnumerable<WorkspaceItem> items, IEnumerable<IntPtr> existing)
    {
        _current?.Stop();
        return _current = new LaunchWatcher(items, existing);
    }

    /// <summary>Tells the watcher which process was started for an item (when the shell reports one).</summary>
    public void Started(WorkspaceItem item, Process? process)
    {
        var p = _pending.FirstOrDefault(x => x.Item == item);
        if (p == null) return;
        try { p.Pid = process is { HasExited: false } ? (uint)process.Id : null; } catch { }
        process?.Dispose();
    }

    /// <summary>An item that won't start (no window will come).</summary>
    public void Forget(WorkspaceItem item)
    {
        _pending.RemoveAll(x => x.Item == item);
        if (_pending.Count == 0) Stop();
    }

    private void OnEvent(IntPtr hook, uint type, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (idObject != NativeMethods.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero || _pending.Count == 0) return;
            if (_known.Contains(hwnd) || !WindowLayoutService.IsAppWindow(hwnd)) return;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            var win = WorkspaceService.Describe(hwnd, pid, WindowSwitcherPlugin.ExePath(pid));
            var p = _pending.FirstOrDefault(x => x.Pid == pid) ?? _pending.FirstOrDefault(x => WorkspaceService.Matches(x.Item, win.Exe, win.AppId));
            if (p == null) return;
            _known.Add(hwnd);
            _pending.Remove(p);
            Log.Info($"Workspace: window of {p.Item.Target} appeared");
            if (p.Item.Window is { } spot) PlaceSoon(hwnd, spot);
            if (_pending.Count == 0) Stop();
        }
        catch (Exception ex) { Log.Warn($"Workspace window event failed: {ex.Message}"); }
    }

    /// <summary>Places now and once more a moment later: some apps move their window to their own saved spot right after showing it.</summary>
    private static void PlaceSoon(IntPtr hwnd, WindowSpot spot)
    {
        WindowLayoutService.Place(hwnd, spot);
        var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        again.Tick += (_, _) => { again.Stop(); WindowLayoutService.Place(hwnd, spot); };
        again.Start();
    }

    private void Stop()
    {
        _timeout.Stop();
        foreach (var h in _hooks) NativeMethods.UnhookWinEvent(h);
        _hooks.Clear();
        foreach (var p in _pending) Log.Info($"Workspace: no window from {p.Item.Target} within {Timeout.TotalSeconds:0} s; left where Windows put it");
        _pending.Clear();
        if (_current == this) _current = null;
    }
}
