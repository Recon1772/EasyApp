using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using EasyStart.Services;
using EasyStart.Views;

namespace EasyStart;

public partial class App : Application
{
    private const string MutexName = @"Local\EasyStart.Singleton";
    private const string ShowEventName = @"Local\EasyStart.Show";
    private const string ExitEventName = @"Local\EasyStart.Exit";

    /// <summary>Command-line requests and links handed over by a second copy (same Windows user only).</summary>
    private static readonly string PipeName = EasyApp.Common.InstancePipe.NameFor("EasyStart");
    private readonly CancellationTokenSource _pipeCts = new();

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent, _exitEvent;
    private TrayService? _tray;
    private MainWindow? _main;
    private SettingsWindow? _settings;

    public static new App Current => (App)Application.Current;
    public MainWindow? Menu => _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EasyApp.Theme.UiDefaults.Init(); // layout rounding + button tooltips, before any window exists
        DispatcherUnhandledException += (_, ex) => ex.Handled = OnUiError(ex.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => EasyApp.Common.ErrorGuard.LogFatal(Log.Sink, ex.ExceptionObject, ex.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unobserved task exception", ex.Exception); ex.SetObserved(); };

        // A link start keeps only the link (switches that came with it are ignored, see LinkArgs).
        string[] args = EasyApp.Common.LinkArgs.Clean(e.Args, ExternalRequest.Scheme);

        // Icon Studio command-line modes run headless and never touch the running instance.
        if (args.Any(a => a.Equals("--iconstudio-restore-all", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(IconStudioLauncher.RestoreAll());
            return;
        }
        if (args.Length == 2 && args[0].Equals("--iconstudio-elevated", StringComparison.OrdinalIgnoreCase))
        {
            // Short-lived elevated helper: one protected icon change, then exit.
            Shutdown(IconStudioLauncher.RunElevatedJob(args[1]));
            return;
        }

        // First start after the rename from NothingStart: move settings, logs, registry entries and the logon task.
        EasyApp.Common.RenameMigration.Run(Log.Info);

        bool exitRequest = args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
        bool showRequest = args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase));
        bool safeRequest = args.Any(a => a.Equals(SafeMode.Argument, StringComparison.OrdinalIgnoreCase));
        // "action <id>", "workspace <name>", "search <text>" or a easystart:// link.
        var external = ExternalRequest.Parse(args);
        if (external == null && (args.FirstOrDefault()?.StartsWith(ExternalRequest.Scheme + ":", StringComparison.OrdinalIgnoreCase) == true
                                 || args.FirstOrDefault() is "action" or "workspace" or "search"))
            Log.Warn($"Ignored a malformed command line or link ({string.Join(" ", args).Length} characters)");

        // The safe mode shortcut while EasyStart runs: ask the running copy to exit, then take its place.
        if (safeRequest && !AcquireSingleInstance(false))
        {
            Signal(ExitEventName);
            for (int i = 0; i < 50 && _mutex == null; i++) { Thread.Sleep(100); AcquireSingleInstance(false); }
        }

        if (_mutex == null && !AcquireSingleInstance(exitRequest))
        {
            // Another instance is running: forward the request to it and quit.
            if (external != null && !exitRequest)
            {
                if (!EasyApp.Common.InstancePipe.Send(PipeName, external.ToMessage()))
                    Log.Warn("Could not hand the request to the running EasyStart");
            }
            else Signal(exitRequest ? ExitEventName : ShowEventName);
            Shutdown();
            return;
        }
        if (exitRequest) { Shutdown(); return; }

        ConfigService.Load();
        Log.Info($"EasyStart {typeof(App).Assembly.GetName().Version} starting (elevated: {ShellService.IsElevated})");
        SafeMode.Begin(safeRequest);
        IconService.Greyscale = ConfigService.Current.GreyscaleIcons;
        ThemeService.Initialize();
        EasyApp.Theme.TextScale.Register();

        _main = new MainWindow();
        // Pre-drawing the menu (~370 ms) waits until the tray and the keys are set up, so the Win key works sooner.
        _main.WarmUpAfterIndex();
        Dispatcher.BeginInvoke(_main.Prewarm, DispatcherPriority.Background);

        AppIndexService.Start();
        ClipboardService.Start();
        TextExpansionService.Apply();

        _tray = new TrayService(
            open: () => _main.ShowMenu(),
            settings: OpenSettings,
            setPaused: p => HotkeyService.Apply(ConfigService.Current, p),
            exit: ExitApp);

        FocusTimerService.Notify = (title, text) => _tray?.Notify(title, text);
        StartPlugins();
        if (ConfigService.Current.LinkScheme) LinkSchemeService.Apply(true); // keeps the links pointing at this exe after a move
        FixElevatedTask();
        HotkeyService.Triggered += () => _main.Toggle();
        // Every shortcut Windows refuses (or a keyboard hook it keeps refusing) gives one notice. The shortcut
        // manager registers its keys again after sleep and unlock by itself.
        HotkeyService.Manager.Problem += Notify;
        HotkeyService.Apply(ConfigService.Current, paused: false);

        // The text expansion hook can be dropped across sleep/resume; reinstall it.
        SystemEvents.PowerModeChanged += (_, pe) =>
        {
            if (pe.Mode == PowerModes.Resume)
                Dispatcher.BeginInvoke(() => { TextExpansionService.Stop(); TextExpansionService.Apply(); });
        };

        ListenForSignals();
        EasyApp.Common.InstancePipe.Listen(PipeName, msg =>
        {
            if (ExternalRequest.FromMessage(msg) is { } r) Dispatcher.BeginInvoke(() => _main?.HandleExternal(r));
        }, Log.Warn, _pipeCts.Token);
        Log.Info($"Ready {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:N0} ms after process start (tray, keys, requests)");
        if (external != null)
            Dispatcher.BeginInvoke(() => _main.HandleExternal(external), DispatcherPriority.ApplicationIdle);
        string? search = args.FirstOrDefault(a => a.StartsWith("--search=", StringComparison.OrdinalIgnoreCase))?[9..];
        if (showRequest || search != null)
            Dispatcher.BeginInvoke(() => { _main.ShowMenu(); if (search != null) _main.SetQuery(search); }, DispatcherPriority.ApplicationIdle);
        if (ConfigService.LoadNotice is { } notice)
            Dispatcher.BeginInvoke(() => ConfirmDialog.Info(null, "SETTINGS", notice + $"\n\nDetails are in {Log.LogPath}."), DispatcherPriority.ApplicationIdle);
        if (!SafeMode.IsOn)
            Dispatcher.BeginInvoke(IconStudioLauncher.CheckStoredIcons, DispatcherPriority.ApplicationIdle);
        if (SafeMode.IsOn)
            Dispatcher.BeginInvoke(() => ConfirmDialog.Info(null, "SAFE MODE",
                $"EasyStart started in safe mode because {SafeMode.Reason}.\n\n" +
                "Widgets and search plugins are off until EasyStart is started again normally. Your settings are unchanged.\n\n" +
                $"Details are in {Log.LogPath}. To leave safe mode, choose Exit in the tray menu and start EasyStart again."),
                DispatcherPriority.ApplicationIdle);
    }

    private bool AcquireSingleInstance(bool exitRequest)
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out bool created);
            if (created) return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Mutex owned by an elevated instance: it exists, so we are the second one.
        }
        _mutex?.Dispose();
        _mutex = null;
        return false;
    }

    /// <summary>Lets a replacement instance (e.g. the elevated logon task) start before we exit.</summary>
    public void ReleaseSingleInstance()
    {
        _pipeCts.Cancel();
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
        _showEvent?.Dispose();
        _exitEvent?.Dispose();
    }

    private static void Signal(string name)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var ev)) { ev.Set(); ev.Dispose(); }
        }
        catch (Exception ex) { Log.Warn($"Could not signal running instance: {ex.Message}"); }
    }

    private void ListenForSignals()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        var t = new Thread(() =>
        {
            var handles = new WaitHandle[] { _showEvent, _exitEvent };
            try
            {
                while (true)
                {
                    int which = WaitHandle.WaitAny(handles);
                    if (which == 0) Dispatcher.BeginInvoke(() => _main?.ShowMenu());
                    else { Dispatcher.BeginInvoke(ExitApp); return; }
                }
            }
            catch (ObjectDisposedException) { /* handing over to a new instance */ }
        }) { IsBackground = true, Name = "SignalListener" };
        t.Start();
    }

    private bool _toldAboutError;
    private readonly EasyApp.Common.ErrorGuard _errorGuard = new();

    /// <summary>
    /// An error nothing else caught, on the UI thread. It is logged; the action that threw has already stopped.
    /// A file error (saving, reading, moving) is always reported, so the user knows that it didn't happen; any other
    /// is reported once per run, quietly. Returns false (let the app crash; safe mode starts next time) when going on
    /// isn't safe: out of memory, or errors repeating in a loop.
    /// </summary>
    private bool OnUiError(Exception ex)
    {
        Log.Error("Unhandled UI exception", ex);
        if (!_errorGuard.CanContinue(ex, out string? reason))
        {
            Log.Fatal($"Stopping: going on isn't safe ({reason})");
            return false;
        }
        if (ex is IOException or UnauthorizedAccessException)
            Notify("FILE ACTION STOPPED", $"A file action failed and was stopped: {ex.Message}\nNothing more was done. Details are in the log.");
        else if (!_toldAboutError)
        {
            _toldAboutError = true;
            Notify("SOMETHING WENT WRONG", $"EasyStart hit an error and carried on ({ex.GetType().Name}: {ex.Message}). Details are in the log.");
        }
        return true;
    }

    /// <summary>A tray balloon (plugin messages, a plugin turned off).</summary>
    public void Notify(string title, string text) => _tray?.Notify(title, text);

    /// <summary>Outside plugins: read their folders off the UI thread, then hook them into the menu. Never in safe mode.</summary>
    private void StartPlugins()
    {
        EasyApp.Plugins.PluginHost.Log = Log.Info;
        EasyApp.Plugins.PluginHost.ExtraBlock = () => SafeMode.IsOn ? "Plugins are off in safe mode." : null;
        EasyApp.Plugins.PluginHost.TurnedOff += (_, message) => Dispatcher.BeginInvoke(() => Notify("PLUGIN TURNED OFF", message));
        EasyApp.Plugins.PluginHost.Changed += () => Dispatcher.BeginInvoke(() => _main?.ApplyPlugins());
        Task.Run(EasyApp.Plugins.PluginHost.Reload);
    }

    /// <summary>
    /// "Run elevated at login" was removed in 2.13.0 (the install folder is writable without admin, so an elevated
    /// copy could be taken over silently). Puts an elevated logon task from an older version back to normal rights.
    /// </summary>
    private async void FixElevatedTask()
    {
        try
        {
            if (SafeMode.IsOn || !await Task.Run(StartupService.TaskIsElevated)) return;
            string exe = Environment.ProcessPath ?? "";
            if (ShellService.IsElevated)
            {
                // Started by that task: admin rights are already here, so no prompt. Then a normal copy takes over.
                if (!await Task.Run(() => StartupService.CreateTask(exe))) { Log.Warn("Could not switch the elevated logon task back to normal"); return; }
                Log.Info("Logon task switched from elevated to normal rights; restarting unelevated");
                ReleaseSingleInstance();
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (Search.CommandRunner.StartAsDesktopUser(exe, "", dir)) { ExitApp(); return; }
                Log.Warn("Could not start EasyStart unelevated; this copy stays elevated until the next login");
                return;
            }
            if (!ConfirmDialog.Ask(null, "STARTUP",
                    "Your logon task still starts EasyStart as administrator. That option was removed because other programs could misuse it.\n\n" +
                    "Switch the task back to normal rights? Windows asks for administrator permission once.", "Switch", destructive: false))
                return;
            if (!await Task.Run(() => StartupService.CreateTask(exe)))
                ConfirmDialog.Info(null, "STARTUP", "The logon task could not be changed (was the administrator prompt cancelled?). You'll be asked again next time.");
        }
        catch (Exception ex) { Log.Error("Checking the logon task failed", ex); }
    }

    public void OpenSettings() => OpenSettings(null);

    /// <summary>True while the Settings window is open (it holds an edited copy of the active profile).</summary>
    public bool SettingsOpen => _settings != null;

    /// <param name="section">Optional section to scroll to, e.g. "keys".</param>
    public void OpenSettings(string? section)
    {
        // Show the settings window first (while we still own the foreground), then hide the menu.
        if (_settings == null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
        if (section != null) _settings.JumpTo(section);
        _main?.HideMenu(animate: false);
    }

    /// <summary>Called by Settings after saving.</summary>
    public void ApplySettings()
    {
        IconService.Greyscale = ConfigService.Current.GreyscaleIcons;
        ThemeService.Apply();
        HotkeyService.Apply(ConfigService.Current);
        WindowLayoutService.ApplyHotkeys(); // an imported backup may switch the snap keys
        LinkSchemeService.Apply(ConfigService.Current.LinkScheme);
        TextGrabService.ApplyHotkey();
        ClipboardService.Apply(ConfigService.Current.ClipboardHistory);
        TextExpansionService.Apply();
        _main?.ApplySettings();
    }

    public void ExitApp()
    {
        Log.Info("Exiting");
        _pipeCts.Cancel();
        // Exit goes on whatever happens, but a lost save (notes, pins) must show in the log.
        try { _main?.SaveState(); } catch (Exception ex) { Log.Error("Saving notes/state on exit failed", ex); }
        try { ClipboardService.Shutdown(); } catch (Exception ex) { Log.Error("Saving clipboard history on exit failed", ex); }
        HotkeyService.Shutdown();
        TextExpansionService.Stop();
        _tray?.Dispose();
        _tray = null;
        SafeMode.End(); // before the mutex: once it is free, a new copy may start and write the same file
        try { _mutex?.ReleaseMutex(); } catch { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SafeMode.End();
        try { ClipboardService.Shutdown(); } catch { }
        HotkeyService.Shutdown();
        TextExpansionService.Stop();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
