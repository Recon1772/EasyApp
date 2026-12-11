using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EasyApp.Theme;

/// <summary>
/// The low-level keyboard hook (WH_KEYBOARD_LL) behind <see cref="ShortcutManager"/>: a lone Win press, and Win
/// combos that <c>RegisterHotKey</c> can't have (Win+E, Win+Space).
///
/// How Start is kept from opening without touching Windows: Windows opens Start when it sees Win-down then Win-up
/// with nothing in between. When we act on a Win press we swallow the real Win-up and re-inject mask key down/up
/// (VK 0xE8, unassigned) + Win-up, so Windows sees "Win + something". Win-down is never blocked and any other key
/// while Win is held makes it a combo, so Win+R, Win+Shift+S etc. pass through untouched.
///
/// The hook runs on its own thread with its own message loop; the callback only reads flags and hands work to
/// <c>post</c>. Windows silently removes a hook whose callback is late (e.g. a long garbage-collection pause), so
/// a watchdog sends a marked probe key every 30 s and reinstalls the hook when the probe never arrives. A refused
/// install is retried (0.5-10 s, then every minute). Only one hook thread ever runs: a new one waits for the old.
///
/// Windows does not pass keys meant for an elevated (admin) window to this hook, so a Win-up can be missed;
/// combos therefore check that Win is really down, not just our flag.
/// </summary>
public sealed class KeyboardHook
{
    public enum State { Off, On, Retrying, Failed }

    /// <summary>A Win combo the hook swallows: extra modifiers (MOD_* without MOD_WIN) + virtual key.</summary>
    public readonly record struct Combo(uint Mods, int Vk, Action Run);

    private const uint WM_QUIT = 0x0012, WM_REINSTALL = 0x8001;
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const uint LLKHF_INJECTED = 0x10;
    internal const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_MASK = 0xE8;
    private static readonly int[] RetryDelaysMs = [500, 1000, 2000, 5000, 10000];
    private const int FailedRetryMs = 60_000, WatchdogMs = 30_000;

    private readonly Action<Action> _post;
    private readonly Action<string> _log;
    private readonly LowLevelKeyboardProc _proc; // a field, so the GC never collects the delegate Windows calls
    private readonly ManualResetEventSlim _probeSeen = new();
    /// <summary>Random per hook: with one shared value, EasyStart's and EasyFile's hooks took each other's probe and both kept reinstalling.</summary>
    private readonly IntPtr _probeMarker = new(Random.Shared.Next(1, int.MaxValue));

    /// <summary>One run of the hook thread. Everything a thread needs is here, so an old thread can never touch a newer one's hook.</summary>
    private sealed class Run
    {
        public Thread Thread = null!;
        public volatile uint ThreadId;
        public readonly ManualResetEventSlim Ready = new(), Stop = new();
    }

    private Run? _run;
    private Timer? _watchdog;
    private volatile State _state = State.Off;

    // What the callback acts on (swapped whole from the UI thread).
    private volatile Action? _loneWin;
    private volatile Combo[] _combos = [];

    // Per-press state, only touched on the hook thread.
    private bool _winDown, _combo, _needMask;
    private int _swallowedVk;

    /// <summary>Raised (through post) once when installing keeps failing; retries go on every minute.</summary>
    public event Action? InstallFailed;

    public KeyboardHook(Action<Action> post, Action<string> log)
    {
        _post = post;
        _log = log;
        _proc = Callback;
    }

    public State Status => _run == null ? State.Off : _state;

    /// <summary>
    /// Asked on the hook thread before a key is taken. True = the app is frozen and could not act on it, so the key
    /// goes to Windows instead (lone Win opens the Windows Start menu).
    /// </summary>
    public Func<bool>? AppHung { get; set; }

    private bool IsAppHung()
    {
        if (AppHung?.Invoke() != true) return false;
        // Runs once the app reads messages again (if it ever does).
        _post(() => _log("App was not responding: a Win key went to Windows instead"));
        return true;
    }

