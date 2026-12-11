using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

namespace EasyStart.Services;

/// <summary>
/// Opens the built-in file manager (Shared/EasyFile.Core) in this process. Nothing from it is
/// loaded at startup: its assembly, AvalonEdit and the rest load the first time OpenNow runs,
/// because only that method mentions an EasyFile type and it is never inlined.
/// </summary>
public static class FilesLauncher
{
    /// <summary>Opens Files (optionally at <paramref name="folder"/>) once the menu has finished closing.</summary>
    public static void Open(string? folder = null) => OpenFolders(folder == null ? Array.Empty<string>() : new[] { folder });

    /// <summary>
    /// Opens Files with each folder in a new tab once the menu has finished closing; <paramref name="opened"/>
    /// then gets its window handle (to place it).
    /// </summary>
    public static void OpenFolders(IReadOnlyList<string> folders, Action<IntPtr>? opened = null)
    {
        // The close animation is 150 ms; loading the file manager the first time would stall it.
        var t = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher) { Interval = TimeSpan.FromMilliseconds(170) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            try
            {
                OpenNow(folders.ToArray());
                opened?.Invoke(WindowHandle());
            }
            catch (Exception ex) { Log.Error("Opening Files failed", ex); }
        };
        t.Start();
    }

    /// <summary>
    /// Another app's "Show in folder" (worker thread, from <see cref="EasyApp.Theme.ExplorerTakeover"/>): opens the path in
    /// Files now. False when that failed, so File Explorer keeps the window.
    /// </summary>
    public static bool TryOpenFromOtherApp(string path) => Application.Current.Dispatcher.Invoke(() =>
    {
        try { OpenNow(new[] { path }); return true; }
        catch (Exception ex) { Log.Error("Show in folder: opening Files failed", ex); return false; }
    });

    /// <summary>The hosted Files window's handle, or zero when it isn't open.</summary>
    public static IntPtr WindowHandle() => IsOpen ? HandleNow() : IntPtr.Zero;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IntPtr HandleNow() => new System.Windows.Interop.WindowInteropHelper(EasyFile.FilesHost.MainWin!).Handle;

    /// <summary>Files' settings from a backup with unsafe network paths and server trust removed (see FilesImportSafety).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static System.Text.Json.Nodes.JsonObject CleanImportedSettings(System.Text.Json.Nodes.JsonObject incoming,
        System.Text.Json.Nodes.JsonObject? current, List<string> lines) =>
        EasyFile.Services.FilesImportSafety.CleanJson(incoming, current, lines);

    /// <summary>The folders open in Files' tabs (both panes), or none when Files isn't open.</summary>
    public static List<string> OpenTabs() => IsOpen ? TabsNow() : new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<string> TabsNow()
    {
        var vm = EasyFile.FilesHost.MainWin!.Vm;
        var tabs = vm.Left.Snapshot().Tabs;
        if (!vm.SinglePane) tabs.AddRange(vm.Right.Snapshot().Tabs);
        return tabs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool _followingTheme;

    /// <summary>True while the hosted Files window is open (never loads Files to find out).</summary>
    public static bool IsOpen => _followingTheme && IsOpenNow();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsOpenNow() => EasyFile.FilesHost.MainWin != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenNow(string[] folders)
    {
        Hook();
        EasyFile.FilesHost.Open(folders);
    }

    /// <summary>What the hosted file manager takes from EasyStart.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Hook()
    {
        // "Change icon…" in the file manager opens Icon Studio (itself loaded only when used).
        EasyFile.FilesHost.ChangeIconHandler ??= IconStudioLauncher.OpenFor;
        // Files inside EasyStart uses EasyStart's theme and accent.
        EasyFile.FilesHost.HostAppearance ??= () => (ConfigService.Current.Theme, EasyApp.Theme.Palette.ToHex(ThemeService.Accent)); // also the wallpaper accent
        EasyFile.FilesHost.HostAllowNetwork ??= () => ConfigService.Current.AllowNetwork;
        if (!_followingTheme)
        {
            _followingTheme = true;
            ThemeService.ThemeChanged += ApplyFilesTheme;
        }
    }

    /// <summary>
    /// Files' settings for EasyStart's Settings > File Manager, styled like <paramref name="window"/> (its Section,
    /// Hint and BareTextBox styles). Loads the file manager's code the first time, not its window.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static FilesSettings SettingsFor(FrameworkElement window)
    {
        Hook();
        EasyFile.FilesHost.LoadConfigOnly();
        var look = new EasyFile.Views.SettingsPage.Look("Section", "Hint", tb =>
        {
            tb.Style = (Style)window.FindResource("BareTextBox");
            var frame = new System.Windows.Controls.Border { BorderThickness = new Thickness(1), CornerRadius = EasyApp.Theme.Radius.Control, Padding = new Thickness(10, 5, 10, 5), Child = tb };
            frame.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "LineBrush");
            return frame;
        });
        var page = new EasyFile.Views.SettingsPage(window, look);
        return new FilesSettings(page.Sections.ToDictionary(s => s.Key, s => (FrameworkElement)s.Panel), page.Save, page.ResetSection);
    }

    /// <summary>Only subscribed after Files has loaded once, so it never loads Files by itself.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyFilesTheme() => EasyFile.FilesHost.ApplyHostTheme();
}

/// <summary>Files' settings sections (by key: appearance, layout, behaviour, browsing, terminal, editor, integration…) and their Save.</summary>
public sealed record FilesSettings(IReadOnlyDictionary<string, FrameworkElement> Sections, Func<List<string>> Save, Action<string> Reset);
