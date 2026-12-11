using System.Windows;
using EasyApp.Theme;

namespace EasyStart.Services;

/// <summary>
/// EasyStart's shortcuts, all in one <see cref="ShortcutManager"/> table (<see cref="Manager"/>):
/// - group "start": a lone Win press (keyboard hook, see <see cref="KeyboardHook"/>), the fallback key (default
///   Win+Space; RegisterHotKey, caught by the hook if Windows refuses a combo with Win) and Win+E while Files' switch
///   "Open EasyFile instead of File Explorer" is on and this process owns the takeover (<see cref="ExplorerTakeover"/>,
///   which also brings other apps' "Show in folder" to Files). Nothing in Windows is changed for either.
/// - group "grab": the grab text key (<see cref="TextGrabService"/>); group "snap": Win+Ctrl+Alt+1…9 (<see cref="WindowLayoutService"/>).
/// - in-app keys: the command list (<see cref="CommandService"/>).
/// A key Windows refuses gives a tray notice (App wires <see cref="ShortcutManager.Problem"/>). Everything is
/// registered again after sleep and unlock.
///
/// Note: Windows does not pass keys meant for an admin (elevated) window to the hook, so while one is in front the
/// Win key opens the Windows Start menu. A registered fallback key without Win (e.g. Ctrl+Alt+Space) still works.
/// </summary>
public static class HotkeyService
{
    public static readonly ShortcutManager Manager = new("EasyStart", Log.Info, Log.Warn)
    {
        InApp = () => CommandService.AsShortcuts(),
    };

    public static bool Paused { get; private set; }

    /// <summary>Raised on the UI thread when the user asked to open/close the menu.</summary>
    public static event Action? Triggered;

    /// <summary>Stopwatch timestamp of the last key that opened the menu (for the open-time log).</summary>
    public static long LastKeyTimestamp => Manager.LastKeyTimestamp;

    private static AppConfig? _cfg;
    private static bool _takeover, _hasFallback;
    private static string _fallback = "";

    /// <summary>What Settings shows: built from the real state each time it is read.</summary>
    public static string Status
    {
        get
        {
            if (Paused) return "Paused";
            var (state, detail) = Manager.Status("start.fallback");
            bool viaHook = state == ShortcutState.ViaHook;
            string fallback = !_hasFallback ? "off" : state switch
            {
                ShortcutState.Registered => "registered",
                ShortcutState.ViaHook => "via hook",
                _ => "unavailable" + (detail.Length > 0 ? $" ({detail})" : ""),
            };
            return $"Win key: {WinKeyStatus()}; fallback {_fallback}: {fallback}" +
                (viaHook && Manager.HookState != KeyboardHook.State.On ? " (keyboard hook not running)" : "") +
                $"; Start button: {StartButtonStatus()}";
        }
    }

    private static string StartButtonStatus() => _startButton?.Status switch
    {
        StartButtonHook.State.On => "on",
        StartButtonHook.State.Failed => "retrying (Windows refused the mouse hook)",
        _ => "off",
    };