    /// <summary>True when a top-level window of this thread is hung (Windows' own rule: no messages read for about 5 s).</summary>
    public static bool IsThreadHung(uint threadId)
    {
        bool hung = false;
        EnumThreadWindows(threadId, (h, _) => { hung = IsHungAppWindow(h); return !hung; }, IntPtr.Zero);
        return hung;
    }

    /// <summary>Sets what the hook does and starts or stops it to match (UI thread).</summary>
    public void Configure(Action? loneWin, Combo[] combos)
    {
        _loneWin = loneWin;
        _combos = combos;
        if (loneWin != null || combos.Length > 0) Start(); else Stop();
    }

    /// <summary>Removes the hook and installs a fresh one (after sleep or unlock), if it is wanted.</summary>
    public void Restart()
    {
        if (_run == null) return;
        Stop();
        Start();
    }

    public void Stop()
    {
        _watchdog?.Dispose();
        _watchdog = null;
        var run = _run;
        if (run == null) return;
        run.Stop.Set(); // ends a retry wait
        PostThreadMessage(run.ThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); // ends the message loop
        // Normally done at once. The next Start waits for it, so two hooks never run.
        if (!run.Thread.Join(2000)) _log("Keyboard hook thread still running 2 s after stop; the next start waits for it");
        else _run = null;
        _state = State.Off;
    }

    private void Start()
    {
        if (_run is { } old)
        {
            if (!old.Stop.IsSet) return; // already running
            if (!old.Thread.Join(5000)) { _log("Keyboard hook thread did not stop; not installing a second hook"); return; }
            _run = null;
        }
        var run = new Run();
        run.Thread = new Thread(() => HookThread(run)) { IsBackground = true, Name = "KeyboardHook", Priority = ThreadPriority.AboveNormal };
        _run = run;
        run.Thread.Start();
        run.Ready.Wait(2000);
        _watchdog ??= new Timer(_ => CheckAlive(), null, WatchdogMs, WatchdogMs);
    }

