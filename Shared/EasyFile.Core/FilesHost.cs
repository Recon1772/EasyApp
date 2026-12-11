using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using EasyFile.Core;
using EasyFile.Core.Archives;
using EasyFile.Services;
using EasyFile.Views;

namespace EasyFile;

/// <summary>
/// The one way in to the file manager. The standalone EasyFile.exe calls
/// <see cref="StartStandalone"/>; EasyStart calls <see cref="Open"/> inside its own process.
/// When hosted, closing the main window closes the file manager's other windows and releases
/// its caches instead of shutting the process down.
/// </summary>
public static class FilesHost
{
    private static ResourceDictionary? _resources;
    private static bool _initialized;

    /// <summary>True inside EasyFile.exe, false when another app (EasyStart) hosts us.</summary>
    public static bool IsStandalone { get; private set; }

    /// <summary>
    /// A window started with <c>--new-window</c> (Ctrl+N): its own process next to the running one. It starts with just the
    /// folder it was given and never writes the saved tabs or folder views, so the first window's are kept.
    /// </summary>
    public static bool IsExtraWindow { get; private set; }

    public static MainWindow? MainWin { get; private set; }

    // Standalone only, set by the launcher: tray icon, Win+E hook and process exit.
    public static Func<bool>? HasTrayProvider { get; set; }
    public static Action? IntegrationApplier { get; set; }
    public static Action? ExitHandler { get; set; }

    /// <summary>Set by EasyStart: opens Icon Studio for a path. Null (no menu item) in standalone EasyFile.</summary>
    public static Action<string>? ChangeIconHandler { get; set; }

    /// <summary>
    /// Set by EasyStart: its theme ("auto" | "dark" | "light") and accent. When set, the hosted file
    /// manager uses these instead of its own config so both apps look the same.
    /// </summary>
    public static Func<(string Theme, string Accent)>? HostAppearance { get; set; }

    public static bool FollowsHostTheme => HostAppearance != null;

    /// <summary>Set by EasyStart: its "Allow network features" switch.</summary>
    public static Func<bool>? HostAllowNetwork { get; set; }

    /// <summary>
    /// True only when the user has turned on "Allow network features" (EasyStart's switch when
    /// hosted, our own when standalone). Every online feature must check this first.
    /// </summary>
    public static bool NetworkAllowed => HostAllowNetwork?.Invoke() ?? ConfigService.Current.AllowNetwork;

    /// <summary>Version of the running app (EasyFile.exe, or EasyStart.exe when hosted); this library has no version of its own.</summary>
    public static string AppVersion =>
        (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(FilesHost).Assembly).GetName().Version?.ToString(3) ?? "";

    /// <summary>Called by EasyStart after its theme changes.</summary>
    public static void ApplyHostTheme()
    {
        if (MainWin != null) ThemeService.Apply();
    }

    public static bool HasTray => HasTrayProvider?.Invoke() ?? false;
    public static void ApplyIntegration() => IntegrationApplier?.Invoke();
    public static void ExitApp() => ExitHandler?.Invoke();

    /// <summary>
    /// The file manager's styles and brushes. They are merged into each of its windows (not into
    /// the host's application resources) so they never restyle the host's own windows.
    /// </summary>
    public static ResourceDictionary Resources => _resources ??= new ResourceDictionary
    {
        Source = new Uri("/EasyFile.Core;component/Themes/Styles.xaml", UriKind.Relative),
    };

    /// <summary>Gives a window or code-built menu the file manager's look. Call before InitializeComponent.</summary>
    public static void UseTheme(FrameworkElement e)
    {
        if (!e.Resources.MergedDictionaries.Contains(Resources)) e.Resources.MergedDictionaries.Add(Resources);
    }

    /// <summary>The file manager's open windows (never the host's).</summary>
    public static IEnumerable<Window> Windows => Application.Current.Windows.OfType<Window>()
        .Where(w => _resources != null && w.Resources.MergedDictionaries.Contains(_resources));

