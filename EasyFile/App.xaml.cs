using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using EasyFile.Services;
using EasyFile.Views;

namespace EasyFile;

public partial class App : Application
{
    private const string MutexName = @"Local\EasyFile.Singleton";
    private static string PipeName => "EasyFile." + (WindowsIdentity.GetCurrent().User?.Value ?? "user");

    private Mutex? _mutex;
    private TrayService? _tray;
    private CancellationTokenSource? _pipeCts;

    public static new App Current => (App)Application.Current;
    private static MainWindow? MainWin => FilesHost.MainWin;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EasyApp.Theme.UiDefaults.Init(); // layout rounding + button tooltips, before any window exists
        DispatcherUnhandledException += (_, ex) => ex.Handled = OnUiError(ex.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => EasyApp.Common.ErrorGuard.LogFatal(Log.Sink, ex.ExceptionObject, ex.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unobserved task exception", ex.Exception); ex.SetObserved(); };

        // First start after the rename from NothingFiles: move settings, logs, registry entries and the logon task.
        EasyApp.Common.RenameMigration.Run(Log.Info);

        // A link start keeps only the link (switches that came with it are ignored, see LinkArgs).
        var args = EasyApp.Common.LinkArgs.Clean(e.Args, FilesCommandLine.Scheme).ToList();
        if (args.Remove("--restore-explorer"))
        {
            bool quiet = args.Remove("--quiet");
            // Uninstallers pass --if-mine: another install (standalone vs EasyStart's) may be the one that is default.
            string? owner = DefaultFileManager.CurrentExe();
            if (args.Remove("--if-mine") && owner != null && !string.Equals(owner, ShellIntegrationService.ExePath, StringComparison.OrdinalIgnoreCase))
                Log.Info("--restore-explorer --if-mine: the default is set by " + owner + "; left alone");
            else
                RestoreExplorer(quiet);
            Shutdown();
            return;
        }
        bool newWindow = args.Remove(FilesCommandLine.NewWindowSwitch); // Ctrl+N: runs next to the first window (see FilesHost.IsExtraWindow)
        bool exit = args.Remove("--exit");
        bool tray = args.Remove("--tray");
        bool winE = args.Remove(DefaultFileManager.WinESwitch);
        // Plain paths, "open <path>…" or one easyfile://open?path=… link (local drives only).
        var paths = FilesCommandLine.Paths(args, out string? linkProblem);
        if (linkProblem != null) Log.Warn($"Link refused: {linkProblem} ({string.Join(" ", args).Length} characters)");
        // Special locations EasyFile can't show (Control Panel, Libraries, ::{GUID}…) go back to File Explorer.
        var toExplorer = paths.Where(FilesCommandLine.BelongsToExplorer).ToList();
        foreach (var p in toExplorer) ShellService.OpenExplorer(p);
        paths = paths.Except(toExplorer).ToList();
        if (winE) paths.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (toExplorer.Count > 0 && paths.Count == 0 && !exit && !tray) { Shutdown(); return; }

        if (newWindow)
        {
            StartExtraWindow(paths);
            return;
        }
        if (!AcquireSingleInstance())
        {
            // Forward to the running instance (new paths open as new tabs) and quit.
            Send(exit ? "EXIT" : paths.Count == 0 ? "SHOW" : "OPEN\n" + string.Join("\n", paths));
            Shutdown();
            return;
        }
        if (exit) { Shutdown(); return; }
        // Listen at once: a second launch during startup is queued until the window exists (see HandleMessage).
        ListenForOtherInstances();

        FilesHost.HasTrayProvider = () => _tray != null;
        FilesHost.IntegrationApplier = ApplyIntegration;
        FilesHost.ExitHandler = ExitApp;
        var main = FilesHost.StartStandalone(paths);
        if (!tray) main.Show();
        if (linkProblem != null) main.Vm.Toast(linkProblem, error: true);

        // Outside plugins' Files actions (turned on in EasyStart's Settings > Plugins; shared plugins.json).
        EasyApp.Plugins.PluginHost.Log = Log.Info;
        EasyApp.Plugins.PluginHost.TurnedOff += (p, message) => Dispatcher.BeginInvoke(() => MainWin?.Vm.Toast(message, error: true));
        Task.Run(EasyApp.Plugins.PluginHost.Reload);

        ApplyIntegration();
        foreach (var msg in _early) HandleMessage(msg);
        _early.Clear();
    }

    /// <summary>
    /// <c>--new-window</c>: a second window as its own process. No single-instance mutex or pipe, no tray, Win+E or hotkeys
    /// (the first window owns those), and it exits when this window closes. Its tabs are not saved.
    /// </summary>
    private void StartExtraWindow(List<string> paths)
    {
        FilesHost.ExitHandler = () => Shutdown();
        var main = FilesHost.StartStandalone(paths, extraWindow: true);
        // Cascade a little so it does not sit exactly on top of the first window.
        main.SourceInitialized += (_, _) => { if (main.WindowState == WindowState.Normal) { main.Left += 32; main.Top += 32; } };
        main.Show();
        EasyApp.Plugins.PluginHost.Log = Log.Info;
        Task.Run(EasyApp.Plugins.PluginHost.Reload);
    }

    private readonly EasyApp.Common.ErrorGuard _errorGuard = new();

    /// <summary>
    /// An error nothing else caught on the UI thread: logged and shown as a toast, and Files carries on (the action
    /// that threw has already stopped). Returns false (let it crash; open tabs come back next start) when going on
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
        MainWin?.Vm.Toast("Something went wrong: " + Core.ErrorText.Friendly(ex) + " (details in the log)", error: true);
        return true;
    }

