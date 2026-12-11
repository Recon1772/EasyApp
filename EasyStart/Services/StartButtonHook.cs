using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;

namespace EasyStart.Services;

/// <summary>
/// "Start button opens EasyStart": a low-level mouse hook (WH_MOUSE_LL) that takes a left click on the taskbar's
/// Start button (every taskbar) and opens this menu instead. Nothing in Windows is changed.
///
/// The hook only sees where clicks land and keeps nothing. A left-button down inside a Start button is swallowed with
/// its up, so the taskbar never sees the click (and the open menu isn't deactivated first, so a second click closes
/// it). Right-click (the Win+X menu), other buttons, clicks elsewhere and synthetic clicks pass untouched.
///
/// Where the buttons are comes from UI Automation (AutomationId "StartButton"), read on a worker thread and kept
/// relative to its taskbar window, so a moving or auto-hiding taskbar needs no new read. It is read again when the
/// taskbar windows change (Explorer restart, monitors; checked every 3 s), when Windows settings change (alignment),
/// and when a click lands on a taskbar while the last read is over 10 s old (that click goes to Windows).
///
/// The hook runs on its own thread with a message loop; a refused install is retried, and the hook is reinstalled
/// after sleep and unlock (Windows can drop a low-level hook).
/// </summary>
public sealed class StartButtonHook : IDisposable
{
    public enum State { Off, On, Failed }

    /// <summary>A screen rectangle in physical pixels (the hook's coordinates).</summary>
    public readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    public enum Decision { Pass, Open, Swallow }

    public const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;

    /// <summary>
    /// What the hook does with one mouse message (kept free of Windows calls so it can be tested).
    /// <paramref name="swallowUp"/> carries "the next left-up is ours" between calls.
    /// </summary>
    public static Decision Decide(int message, int x, int y, bool injected, IReadOnlyList<Box> buttons, ref bool swallowUp)
    {
        if (message == WM_LBUTTONUP && swallowUp) { swallowUp = false; return Decision.Swallow; }
        if (message != WM_LBUTTONDOWN || injected) return Decision.Pass;
        for (int i = 0; i < buttons.Count; i++)
            if (buttons[i].Contains(x, y)) { swallowUp = true; return Decision.Open; }
        return Decision.Pass;
    }

    /// <summary>A Start button: its taskbar window and its place inside that window.</summary>
    private readonly record struct Button(IntPtr Taskbar, int DX, int DY, int Width, int Height);

    private const int WH_MOUSE_LL = 14, StaleMs = 10_000, CheckMs = 3_000;
    private const uint LLMHF_INJECTED = 0x1, WM_QUIT = 0x0012;
    private static readonly int[] RetryDelaysMs = [500, 1000, 2000, 5000, 10000];

    private readonly Action _open;
    private readonly Func<bool> _appHung;
    private readonly LowLevelMouseProc _proc; // a field, so the GC never collects the delegate Windows calls
    private volatile Button[] _buttons = [];
    private string _taskbarPrint = "";
    private long _lastRead; // Environment.TickCount64 of the last UI Automation read
    private int _reading;   // 1 while a read is queued or running
    private bool _swallowUp;
    private int _callbackErrors;

    private Thread? _thread;
    private volatile uint _threadId;
    private readonly ManualResetEventSlim _stop = new();
    private Timer? _check;
    private volatile State _state = State.Off;

    /// <param name="open">Runs on the hook thread; must only post work to the UI thread.</param>
    /// <param name="appHung">True when the UI thread is hung: the click then goes to Windows.</param>
    public StartButtonHook(Action open, Func<bool> appHung)
    {
        _open = open;
        _appHung = appHung;
        _proc = Callback;
    }

    public State Status => _state;

    /// <summary>Starts or stops the hook to match the setting (UI thread).</summary>
    public void Set(bool on)
    {
        if (on == (_thread != null)) return;
        if (on) Start(); else Stop();
    }