    // "Start button opens EasyStart" (a mouse hook). Its clicks toggle the menu like the Win key.
    private static StartButtonHook? _startButton;
    private static void ApplyStartButton(bool on)
    {
        uint uiThread = GetCurrentThreadId(); // Apply runs on the UI thread
        _startButton ??= new StartButtonHook(
            open: () => Application.Current?.Dispatcher.BeginInvoke(RaiseTriggered),
            appHung: () => KeyboardHook.IsThreadHung(uiThread));
        _startButton.Set(on);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    private static string WinKeyStatus() => !_takeover ? "off" : Manager.HookState switch
    {
        KeyboardHook.State.On => "on",
        KeyboardHook.State.Retrying => "retrying (Windows refused the keyboard hook; trying again)",
        KeyboardHook.State.Failed => "failed (Windows keeps refusing the keyboard hook; retrying every minute)",
        _ => "off (keyboard hook not running)",
    };

    // Files' "Open EasyFile instead of File Explorer" switch (its config.json), kept in memory so a key press never touches the disk.
    private static volatile bool _filesTakeover;
    private static FileSystemWatcher? _fmWatcher;
    private static ExplorerTakeover? _explorer;

    public static void Apply(AppConfig cfg) => Apply(cfg, Paused);

    public static void Apply(AppConfig cfg, bool paused)
    {
        _cfg = cfg;
        Paused = paused;
        _takeover = !paused && cfg.WinKeyTakeover;
        _fallback = cfg.FallbackHotkey;
        _hasFallback = TryParse(cfg.FallbackHotkey, out _, out _);
        LoadFilesTakeover();
        WatchFilesConfig();
        ApplyExplorer();
        SetEntries();
        ApplyStartButton(!paused && cfg.StartButtonTakeover);
        Log.Info("Hotkeys: " + Status);
    }

    /// <summary>Builds the "start" group from the current settings.</summary>
    private static void SetEntries()
    {
        var list = new List<Shortcut>();
        if (!Paused)
        {
            if (_takeover)
                list.Add(new Shortcut { Id = "start.win", Name = "Win key opens EasyStart", Gesture = "Win", Kind = ShortcutKind.Hook, Run = RaiseTriggered });
            if (_hasFallback)
                list.Add(new Shortcut
                {
                    Id = "start.fallback", Name = "Fallback key (opens EasyStart)", Gesture = _fallback, Kind = ShortcutKind.Global,
                    HookIfRefused = true, Run = RaiseTriggered,
                    Hint = "Pick another \"Fallback key\" in Settings > Keyboard. The Win key and the tray icon still open EasyStart.",
                });
            if (_explorer?.IsOwner == true)
                list.Add(new Shortcut { Id = "start.wine", Name = "Win+E opens EasyFile", Gesture = "Win+E", Kind = ShortcutKind.Hook,
                    Run = () => FilesLauncher.Open(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) });
        }
        Manager.Set("start", list);
    }

    private static void RaiseTriggered() => Triggered?.Invoke();

    public static void Shutdown()
    {
        _fmWatcher?.Dispose();
        _fmWatcher = null;
        _explorer?.Dispose();
        _startButton?.Dispose();
        Manager.Dispose();
    }

    private static readonly string FilesConfig = Path.Combine(EasyApp.Common.AppPaths.Roaming("EasyFile"), "config.json");

    /// <summary>Reads Files' "winETakeover" switch into memory (off when the file is missing or unreadable).</summary>
    private static void LoadFilesTakeover()
    {
        bool on = false;
        try
        {
            if (File.Exists(FilesConfig))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FilesConfig));
                on = doc.RootElement.TryGetProperty("winETakeover", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Often a save still in progress; the watcher fires again when it finishes.
            Log.Warn("Files switch: could not read " + FilesConfig + ": " + ex.Message);
            return;
        }
        _filesTakeover = on;
    }

    /// <summary>Follows the switch when Files' settings are saved (inside EasyStart or the standalone app).</summary>
    private static void WatchFilesConfig()
    {
        if (_fmWatcher != null) return;
        try { _fmWatcher = WatchFile(FilesConfig, Reload); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Files switch: could not watch " + FilesConfig + " (tried again on the next settings save or wake): " + ex.Message);
        }
    }

    /// <summary>
    /// Calls <paramref name="changed"/> (on a worker thread) when the file is created, saved or replaced. Its folder is made
    /// when missing (Files never ran), because only an existing folder can be watched.
    /// </summary>
    public static FileSystemWatcher WatchFile(string path, Action changed)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var watcher = new FileSystemWatcher(dir, Path.GetFileName(path));
        watcher.Created += (_, _) => changed();
        watcher.Changed += (_, _) => changed();
        watcher.Renamed += (_, _) => changed();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>Watcher thread: re-read the switch, then update the takeover and keys on the UI thread if it changed.</summary>
    private static void Reload()
    {
        bool before = _filesTakeover;
        LoadFilesTakeover();
        if (_filesTakeover != before && _cfg != null) Application.Current?.Dispatcher.BeginInvoke(() => { ApplyExplorer(); SetEntries(); });
    }

    /// <summary>UI thread: "Show in folder" (and through <see cref="ExplorerTakeover.IsOwner"/> Win+E) follow the switch.</summary>
    private static void ApplyExplorer()
    {
        if (_explorer == null)
        {
            _explorer = new ExplorerTakeover(FilesLauncher.TryOpenFromOtherApp, Log.Info);
            _explorer.OwnerChanged += SetEntries;
        }
        _explorer.Set(_filesTakeover && !Paused);
    }

    /// <summary>Parses strings like "Win+Space" or "Ctrl+Alt+Space" into RegisterHotKey values. "Off" disables.</summary>
    public static bool TryParse(string? text, out uint mods, out int vk) => ShortcutManager.TryParse(text, out mods, out vk);
}
