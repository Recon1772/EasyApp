using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using EasyStart.Interop;
using static EasyStart.Interop.NativeMethods;

namespace EasyStart.Services;

/// <summary>
/// Text expansion: typing a pinned snippet's code (";addr") in any app replaces it with the snippet.
///
/// How typing is seen: a low-level keyboard hook (WH_KEYBOARD_LL), installed only while expansion is
/// on, on its own thread. It only watches: every key typed is passed on unchanged. Each key press is turned
/// into its character (ToUnicodeEx, without touching the keyboard state, so dead keys still work) and
/// added to <see cref="ExpansionBuffer"/>, which keeps the last 32 characters in memory and nothing
/// else. Nothing typed is ever saved or logged.
///
/// Staying alive (same rules as <see cref="EasyApp.Theme.KeyboardHook"/>): a refused hook is retried, a marked
/// probe key every 30 s finds out when Windows silently removed it, and only one hook thread ever runs: a new
/// one waits for the old.
///
/// Pausing: focus and foreground changes (SetWinEventHook, same thread) clear the buffer and pause
/// until a worker has checked the newly focused control: a password box (Win32 ES_PASSWORD or UI
/// Automation IsPassword) or a window of an excluded app keeps it paused. Both are checked again just
/// before a replacement. Windows running as administrator never send keys to this hook at all.
///
/// Replacing: Backspace once per code character, then the snippet typed as Unicode keys, or pasted
/// (and the old clipboard text put back) when it is long or has line breaks. Keys EasyStart sends
/// are marked injected and ignored by the hook.
/// </summary>
public static class TextExpansionService
{
    private const int TypeLimit = 200; // longer snippets are pasted instead of typed

    private const uint WM_REINSTALL = 0x8001;
    private const int VK_PROBE = 0xE8; // unassigned key
    private static readonly int[] RetryDelaysMs = [500, 1000, 2000, 5000, 10000];
    private const int FailedRetryMs = 60_000, WatchdogMs = 30_000;
    private static readonly IntPtr ProbeMarker = new(Random.Shared.Next(1, int.MaxValue)); // random like KeyboardHook's, so each hook takes only its own
    private static readonly ManualResetEventSlim ProbeSeen = new();

    private static readonly LowLevelKeyboardProc KeyProc = KeyCallback; // fields, so the GC never collects the delegates Windows calls
    private static readonly WinEventDelegate FocusProc = FocusCallback;

    /// <summary>One run of the hook thread, so stopping an old one can never touch a newer one.</summary>
    private sealed class Run
    {
        public Thread Thread = null!;
        public volatile uint ThreadId;
        public volatile bool HookOn;
        public readonly ManualResetEventSlim Ready = new(), Stop = new();
    }

    private static Run? _run;
    private static Timer? _watchdog;

    // Hook thread only.
    private static readonly ExpansionBuffer Buffer = new();
    private static readonly byte[] KeyState = new byte[256];
    private static readonly StringBuilder Chars = new(8);
    private static volatile bool _capsLock; // also read from Windows on the UI thread

    // Shared with the UI thread and the focus checker.
    private static volatile bool _paused = true;
    private static volatile string[] _codes = Array.Empty<string>();
    private static int _focusGeneration, _checking;

    public static bool IsRunning => _run is { Stop.IsSet: false };

    /// <summary>Starts or stops watching typing to match config (never in safe mode).</summary>
    public static void Apply()
    {
        bool on = ConfigService.Current.TextExpansion && !SafeMode.IsOn;
        if (on) Start(); else Stop();
    }

    /// <summary>Re-reads the codes of the pinned snippets (they change on the UI thread).</summary>
    public static void RefreshCodes() =>
        _codes = ClipboardService.Store.Entries.Where(e => e.Pinned && e.Code != null).Select(e => e.Code!).ToArray();

    private static void Start()
    {
        if (_run is { } old)
        {
            if (!old.Stop.IsSet) return; // already running
            if (!old.Thread.Join(5000)) { Log.Warn("Text expansion: the old keyboard hook thread did not stop; not starting a second one"); return; }
            _run = null;
        }
        RefreshCodes();
        ReadCapsLock();
        var run = new Run();
        run.Thread = new Thread(() => HookThread(run)) { IsBackground = true, Name = "TextExpansionHook", Priority = ThreadPriority.AboveNormal };
        _run = run;
        run.Thread.Start();
        run.Ready.Wait(2000);
        _watchdog ??= new Timer(_ => CheckAlive(), null, WatchdogMs, WatchdogMs);
    }