    /// <summary><c>--restore-explorer</c>: undo "default file manager" (also run by the uninstallers with <c>--quiet</c>).</summary>
    private static void RestoreExplorer(bool quiet)
    {
        try
        {
            bool wasOn = DefaultFileManager.IsOn;
            var skipped = DefaultFileManager.Restore();
            if (quiet) return;
            string text = (wasOn ? "File Explorer is the default file manager again. Everything EasyFile changed was put back."
                                 : "EasyFile was not the default file manager. Any leftover EasyFile entries were removed.")
                          + (skipped.Count > 0 ? "\n\nChanged by another program since, so left alone:\n" + string.Join("\n", skipped) : "");
            DefaultFileManager.NativeMessage(text);
        }
        catch (Exception ex)
        {
            Log.Error("--restore-explorer", ex);
            if (!quiet) DefaultFileManager.NativeMessage("Could not restore File Explorer: " + ex.Message, error: true);
        }
    }

    /// <summary>Tray icon and "Open EasyFile instead of File Explorer" (Win+E hook + Show in folder) follow the settings.</summary>
    public void ApplyIntegration()
    {
        var c = ConfigService.Current;
        bool wantTray = c.ShowTray || c.CloseToTray || c.WinETakeover;
        if (wantTray && _tray == null)
            _tray = new TrayService(open: () => MainWin?.BringToFront(), explorer: () => ShellService.OpenExplorer(),
                toggleWinE: on => { ConfigService.Current.WinETakeover = on; ConfigService.Save(); ApplyIntegration(); },
                settings: () => CommandService.Run("app.settings"), exit: () => { if (MainWin != null) { MainWin.ReallyClose = true; MainWin.Close(); } else ExitApp(); });
        else if (!wantTray && _tray != null) { _tray.Dispose(); _tray = null; }
        _tray?.SetWinE(c.WinETakeover);
        HotkeyService.Triggered -= OnWinE;
        HotkeyService.Triggered += OnWinE;
        HotkeyService.Manager.Problem -= OnShortcutProblem;
        HotkeyService.Manager.Problem += OnShortcutProblem;
        if (_takeover == null)
        {
            _takeover = new EasyApp.Theme.ExplorerTakeover(OpenFromExplorer, Log.Info);
            // Win+E only while this process owns the takeover, so a running EasyStart and this never both answer.
            _takeover.OwnerChanged += () => HotkeyService.Apply(_takeover.IsOwner);
        }
        _takeover.Set(c.WinETakeover);
        HotkeyService.Apply(_takeover.IsOwner);
    }