    /// <summary>Standalone start. Returns the main window, not yet shown.</summary>
    public static MainWindow StartStandalone(IReadOnlyList<string> paths, bool extraWindow = false)
    {
        IsStandalone = true;
        IsExtraWindow = extraWindow;
        try { _openStarted = System.Diagnostics.Process.GetCurrentProcess().StartTime; } catch { _openStarted = DateTime.Now; }
        Initialize();
        // Standalone owns the whole process, so the styles also go app-wide (menus, popups).
        Application.Current.Resources.MergedDictionaries.Add(Resources);
        MainWin = new MainWindow();
        LogFirstRender(MainWin);
        Application.Current.MainWindow = MainWin;
        MainWin.Vm.RestoreSession(paths, fresh: extraWindow);
        ShowLoadNotice();
        if (!extraWindow) OfferRenameRecovery(); // the first window already offers it
        return MainWin;
    }

    /// <summary>
    /// Hosted: opens (or brings back) the file manager window. Each path opens as a new tab;
    /// with no paths the last session is restored when the window is first created.
    /// </summary>
    public static void Open(params string[] paths)
    {
        if (MainWin == null)
        {
            _openStarted = DateTime.Now;
            Initialize();
            MainWin = new MainWindow();
            LogFirstRender(MainWin);
            MainWin.Closed += OnHostedMainClosed;
            MainWin.Vm.RestoreSession(paths);
            ShowLoadNotice();
            OfferRenameRecovery();
        }
        else
        {
            foreach (var p in paths) MainWin.Vm.OpenPathInNewTab(p);
        }
        MainWin.BringToFront();
    }

    // When the window started opening (process start when standalone).
    private static DateTime? _openStarted;

