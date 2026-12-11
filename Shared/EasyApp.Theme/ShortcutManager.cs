using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace EasyApp.Theme;

public enum ShortcutKind
{
    /// <summary>System-wide, through RegisterHotKey.</summary>
    Global,
    /// <summary>System-wide, through the keyboard hook: "Win" (a lone press) or a Win combo such as Win+E.</summary>
    Hook,
    /// <summary>Only while the app's window has focus.</summary>
    InApp,
}

public enum ShortcutState { Off, Registered, ViaHook, Refused }

/// <summary>One row of the key→action table.</summary>
public sealed class Shortcut
{
    public required string Id { get; init; }
    /// <summary>What it does, for notices and logs ("Open EasyStart").</summary>
    public required string Name { get; init; }
    /// <summary>"Ctrl+Alt+Space"; in-app gestures may list alternatives with "|". For <see cref="ShortcutKind.Hook"/>, "Win" = a lone Win press.</summary>
    public required string Gesture { get; init; }
    public ShortcutKind Kind { get; init; } = ShortcutKind.InApp;
    public required Action Run { get; init; }
    /// <summary>False = the key is not taken now and goes on to the focused control or Windows.</summary>
    public Func<bool>? CanRun { get; init; }
    /// <summary>Global only: when Windows refuses a combo with Win, the keyboard hook catches it instead.</summary>
    public bool HookIfRefused { get; init; }
    /// <summary>Added to the notice when the key can't be registered (what to do instead).</summary>
    public string Hint { get; init; } = "";
    /// <summary>App data for its focus rules (e.g. the command and its scope).</summary>
    public object? Tag { get; init; }
}