    private void Start()
    {
        _stop.Reset();
        QueueRead();
        _thread = new Thread(HookThread) { IsBackground = true, Name = "StartButtonHook", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _check = new Timer(_ => { if (TaskbarPrint() != _taskbarPrint) QueueRead(); }, null, CheckMs, CheckMs);
        SystemEvents.UserPreferenceChanged += OnSettingChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void Stop()
    {
        SystemEvents.UserPreferenceChanged -= OnSettingChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _check?.Dispose();
        _check = null;
        var thread = _thread;
        _thread = null;
        if (thread == null) return;
        _stop.Set();
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        if (!thread.Join(2000)) Log.Warn("Start button hook thread still running 2 s after stop");
        _state = State.Off;
    }

    public void Dispose() => Stop();

    private void OnSettingChanged(object? s, UserPreferenceChangedEventArgs e) => QueueRead();
    private void OnDisplayChanged(object? s, EventArgs e) => QueueRead();
    private void OnPowerModeChanged(object? s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Reinstall(); }
    private void OnSessionSwitch(object? s, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect) Reinstall();
    }

    /// <summary>Windows may drop a low-level hook across sleep or the lock screen: put a fresh one in.</summary>
    private void Reinstall() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        if (_thread == null) return;
        Stop();
        Start();
    });

    private void HookThread()
    {
        _threadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates this thread's message queue
        int failures = 0;
        IntPtr hook;
        while ((hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0)) == IntPtr.Zero)
        {
            failures++;
            Log.Warn($"Start button hook: SetWindowsHookEx failed (error {Marshal.GetLastWin32Error()}, attempt {failures})");
            _state = State.Failed;
            if (_stop.Wait(RetryDelaysMs[Math.Min(failures, RetryDelaysMs.Length) - 1])) return;
        }
        _state = State.On;
        Log.Info("Start button hook installed");
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnhookWindowsHookEx(hook);
        Log.Info("Start button hook removed");
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && Handle((int)wParam, Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam))) return (IntPtr)1;
        }
        catch (Exception ex)
        {
            // Never let an exception into the hook chain; only the first few are logged.
            if (Interlocked.Increment(ref _callbackErrors) <= 3) Log.Warn("Start button hook callback: " + ex);
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>True = swallow this mouse message.</summary>
    private bool Handle(int msg, MSLLHOOKSTRUCT m)
    {
        if (msg is not (WM_LBUTTONDOWN or WM_LBUTTONUP)) return false;
        var decision = Decide(msg, m.x, m.y, (m.flags & LLMHF_INJECTED) != 0, CurrentBoxes(), ref _swallowUp);
        if (decision == Decision.Open && _appHung())
        {
            _swallowUp = false; // the app could not act on it: let Windows open its Start menu
            return false;
        }
        if (decision == Decision.Open) _open();
        else if (decision == Decision.Pass && msg == WM_LBUTTONDOWN && Environment.TickCount64 - Interlocked.Read(ref _lastRead) > StaleMs && OnTaskbar(m.x, m.y))
            QueueRead(); // maybe the button moved (alignment, new taskbar); this click goes to Windows
        return decision != Decision.Pass;
    }

    /// <summary>The buttons in screen coordinates now (cheap: one GetWindowRect per taskbar, only on a left click).</summary>
    private List<Box> CurrentBoxes()
    {
        var boxes = new List<Box>(2);
        foreach (var b in _buttons)
            if (GetWindowRect(b.Taskbar, out var r))
                boxes.Add(new Box(r.Left + b.DX, r.Top + b.DY, r.Left + b.DX + b.Width, r.Top + b.DY + b.Height));
        return boxes;
    }

    private static bool OnTaskbar(int x, int y)
    {
        var root = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2 /* GA_ROOT */);
        return TaskbarClass(root);
    }

    // ---- reading where the buttons are --------------------------------------------------------------

    private void QueueRead()
    {
        if (Interlocked.Exchange(ref _reading, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Read(); }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                Log.Warn("Start button: could not read the taskbar: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _lastRead, Environment.TickCount64);
                Interlocked.Exchange(ref _reading, 0);
            }
        });
    }

    private void Read()
    {
        string print = TaskbarPrint();
        var found = new List<Button>();
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton");
        foreach (var taskbar in Taskbars())
        {
            if (!GetWindowRect(taskbar, out var tr)) continue;
            var button = AutomationElement.FromHandle(taskbar).FindFirst(TreeScope.Descendants, condition);
            if (button == null) continue;
            var r = button.Current.BoundingRectangle;
            if (r.IsEmpty || r.Width < 1 || r.Height < 1) continue;
            found.Add(new Button(taskbar, (int)r.Left - tr.Left, (int)r.Top - tr.Top, (int)r.Width, (int)r.Height));
        }
        _buttons = found.ToArray();
        _taskbarPrint = print;
        Log.Info($"Start button: found on {found.Count} taskbar(s)");
    }

    private static List<IntPtr> Taskbars()
    {
        var list = new List<IntPtr>();
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero) list.Add(h);
        }
        return list;
    }

    /// <summary>Which taskbar windows exist and their sizes: when this changes, the buttons are read again.</summary>
    private static string TaskbarPrint()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var h in Taskbars())
            if (GetWindowRect(h, out var r)) sb.Append(h).Append(':').Append(r.Right - r.Left).Append('x').Append(r.Bottom - r.Top).Append(';');
        return sb.ToString();
    }

    private static bool TaskbarClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var sb = new System.Text.StringBuilder(32);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    // ---- Native ---------------------------------------------------------------------------------------

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessage(out MSG m, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
}