    /// <summary>
    /// Timing log for a folder listing: how long from the start of the load until it was drawn, and during
    /// the first 10 seconds also how long after start. Only folders that took over 150 ms, unless NF_PERF=1.
    /// </summary>
    internal static void FolderShown(string path, int items, long loadStarted)
    {
        var start = _openStarted;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(loadStarted).TotalMilliseconds;
            bool startup = start is { } s && (DateTime.Now - s).TotalSeconds < 10;
            if (!startup && ms <= 150 && !PerfLog) return;
            string since = startup ? $", {(DateTime.Now - start!.Value).TotalMilliseconds:N0} ms after {(IsStandalone ? "process start" : "open")}" : "";
            Log.Info($"Folder drawn in {ms:N0} ms{since}: {items} items in {path}");
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    /// <summary>Once the window is up: says if config.json was restored from its last good copy (or reset).</summary>
    private static void ShowLoadNotice()
    {
        if (ConfigService.LoadNotice is not { } notice || MainWin is not { } w) return;
        w.Dispatcher.BeginInvoke(() => { if (w.IsVisible) Dialogs.Info(w, "SETTINGS", notice + $"\n\nDetails are in {Log.LogPath}."); },
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// Once the window is up: offers to finish or undo batch renames that were interrupted (app killed between the two
    /// steps, or a rollback that failed). Journals are read and items moved off the UI thread.
    /// </summary>
    private static void OfferRenameRecovery()
    {
        if (MainWin is not { } w) return;
        w.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                var left = await Task.Run(Core.Rename.RenameJournal.FindLeftovers);
                foreach (var l in left)
                {
                    if (!w.IsVisible) return;
                    string folder = System.IO.Path.GetDirectoryName(l.Items[0].Old) ?? "";
                    string detail = string.Join("\n", l.Items.Take(30).Select(i => $"{System.IO.Path.GetFileName(i.Old)} → {System.IO.Path.GetFileName(i.Final)}"))
                                    + (l.Items.Count > 30 ? $"\n… and {l.Items.Count - 30} more" : "");
                    int c = Dialogs.Choose(w, "UNFINISHED RENAME",
                        $"A batch rename of {l.Items.Count} item(s) in {folder} was interrupted ({l.Started:g}). Some items may still have temporary names (~nf-….tmp). Finish the rename, or put the old names back?",
                        new[] { "Finish renaming", "Undo rename", "Later" }, detail: detail);
                    if (c != 0 && c != 1) continue;
                    var r = await Task.Run(() => Core.Rename.RenameJournal.Recover(l.File, finish: c == 0));
                    w.Vm.RefreshFolders(l.Items.Select(i => System.IO.Path.GetDirectoryName(i.Old) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList());
                    if (r.Problems.Count == 0) w.Vm.Toast(c == 0 ? $"Finished renaming {r.Done} item(s)" : $"Put back the old names of {r.Done} item(s)");
                    else Dialogs.Info(w, "UNFINISHED RENAME", $"{r.Done} item(s) done. Some could not be:", string.Join("\n", r.Problems), error: true);
                }
            }
            catch (Exception ex) { Log.Error("Rename recovery", ex); }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void LogFirstRender(Window w)
    {
        var start = _openStarted;
        void Rendered(object? s, EventArgs e)
        {
            w.ContentRendered -= Rendered;
            if (start != null) Log.Info($"Window drawn {(DateTime.Now - start.Value).TotalMilliseconds:N0} ms after {(IsStandalone ? "process start" : "open")}");
        }
        w.ContentRendered += Rendered;
    }

    private static readonly bool PerfLog = Environment.GetEnvironmentVariable("NF_PERF") == "1";

    public static void OpenEditor(string path, bool readOnly = false, int line = 0) => EditorWindow.Open(path, readOnly, line);

    public static void OpenHex(string path) => HexWindow.Open(path);

    /// <summary>Hosted: loads the settings without opening the window (for EasyStart's Settings > File Manager).</summary>
    public static void LoadConfigOnly()
    {
        if (_initialized || _configLoaded) return;
        _configLoaded = true;
        ConfigService.Load();
        CleanUpRetiredDefault();
    }

    /// <summary>
    /// v2.19.0 retired "default file manager" (registry, see <see cref="DefaultFileManager"/>): remove what it left in
    /// Windows; whoever had it on gets "Open EasyFile instead of File Explorer" on instead.
    /// </summary>
    private static void CleanUpRetiredDefault()
    {
        if (!DefaultFileManager.CleanUpLeftovers()) return;
        ConfigService.Current.WinETakeover = true;
        ConfigService.Save();
    }

    private static bool _configLoaded;

    private static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        CoreLog.ErrorSink = (m, ex) => Log.Error(m, ex);
        CoreLog.InfoSink = Log.Info;
        ConfigService.Load();
        CleanUpRetiredDefault();
        StateService.Load();
        Log.Info($"EasyFile {AppVersion} starting ({(IsStandalone ? "standalone" : "hosted")}, elevated: {ShellService.IsElevated})");
        ThemeService.Initialize();
        EasyApp.Theme.TextScale.Register(); // already on when hosted; standalone Files needs it
    }

    /// <summary>Hosted only: close our other windows and drop everything we cached.</summary>
    private static void OnHostedMainClosed(object? sender, EventArgs e)
    {
        foreach (var w in Windows.ToList()) w.Close();
        StateService.SaveFolders();
        ConfigService.Save();

        ThemeService.Shutdown();
        CommandService.Clear();
        IconService.ClearCache();
        ArchiveService.ClearCache();
        var closed = new WeakReference(MainWin);
        MainWin = null;
        _resources = null;
        _initialized = false;

        // Give the memory back now rather than at the host's next GC. WPF finishes tearing the
        // window down a moment after Closed, so wait briefly first.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            try { SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1); } catch { }
            var gc = GC.GetGCMemoryInfo();
            Log.Info($"EasyFile closed (hosted): window released {!closed.IsAlive}, managed heap {gc.HeapSizeBytes / 1048576.0:N1} MB, committed {gc.TotalCommittedBytes / 1048576.0:N1} MB");
        };
        timer.Start();
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}