/// <summary>
/// Every shortcut of one app in one table: global keys (RegisterHotKey), hook keys (lone Win, Win+E) and in-app keys.
/// - Global keys are registered on one message-only window on the UI thread (it has the message loop WM_HOTKEY needs).
///   Every result is checked; a refused key shows a notice (<see cref="Problem"/>) once per key instead of failing silently.
/// - Hook keys go to one <see cref="KeyboardHook"/> (retry, watchdog, one thread at a time).
/// - After sleep and after unlocking the PC everything is registered again and the hook reinstalled.
/// - In-app keys come from <see cref="InApp"/> (the app's command list), read at key time, so later changes count.
/// Services own parts of the table by group ("start", "grab", "snap"), so each can update its own keys.
/// </summary>
public sealed class ShortcutManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312, ERROR_HOTKEY_ALREADY_REGISTERED = 1409;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly string _app;
    private readonly Action<string> _info, _warn;
    private readonly Dispatcher _dispatcher;
    private readonly KeyboardHook _hook;
    private readonly Dictionary<string, List<Shortcut>> _groups = new();
    private readonly Dictionary<int, Shortcut> _hotkeys = new(); // RegisterHotKey id -> entry
    private readonly Dictionary<string, (ShortcutState State, string Detail)> _status = new();
    private readonly HashSet<string> _reported = new(); // "id=gesture" already told to the user
    private HwndSource? _window;
    private int _nextId = 0x4E00;
    private bool _systemEvents;
    private string _lastDuplicates = "";
    private long _lastHotkeyTimestamp;

    public ShortcutManager(string app, Action<string> info, Action<string> warn)
    {
        _app = app;
        _info = info;
        _warn = warn;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _hook = new KeyboardHook(a => _dispatcher.BeginInvoke(a), info);
        // If the app freezes, Win (and our Win combos) go back to Windows, so its Start menu still opens.
        uint uiThread = _dispatcher.Invoke(GetCurrentThreadId);
        _hook.AppHung = () => KeyboardHook.IsThreadHung(uiThread);
        _hook.InstallFailed += () => Report(HookEntries().Select(s =>
            $"{s.Name} ({s.Gesture}): Windows refused the keyboard hook, so the key does what Windows normally does. Still retrying every minute.").ToList());
    }

    /// <summary>The app's in-app shortcuts, read at each key press.</summary>
    public Func<IEnumerable<Shortcut>>? InApp { get; set; }

    /// <summary>(title, text) for a tray notice: a key that doesn't work and why. Raised on the UI thread when the app is idle.</summary>
    public event Action<string, string>? Problem;

    public KeyboardHook.State HookState => _hook.Status;

    /// <summary>Stopwatch timestamp of the last global or hook key (for the open-time log).</summary>
    public long LastKeyTimestamp => Math.Max(_lastHotkeyTimestamp, _hook.LastKeyTimestamp);

    /// <summary>The whole table: global, hook and in-app keys.</summary>
    public IEnumerable<Shortcut> Table => _groups.Values.SelectMany(g => g).Concat(InApp?.Invoke() ?? []);

    public (ShortcutState State, string Detail) Status(string id) => _status.TryGetValue(id, out var s) ? s : (ShortcutState.Off, "");

    /// <summary>Replaces the global and hook keys of one group and registers them (UI thread). Empty = remove them.</summary>
    public void Set(string group, IEnumerable<Shortcut> entries)
    {
        Unregister(group);
        var list = entries.Where(e => e.Kind != ShortcutKind.InApp).ToList();
        _groups[group] = list;
        var problems = new List<string>();
        foreach (var s in list) Register(s, problems);
        UpdateHook();
        LogDuplicates();
        if (problems.Count > 0) Report(problems);
        if (list.Count > 0) WatchSystemEvents();
    }

    /// <summary>Runs the first in-app shortcut for this key that is allowed where focus is and can run now. False = not ours.</summary>
    public bool HandleKey(Key key, ModifierKeys mods, Func<Shortcut, bool> allowedHere)
    {
        if (KeyGestures.IsModifier(key) || InApp == null) return false;
        foreach (var s in InApp())
        {
            if (!KeyGestures.Matches(s.Gesture, key, mods) || !allowedHere(s)) continue;
            if (!(s.CanRun?.Invoke() ?? true)) continue;
            s.Run();
            return true;
        }
        return false;
    }

    /// <summary>Registers every global key again and reinstalls the hook (after sleep or unlock).</summary>
    public void Reapply()
    {
        _info("Shortcuts: registering again");
        var problems = new List<string>();
        foreach (var group in _groups.Keys.ToList())
        {
            Unregister(group);
            foreach (var s in _groups[group]) Register(s, problems);
        }
        UpdateHook();
        _hook.Restart();
        if (problems.Count > 0) Report(problems);
    }

    public void Dispose()
    {
        foreach (var group in _groups.Keys.ToList()) Unregister(group);
        _groups.Clear();
        _hook.Stop();
        _window?.Dispose();
        _window = null;
        if (_systemEvents)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _systemEvents = false;
        }
    }

    // ---- Registering ------------------------------------------------------------------------------

    private void Register(Shortcut s, List<string> problems)
    {
        if (s.Kind == ShortcutKind.Hook) { _status[s.Id] = (ShortcutState.ViaHook, ""); return; }
        if (!TryParse(s.Gesture, out uint mods, out int vk))
        {
            SetRefused(s, $"\"{s.Gesture}\" is not a key combination {_app} understands", problems);
            return;
        }
        _window ??= MakeWindow();
        int id = _nextId++;
        if (_nextId > 0xBFFF) _nextId = 0x4E00; // RegisterHotKey ids for apps are 0x0000-0xBFFF
        if (RegisterHotKey(_window.Handle, id, mods | MOD_NOREPEAT, (uint)vk))
        {
            _hotkeys[id] = s;
            _status[s.Id] = (ShortcutState.Registered, "");
            _reported.Remove(s.Id + "=" + s.Gesture);
            return;
        }
        int error = Marshal.GetLastWin32Error();
        if (s.HookIfRefused && (mods & KeyboardHook.MOD_WIN) != 0)
        {
            _info($"Shortcuts: {s.Gesture} ({s.Name}) refused by Windows (error {error}); the keyboard hook handles it");
            _status[s.Id] = (ShortcutState.ViaHook, "");
            return;
        }
        SetRefused(s, error == ERROR_HOTKEY_ALREADY_REGISTERED
            ? $"{s.Gesture} is already used by another app or by Windows"
            : $"Windows refused {s.Gesture} (error {error})", problems);
    }

    private void SetRefused(Shortcut s, string why, List<string> problems)
    {
        _status[s.Id] = (ShortcutState.Refused, why);
        _warn($"Shortcuts: {s.Name}: {why}");
        if (_reported.Add(s.Id + "=" + s.Gesture))
            problems.Add($"{s.Name}: {why}, so it doesn't work." + (s.Hint.Length > 0 ? " " + s.Hint : ""));
    }

    private void Unregister(string group)
    {
        if (!_groups.TryGetValue(group, out var list)) return;
        foreach (var (id, s) in _hotkeys.Where(h => list.Contains(h.Value)).ToList())
        {
            if (_window != null) UnregisterHotKey(_window.Handle, id);
            _hotkeys.Remove(id);
        }
        foreach (var s in list) _status.Remove(s.Id);
    }

    private HwndSource MakeWindow()
    {
        // Message-only window (parent HWND_MESSAGE) on the UI thread, whose loop delivers WM_HOTKEY.
        var w = new HwndSource(new HwndSourceParameters(_app + "Shortcuts") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 });
        w.AddHook(WndProc);
        return w;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _hotkeys.TryGetValue(wParam.ToInt32(), out var s))
        {
            handled = true;
            _lastHotkeyTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            if (s.CanRun?.Invoke() ?? true) s.Run();
        }
        return IntPtr.Zero;
    }

    private IEnumerable<Shortcut> HookEntries() => _groups.Values.SelectMany(g => g).Where(s => Status(s.Id).State == ShortcutState.ViaHook);

    /// <summary>Gives the hook the lone-Win action and the Win combos it must catch; it runs only while it has any.</summary>
    private void UpdateHook()
    {
        Action? lone = null;
        var combos = new List<KeyboardHook.Combo>();
        foreach (var s in HookEntries())
        {
            var entry = s;
            Action run = () => { if (entry.CanRun?.Invoke() ?? true) entry.Run(); };
            if (s.Gesture.Trim().Equals("Win", StringComparison.OrdinalIgnoreCase)) lone ??= run;
            else if (TryParse(s.Gesture, out uint mods, out int vk) && (mods & KeyboardHook.MOD_WIN) != 0)
                combos.Add(new KeyboardHook.Combo(mods & ~KeyboardHook.MOD_WIN, vk, run));
            else _warn($"Shortcuts: {s.Gesture} ({s.Name}) has no Win key, so the keyboard hook can't catch it");
        }
        _hook.Configure(lone, combos.ToArray());
    }

    /// <summary>Logs a key that two entries share (e.g. an in-app binding that a global key would eat).</summary>
    private void LogDuplicates()
    {
        var dupes = Table
            .SelectMany(s => s.Gesture.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(g => (Key: KeyGestures.Normalize(g), s.Name)))
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(x => x.Name))}");
        string text = string.Join("; ", dupes);
        if (text == _lastDuplicates) return;
        _lastDuplicates = text;
        if (text.Length > 0) _warn("Shortcuts: keys used twice (the first one wins): " + text);
    }

    private void Report(List<string> lines)
    {
        if (lines.Count == 0) return;
        // At startup this can run before the tray icon exists, so the notice waits until the app is idle.
        _dispatcher.BeginInvoke(() => Problem?.Invoke(lines.Count == 1 ? "SHORTCUT NOT WORKING" : "SHORTCUTS NOT WORKING", string.Join("\n", lines)),
            DispatcherPriority.ApplicationIdle);
    }

    private void WatchSystemEvents()
    {
        if (_systemEvents) return;
        _systemEvents = true;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _dispatcher.BeginInvoke(Reapply);
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            _dispatcher.BeginInvoke(Reapply);
    }

    // ---- Parsing ----------------------------------------------------------------------------------

    /// <summary>
    /// "Win+Space", "Ctrl+Alt+Space" → RegisterHotKey modifiers (MOD_*) and virtual key. False for "Off", empty text,
    /// a key with no modifier, or text that isn't a key combination.
    /// </summary>
    public static bool TryParse(string? text, out uint mods, out int vk)
    {
        mods = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("Off", StringComparison.OrdinalIgnoreCase)) return false;
        if (!KeyGestures.TryParse(text, out var key, out var m)) return false;
        if (m.HasFlag(ModifierKeys.Alt)) mods |= KeyboardHook.MOD_ALT;
        if (m.HasFlag(ModifierKeys.Control)) mods |= KeyboardHook.MOD_CONTROL;
        if (m.HasFlag(ModifierKeys.Shift)) mods |= KeyboardHook.MOD_SHIFT;
        if (m.HasFlag(ModifierKeys.Windows)) mods |= KeyboardHook.MOD_WIN;
        vk = KeyInterop.VirtualKeyFromKey(key);
        return vk != 0 && mods != 0;
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