    public static void Stop()
    {
        _watchdog?.Dispose();
        _watchdog = null;
        var run = _run;
        if (run == null) return;
        run.Stop.Set(); // ends a retry wait
        PostThreadMessage(run.ThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); // ends the message loop
        // Normally done at once. The next Start waits for it, so two hook threads never run.
        if (run.Thread.Join(2000)) _run = null;
        else Log.Warn("Text expansion: keyboard hook thread still running 2 s after stop; the next start waits for it");
    }

    private static void ReadCapsLock() => _capsLock = (GetKeyState(VK_CAPITAL) & 1) != 0;

    private static void HookThread(Run run)
    {
        run.ThreadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates this thread's message queue
        int failures = 0;
        while (!run.Stop.IsSet)
        {
            IntPtr hook = SetWindowsHookEx(WH_KEYBOARD_LL, KeyProc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                Log.Error($"Text expansion: SetWindowsHookEx failed (error {error}, attempt {++failures})");
                run.Ready.Set();
                run.Stop.Wait(failures > RetryDelaysMs.Length ? FailedRetryMs : RetryDelaysMs[failures - 1]);
                continue;
            }
            failures = 0;
            // Out-of-context events arrive through this thread's message loop, like the key hook.
            IntPtr fg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, FocusProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            IntPtr focus = SetWinEventHook(EVENT_OBJECT_FOCUS, EVENT_OBJECT_FOCUS, IntPtr.Zero, FocusProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            Log.Info("Text expansion on");
            run.HookOn = true;
            run.Ready.Set();
            FocusChanged(); // check whatever has focus now

            bool reinstall = PumpMessages();
            run.HookOn = false;
            UnhookWindowsHookEx(hook); // false (already removed by Windows) is expected after a reinstall request
            if (fg != IntPtr.Zero) UnhookWinEvent(fg);
            if (focus != IntPtr.Zero) UnhookWinEvent(focus);
            Buffer.Clear();
            _paused = true;
            if (!reinstall) break;
            Log.Info("Text expansion: the keyboard hook stopped receiving keys (Windows probably removed it); reinstalling");
            Application.Current?.Dispatcher.BeginInvoke(ReadCapsLock); // a Caps Lock press may have been missed
        }
        Log.Info("Text expansion off");
    }

    /// <summary>Runs the loop the hook callbacks are delivered through. True = reinstall requested, false = quit.</summary>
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

    /// <summary>Sends the probe key and reinstalls the hook if it never arrives (timer thread, never the UI thread).</summary>
    private static void CheckAlive()
    {
        var run = _run;
        if (run is not { HookOn: true } || run.Stop.IsSet) return;
        ProbeSeen.Reset();
        var probe = Key(VK_PROBE, true);
        probe.u.ki.dwExtraInfo = ProbeMarker;
        // 0 = input blocked (UIPI, secure desktop such as the lock screen): nothing can be concluded.
        if (SendInput(1, [probe], Marshal.SizeOf<INPUT>()) == 0) return;
        if (ProbeSeen.Wait(2000)) return;
        if (run.HookOn && !run.Stop.IsSet) PostThreadMessage(run.ThreadId, WM_REINSTALL, IntPtr.Zero, IntPtr.Zero);
    }

    private static void FocusCallback(IntPtr hook, uint type, IntPtr hwnd, int obj, int child, uint thread, uint time) => FocusChanged();

    /// <summary>Hook thread: forget what was typed and pause until the new focus has been checked.</summary>
    private static void FocusChanged()
    {
        Buffer.Clear();
        _paused = true;
        Interlocked.Increment(ref _focusGeneration);
        if (Interlocked.Exchange(ref _checking, 1) == 1) return; // the running check will see the new generation
        ThreadPool.QueueUserWorkItem(_ => CheckFocus());
    }

    /// <summary>Worker: one check at a time, repeated until focus stops changing under it.</summary>
    private static void CheckFocus()
    {
        while (true)
        {
            int gen = Volatile.Read(ref _focusGeneration);
            bool pause = ShouldPause();
            if (gen != Volatile.Read(ref _focusGeneration)) continue;
            _paused = pause;
            Volatile.Write(ref _checking, 0);
            // A change that came in while we finished saw _checking still set: take the work back.
            if (gen == Volatile.Read(ref _focusGeneration) || Interlocked.Exchange(ref _checking, 1) == 1) return;
        }
    }

    private static IntPtr KeyCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                // Watchdog probe: proves the hook is alive. Swallowed, so no app ever sees it.
                if ((k.flags & LLKHF_INJECTED) != 0 && k.dwExtraInfo == ProbeMarker) { ProbeSeen.Set(); return (IntPtr)1; }
                if ((int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN && (k.flags & LLKHF_INJECTED) == 0) OnKey((int)k.vkCode, k.scanCode);
            }
        }
        catch { /* never let an exception into the hook chain */ }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void OnKey(int vk, uint scan)
    {
        if (vk == VK_CAPITAL) { _capsLock = !_capsLock; return; }
        if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5) return; // Shift, Ctrl, Alt alone
        if (_paused) return;
        if (vk == VK_BACK) { Buffer.Backspace(); return; }