    private void HookThread(Run run)
    {
        run.ThreadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates this thread's message queue
        int failures = 0;
        while (!run.Stop.IsSet)
        {
            IntPtr hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                failures++;
                _log($"SetWindowsHookEx failed (error {Marshal.GetLastWin32Error()}, attempt {failures})");
                bool gaveUp = failures > RetryDelaysMs.Length;
                if (failures == RetryDelaysMs.Length + 1) _post(() => InstallFailed?.Invoke());
                _state = gaveUp ? State.Failed : State.Retrying;
                run.Ready.Set();
                run.Stop.Wait(gaveUp ? FailedRetryMs : RetryDelaysMs[failures - 1]);
                continue;
            }

            _log(failures > 0 ? $"Keyboard hook installed after {failures} failed attempt(s)" : "Keyboard hook installed");
            failures = 0;
            _state = State.On;
            run.Ready.Set();

            bool reinstall = PumpMessages();
            UnhookWindowsHookEx(hook); // false (already removed by Windows) is expected after a reinstall request
            _winDown = false;
            if (!reinstall) break;
            _log("Keyboard hook stopped receiving keys (Windows probably removed it); reinstalling");
        }
        _state = State.Off;
        _log("Keyboard hook removed");
    }

    /// <summary>Runs the loop LL hook callbacks are delivered through. True = reinstall requested, false = quit.</summary>
    private static bool PumpMessages()
    {
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.hwnd == IntPtr.Zero && msg.message == WM_REINSTALL) return true;
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        return false;
    }

    /// <summary>Sends the probe key and reinstalls the hook if it never arrives (thread pool, never the UI thread).</summary>
    public void CheckAlive()
    {
        var run = _run;
        if (_state != State.On || run == null || run.Stop.IsSet) return;
        _probeSeen.Reset();
        var probe = Key(VK_MASK, true);
        probe.u.ki.dwExtraInfo = _probeMarker;
        // 0 = input blocked (UIPI, secure desktop such as the lock screen): nothing can be concluded.
        if (SendInput(1, [probe], Marshal.SizeOf<INPUT>()) == 0) return;
        if (_probeSeen.Wait(2000)) return;
        if (_state == State.On && !run.Stop.IsSet) PostThreadMessage(run.ThreadId, WM_REINSTALL, IntPtr.Zero, IntPtr.Zero);
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static bool ModsMatch(uint mods) =>
        ((mods & MOD_CONTROL) != 0) == IsDown(VK_CONTROL) &&
        ((mods & MOD_SHIFT) != 0) == IsDown(VK_SHIFT) &&
        ((mods & MOD_ALT) != 0) == IsDown(VK_MENU);

    private int _callbackErrors;

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && Handle((int)wParam, Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam))) return (IntPtr)1;
        }
        catch (Exception ex)
        {
            // Never let an exception into the hook chain. Logged from the UI thread, and only the first few.
            if (Interlocked.Increment(ref _callbackErrors) <= 3) _post(() => _log("Keyboard hook callback: " + ex));
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>True = swallow this key.</summary>
    private bool Handle(int msg, KBDLLHOOKSTRUCT k)
    {
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool up = msg is WM_KEYUP or WM_SYSKEYUP;
        bool injected = (k.flags & LLKHF_INJECTED) != 0;
        int vk = (int)k.vkCode;
        bool isWin = vk is VK_LWIN or VK_RWIN;

        // Watchdog probe: proves the hook is alive. Swallowed, so nothing else ever sees it.
        if (injected && k.dwExtraInfo == _probeMarker) { _probeSeen.Set(); return true; }
        if (injected) return false; // synthetic input, including our own re-injected keys

        if (isWin && down)
        {
            // Auto-repeat arrives while Win is already down (the async state is the pre-event state here).
            // If Win reads as up, the Win-up was missed (it went to an admin window): a fresh press.
            if (!_winDown || !IsDown(vk))
            {
                _winDown = true;
                _needMask = false;
                _combo = IsDown(VK_CONTROL) || IsDown(VK_SHIFT) || IsDown(VK_MENU); // Ctrl+Win etc. are never "lone"
            }
            return false;
        }
        if (isWin && up && _winDown)
        {
            _winDown = false;
            var lone = !_combo ? _loneWin : null;
            if (lone == null && !_needMask) return false;
            if (!_needMask && IsAppHung()) return false; // nothing of ours was eaten, so Windows may open its Start
            // Swallow the real Win-up and replay it behind a mask key so the shell does not open its Start menu.
            Send(Key(VK_MASK, false), Key(VK_MASK, true), Key(vk, true));
            if (lone != null) { LastKeyTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(); _post(lone); }
            return true;
        }
        if (up && vk == _swallowedVk) { _swallowedVk = 0; return true; } // the up of a key we acted on
        if (!down || !_winDown) return false;

        // Our flag says Win is held. Check that it really is: a Win-up that went to an admin window is never seen.
        if (!IsDown(VK_LWIN) && !IsDown(VK_RWIN)) { _winDown = false; return false; }
        _combo = true; // Win + any other key: a combo, passed on unless it is one of ours
        foreach (var c in _combos)
        {
            if (c.Vk != vk || !ModsMatch(c.Mods)) continue;
            if (IsAppHung()) return false;
            _needMask = true; // we eat this key, so Win-up must be masked too
            _swallowedVk = vk;
            LastKeyTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _post(c.Run);
            return true;
        }
        return false;
    }

    /// <summary>Stopwatch timestamp of the last key the hook acted on (for the open-time log).</summary>
    public long LastKeyTimestamp { get; private set; }

    // ---- Native -------------------------------------------------------------------------------

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi; // present so the union has the right size
        [FieldOffset(0)] public KEYBDINPUT ki;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    private static INPUT Key(int vk, bool up)
    {
        uint flags = up ? 0x2u : 0; // KEYEVENTF_KEYUP
        if (vk is VK_LWIN or VK_RWIN) flags |= 0x1; // KEYEVENTF_EXTENDEDKEY
        return new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, dwFlags = flags } } };
    }

    private static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    private delegate bool EnumThreadWndProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumThreadWindows(uint threadId, EnumThreadWndProc proc, IntPtr lParam);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessage(out MSG m, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
}