    private EasyApp.Theme.ExplorerTakeover? _takeover;

    /// <summary>Show in folder (worker thread): the file selected in its folder, in a new tab.</summary>
    private bool OpenFromExplorer(string path) => Dispatcher.Invoke(() =>
    {
        if (MainWin == null) return false;
        MainWin.BringToFront();
        MainWin.Vm.OpenPathInNewTab(path);
        return true;
    });

    /// <summary>Win+E can't work (Windows keeps refusing the keyboard hook): say so instead of failing silently.</summary>
    private void OnShortcutProblem(string title, string text) => _tray?.Notify(title, text);

    private void OnWinE()
    {
        if (MainWin == null) return;
        MainWin.BringToFront();
        MainWin.Vm.Active.AddTab(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    // ---- single instance --------------------------------------------------------------------

    private bool AcquireSingleInstance()
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out bool created);
            if (created) return true;
        }
        catch (UnauthorizedAccessException) { }
        _mutex?.Dispose();
        _mutex = null;
        return false;
    }

    private static void Send(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(10000);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, bytes.Length);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not reach the running instance: " + ex.Message);
            // Don't lose what the user asked to open: say which paths did not arrive.
            var lines = message.Split('\n');
            if (lines[0] == "OPEN")
                DefaultFileManager.NativeMessage("EasyFile is running but did not answer, so these were not opened:\n\n"
                    + string.Join("\n", lines.Skip(1)), error: true);
        }
    }

    /// <summary>Messages that arrived before the main window existed; handled at the end of OnStartup.</summary>
    private readonly List<string> _early = new();

    private void ListenForOtherInstances()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    // Several instances, so the next caller can connect while this one is still being read.
                    server = new NamedPipeServerStream(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    var connected = server;
                    server = null;
                    _ = ReadMessageAsync(connected, ct);
                }
                catch (OperationCanceledException) { server?.Dispose(); return; }
                catch (Exception ex)
                {
                    server?.Dispose();
                    Log.Warn("Pipe listener: " + ex.Message);
                    try { await Task.Delay(500, ct); } catch (OperationCanceledException) { return; }
                }
            }
        }, ct);
    }

    private async Task ReadMessageAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        try
        {
            using (server)
            {
                using var ms = new MemoryStream();
                await server.CopyToAsync(ms, ct);
                string msg = Encoding.UTF8.GetString(ms.ToArray());
                _ = Dispatcher.BeginInvoke(() => HandleMessage(msg));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warn("Reading a message from another EasyFile start: " + ex.Message); }
    }

    private void HandleMessage(string msg)
    {
        if (MainWin == null) { _early.Add(msg); return; }
        var lines = msg.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return;
        switch (lines[0])
        {
            case "EXIT": MainWin.ReallyClose = true; MainWin.Close(); break;
            case "OPEN":
                MainWin.BringToFront();
                foreach (var p in lines.Skip(1)) MainWin.Vm.OpenPathInNewTab(p);
                break;
            default: MainWin.BringToFront(); break;
        }
    }

    public void ExitApp()
    {
        Log.Info("Exiting");
        _pipeCts?.Cancel();
        HotkeyService.Shutdown();
        _takeover?.Dispose();
        _tray?.Dispose();
        _tray = null;
        StateService.SaveFolders();
        ConfigService.Save();
        try { _mutex?.ReleaseMutex(); } catch { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!FilesHost.IsExtraWindow) HotkeyService.Shutdown();
        _tray?.Dispose();
        base.OnExit(e);
    }
}