        bool ctrl = Down(VK_CONTROL), alt = Down(VK_MENU), win = Down(VK_LWIN) || Down(VK_RWIN);
        // Ctrl or Alt alone, or Win, is a shortcut; Ctrl+Alt together is AltGr and types characters.
        if (win || ctrl != alt) { Buffer.Clear(); return; }

        Array.Clear(KeyState);
        if (Down(VK_SHIFT)) KeyState[VK_SHIFT] = 0x80;
        if (ctrl) KeyState[VK_CONTROL] = 0x80;
        if (alt) KeyState[VK_MENU] = 0x80;
        if (_capsLock) KeyState[VK_CAPITAL] = 0x01;
        IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        Chars.Clear();
        // Flag 4: don't change the keyboard state (Windows 10 1607+), so a dead key still works in the app.
        int n = ToUnicodeEx((uint)vk, scan, KeyState, Chars, Chars.Capacity, 4, layout);
        if (n <= 0) { if (n == 0) Buffer.Clear(); return; } // dead key (<0): wait for the next one; arrows, Enter, Tab, Esc… (0 or control chars) end a word
        string typed = Chars.ToString(0, Math.Min(n, Chars.Length));
        if (typed.Any(char.IsControl)) { Buffer.Clear(); return; }

        if (Buffer.Add(typed, _codes) is { } code)
            Application.Current?.Dispatcher.BeginInvoke(() => Expand(code));
    }

    // ---- Checks (worker threads) ---------------------------------------------------------

    /// <summary>True when the focused control is a password box or the foreground app is excluded.</summary>
    private static bool ShouldPause()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return true;
            uint thread = GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;
            if (IsExcluded(Search.WindowSwitcherPlugin.ExePath(pid))) return true;

            var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            if (GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero)
            {
                var cls = new StringBuilder(64);
                GetClassName(info.hwndFocus, cls, cls.Capacity);
                if (cls.ToString().Contains("EDIT", StringComparison.OrdinalIgnoreCase) &&
                    (GetWindowLongPtr(info.hwndFocus, GWL_STYLE).ToInt64() & ES_PASSWORD) != 0) return true;
            }
            return AutomationElement.FocusedElement?.Current.IsPassword == true;
        }
        catch { return true; } // the control is gone or doesn't answer: can't tell it isn't a password box, so pause
    }

    private static bool IsExcluded(string? exe)
    {
        if (exe == null) return false;
        string name = Path.GetFileName(exe);
        return ConfigService.Current.TextExpansionExcludedApps.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
    }

    // ---- Replacing (UI thread) -------------------------------------------------------------

    private static async void Expand(string code)
    {
        // async void: an error here would reach the global handler without saying what failed.
        try { await ExpandAsync(code); }
        catch (Exception ex) { Log.Error("Text expansion failed", ex); }
    }

    private static async Task ExpandAsync(string code)
    {
        var entry = ClipboardService.Store.Entries.FirstOrDefault(e => e.Pinned && e.Code == code);
        if (entry == null) return;
        // Last check, right before anything is typed.
        if (_paused || await Task.Run(ShouldPause)) return;

        string text = TextExpansion.Expand(entry.Text, DateTime.Now, ReadClipboardText).Replace("\r\n", "\n");
        int erase = new StringInfo(code).LengthInTextElements;
        var keys = new List<INPUT>();
        for (int i = 0; i < erase; i++) { keys.Add(Key(VK_BACK, false)); keys.Add(Key(VK_BACK, true)); }

        if (text.Length <= TypeLimit && !text.Contains('\n'))
        {
            foreach (char c in text) { keys.Add(Unicode(c, false)); keys.Add(Unicode(c, true)); }
            Send(keys.ToArray());
            return;
        }

        // Long or multi-line: paste, then put the user's clipboard text back. A private copy (a password manager's)
        // is not put back: it would return as plain text without its "don't record" marks. Both the snippet and the
        // restored text are marked private, so neither lands in Windows clipboard history (Win+V) or cloud sync:
        // the user typed a code, they didn't copy anything (the old text is already in the history once).
        string? old = ClipboardService.CurrentIsPrivate() ? null : ReadClipboardText();
        Send(keys.ToArray());
        ClipboardService.Paste(text.Replace("\n", Environment.NewLine), keepOutOfHistory: true);
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        t.Tick += (_, _) => { t.Stop(); if (old != null) ClipboardService.Copy(old, keepOutOfHistory: true); };
        t.Start();
    }

    private static string? ReadClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch { return null; }
    }
}
