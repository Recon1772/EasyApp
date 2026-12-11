using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using EasyFile.Services;

namespace EasyFile.Views;

/// <summary>
/// The file manager's settings as one panel per section, edited on a copy of the config and saved by <see cref="Save"/>.
/// Shown by Files' own Settings window and by EasyStart's Settings > File Manager, each with its own look.
/// </summary>
public sealed class SettingsPage
{
    /// <summary>
    /// Style keys of the window showing the page. <paramref name="WrapField"/> gives a text box its frame
    /// (Files' text boxes have one already; EasyStart's bare ones get a rounded border).
    /// </summary>
    public sealed record Look(string HeaderStyle, string HintStyle, Func<TextBox, UIElement> WrapField);

    public static readonly Look FilesLook = new("Header", "Dim", tb => tb);

    /// <summary>Section keys and titles, in order. "integration" exists only where it can do something.</summary>
    public static readonly (string Key, string Title)[] All =
    {
        ("appearance", "APPEARANCE"), ("layout", "LAYOUT"), ("behaviour", "CONFIRMATIONS & SAFETY"), ("browsing", "BROWSING"),
        ("terminal", "TERMINAL"), ("editor", "EDITOR"), ("keys", "KEYBOARD"), ("integration", "WINDOWS INTEGRATION"),
        ("privacy", "PRIVACY"), ("files", "SETTINGS FILE"),
    };

    private readonly FrameworkElement _res; // resolves the window's style keys
    private readonly Look _look;
    private readonly AppConfig _c;
    private readonly System.Text.Json.Nodes.JsonObject _atOpen; // _c when the page was built: Save saves only what changed since
    private StackPanel _s = new();
    private string? _only; // while ResetSection rebuilds one section: its key (the others are built into a throwaway panel)

    /// <summary>The built sections (key → panel with its header), in <see cref="All"/> order.</summary>
    public List<(string Key, string Title, StackPanel Panel)> Sections { get; } = new();

    /// <summary>Called after a successful Export/Import; the window closes itself after an import.</summary>
    public Action? Imported { get; set; }

    public SettingsPage(FrameworkElement resources, Look look)
    {
        _res = resources;
        _look = look;
        _c = ConfigService.Clone();
        _atOpen = ConfigService.Snapshot(_c);
        Build();
    }

    public StackPanel? Panel(string key) => Sections.FirstOrDefault(s => s.Key == key).Panel;

    // ---- builders -------------------------------------------------------------------------------

    private Style S(string key) => (Style)_res.FindResource(key);

    private void Section(string key)
    {
        string title = All.First(a => a.Key == key).Title;
        if (_only != null)
        {
            // Rebuilding one section: refill its own panel (the windows keep showing the same object), skip the rest.
            _s = key == _only && Panel(key) is { } existing ? existing : new StackPanel();
            if (key != _only) return;
            _s.Children.Clear();
        }
        else _s = new StackPanel();
        var t = new TextBlock { Text = title, Style = S(_look.HeaderStyle) };
        if (_look == FilesLook) { t.FontSize = 14; t.Margin = new Thickness(0, 0, 0, 10); }
        _s.Children.Add(t);
        if (_only == null) Sections.Add((key, title, _s));
    }

    /// <summary>A one-line description; <paramref name="more"/> (the full explanation) shows on hover.</summary>
    private TextBlock Hint(string text, string? more = null)
    {
        var t = new TextBlock { Text = text, Style = S(_look.HintStyle), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), ToolTip = more };
        _s.Children.Add(t);
        return t;
    }

    public const string RestartText = "Takes effect the next time Files starts.";

    /// <summary>The small "RESTART" mark next to a setting that only works after Files is started again.</summary>
    private static Border RestartTag()
    {
        var text = new TextBlock { Text = "RESTART", FontSize = 9.5, FontWeight = FontWeights.SemiBold };
        text.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        var tag = new Border { BorderThickness = new Thickness(1), CornerRadius = EasyApp.Theme.Radius.Small, Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = text, ToolTip = RestartText };
        tag.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        System.Windows.Automation.AutomationProperties.SetName(tag, RestartText);
        return tag;
    }

    /// <param name="hint">One line under the title.</param>
    /// <param name="more">The full explanation, shown on hover over the line.</param>
    /// <param name="restart">Marks a setting that only works after Files is started again.</param>
    private CheckBox Toggle(string title, string? hint, bool value, Action<bool> set, string? more = null, bool restart = false)
    {
        // Grid: title (+ RESTART mark) on the first row, the description under both.
        var sp = new Grid();
        sp.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sp.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sp.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sp.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (restart) { var tag = RestartTag(); Grid.SetColumn(tag, 1); tag.HorizontalAlignment = HorizontalAlignment.Left; sp.Children.Add(tag); }
        if (hint != null)
        {
            var line = new TextBlock { Text = hint, Style = S(_look.HintStyle), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), ToolTip = more };
            Grid.SetRow(line, 1);
            Grid.SetColumnSpan(line, 2);
            sp.Children.Add(line);
        }
        var cb = new CheckBox { Style = S("Toggle"), Content = sp, IsChecked = value, Margin = new Thickness(0, 5, 0, 5) };
        cb.Checked += (_, _) => set(true);
        cb.Unchecked += (_, _) => set(false);
        _s.Children.Add(cb);
        return cb;
    }

    private void Pills(string? label, (string Value, string Text)[] options, string current, Action<string> set)
    {
        if (label != null) _s.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 6) });
        var wrap = new WrapPanel();
        string group = Guid.NewGuid().ToString("N");
        foreach (var (v, t) in options)
        {
            var rb = new RadioButton { Style = S("Pill"), Content = t, GroupName = group, IsChecked = v == current };
            rb.Checked += (_, _) => set(v);
            wrap.Children.Add(rb);
        }
        _s.Children.Add(wrap);
    }

    private void Field(string label, string value, Action<string> set, bool restart = false)
    {
        var title = new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 6) };
        if (restart)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(title);
            row.Children.Add(RestartTag());
            _s.Children.Add(row);
        }
        else _s.Children.Add(title);
        var tb = new TextBox { Text = value };
        System.Windows.Automation.AutomationProperties.SetName(tb, label);
        tb.TextChanged += (_, _) => set(tb.Text);
        _s.Children.Add(_look.WrapField(tb));
    }

    private Button Btn(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Style = S("OutlineButton"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
        b.Click += click;
        return b;
    }

    private Window? Owner => Window.GetWindow(_res);

    private void Build()
    {
        Section("appearance");
        if (FilesHost.FollowsHostTheme)
        {
            Hint("Theme and accent follow EasyStart while Files runs inside it. Change them in EasyStart's settings.");
        }
        else
        {
            Pills("Theme", new[] { ("auto", "Follow Windows"), ("dark", "Dark"), ("light", "Light") }, _c.Theme, v => _c.Theme = v);
            Hint("Follow Windows uses the Windows app light/dark setting.");
            _s.Children.Add(new TextBlock { Text = "Accent", Margin = new Thickness(0, 8, 0, 6) });
            var accents = new WrapPanel();
            TextBox? hex = null;
            foreach (var (name, a) in EasyApp.Theme.Palette.AccentPresets)
            {
                var b = new Button { Style = S("GhostButton"), Padding = new Thickness(4), Margin = new Thickness(0, 0, 6, 0), ToolTip = $"{name} {a}" };
                var dot = new System.Windows.Shapes.Ellipse { Width = 22, Height = 22, Fill = (Brush)new BrushConverter().ConvertFromString(a)! };
                dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "LineBrush");
                b.Content = dot;
                b.Click += (_, _) => { _c.Accent = a; if (hex != null) hex.Text = a; };
                accents.Children.Add(b);
            }
            // Custom colour: type any #RRGGBB; the dot previews it.
            var preview = new System.Windows.Shapes.Ellipse { Width = 22, Height = 22, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            preview.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "LineBrush");
            hex = new TextBox { Text = _c.Accent, Width = 100, Margin = new Thickness(8, 0, 0, 0), FontFamily = (FontFamily)_res.FindResource("MonoFont"), ToolTip = "Custom colour, e.g. #D71921" };
            System.Windows.Automation.AutomationProperties.SetName(hex, "Custom accent colour");
            void ShowPreview() => preview.Fill = new SolidColorBrush(ThemeService.ParseColor(hex.Text, EasyApp.Theme.Palette.DefaultAccent));
            hex.TextChanged += (_, _) => { _c.Accent = hex.Text; ShowPreview(); };
            ShowPreview();
            accents.Children.Add(hex);
            accents.Children.Add(preview);
            _s.Children.Add(accents);
            Hint("Nothing red is the default. Used sparingly: selection outline, active pane line, warnings.");
        }
        Pills("File icons", new[] { ("glyph", "Monochrome glyphs + colour dot"), ("real", "Windows icons") }, _c.IconStyle, v => _c.IconStyle = v);
        Hint("Glyphs keep the Nothing look; Windows icons show each app's own icon.");
        Pills("Layout density", new[] { ("comfortable", "Comfortable"), ("dense", "Dense") }, _c.Density, v => _c.Density = v);
        Hint("Dense fits more rows on the screen.");
        Pills("Font size", new[] { ("12", "Small"), ("13", "Normal"), ("14", "Large"), ("16", "Larger") }, ((int)_c.FontSize).ToString(), v => _c.FontSize = double.Parse(v));
        Hint("Text size of the file lists and panels.");
        if (FilesHost.FollowsHostTheme)
            Hint("Reduce animations follows EasyStart's setting while Files runs inside it.");
        else
            Toggle("Reduce animations", "Reduce motion: no progress-bar sliding. Also on when Windows \"Animation effects\" is off.", _c.ReduceMotion, v => _c.ReduceMotion = v);

        Section("layout");
        Toggle("Start in single-pane mode", "F9 switches at any time.", _c.SinglePane, v => _c.SinglePane = v);
        Toggle("Restore tabs on restart", "Reopens the tabs you had open when Files closed.", _c.RestoreTabs, v => _c.RestoreTabs = v, restart: true);
        Pills("Default view for new folders", new[] { ("details", "Details"), ("list", "List"), ("grid", "Grid") }, _c.DefaultView, v => _c.DefaultView = v);
        Hint("How a folder you haven't opened before is shown.");
        Field("Left pane start folder (used when tabs are not restored)", _c.LeftStartFolder, v => _c.LeftStartFolder = v, restart: true);
        Field("Right pane start folder", _c.RightStartFolder, v => _c.RightStartFolder = v, restart: true);
        Hint("Empty = Home (left) and Downloads (right). %ENV% and shell: paths work.");

        Section("behaviour");
        Toggle("Ask before moving to the Recycle Bin", "Delete always uses the Recycle Bin; Ctrl+Z restores.", _c.ConfirmRecycle, v => _c.ConfirmRecycle = v);
        Hint("Permanent delete (Shift+Del) always asks and shows the item count and total size; that cannot be turned off.");
        Toggle("Ask for the destination before copying (F5)", "Off: F5 copies straight into the other pane.", _c.ConfirmCopy, v => _c.ConfirmCopy = v);
        Toggle("Ask for the destination before moving (F6)", "Off: F6 moves straight into the other pane.", _c.ConfirmMove, v => _c.ConfirmMove = v);
        Toggle("Verify copies (SHA-256 after each file)", "Slower, but proves every copied byte matches.", _c.VerifyAfterCopy, v => _c.VerifyAfterCopy = v);

        Section("browsing");
        Toggle("Open text and code files in the built-in editor", "Off: they open in their default app.", _c.OpenTextInEditor, v => _c.OpenTextInEditor = v);
        Toggle("Browse archives like folders", "Shift+Enter opens them with the default app instead.", _c.ArchivesAsFolders, v => _c.ArchivesAsFolders = v);
        Toggle("Show git branch and file status", "Read-only. Uses git.exe if installed, otherwise reads .git directly.", _c.GitStatus, v => _c.GitStatus = v);
        Toggle("Show hidden files", "Files and folders marked hidden.", _c.ShowHidden, v => _c.ShowHidden = v);
        Toggle("Show protected system files", "Windows' own files; changing them can break Windows.", _c.ShowSystem, v => _c.ShowSystem = v);
        Toggle("Show file name extensions", "Off: report.pdf shows as report. Rename still shows the full name.", _c.ShowExtensions, v => _c.ShowExtensions = v);
        Toggle("Use the Windows right-click menu", "Shows 7-Zip, VS Code and other add-ons directly, with Files' items on top. Off: Files' own themed menu.",
            _c.NativeContextMenu, v => _c.NativeContextMenu = v);

        Section("terminal");
        Pills("Terminal shell", ShellService.AvailableShells().ToArray(), _c.TerminalShell, v => _c.TerminalShell = v);
        Hint("The shell the terminal pane starts.");
        Toggle("Terminal pane follows the open folder", "Ctrl+Shift+F switches it on and off.", _c.TerminalFollow, v => _c.TerminalFollow = v);

        Section("editor");
        Hint("Applies to editor windows opened after saving.");
        Field("Font", _c.Editor.FontFamily, v => _c.Editor.FontFamily = v);
        Pills("Font size", new[] { ("11", "11"), ("12", "12"), ("13", "13"), ("14", "14"), ("16", "16") }, ((int)_c.Editor.FontSize).ToString(), v => _c.Editor.FontSize = double.Parse(v));
        Pills("Tab size", new[] { ("2", "2"), ("4", "4"), ("8", "8") }, _c.Editor.TabSize.ToString(), v => _c.Editor.TabSize = int.Parse(v));
        Toggle("Insert spaces for Tab", "Tab types spaces instead of a tab character.", _c.Editor.ConvertTabsToSpaces, v => _c.Editor.ConvertTabsToSpaces = v);
        Toggle("Word wrap by default", "Long lines wrap to the window width.", _c.Editor.WordWrap, v => _c.Editor.WordWrap = v);
        Toggle("Show whitespace by default", "Shows spaces and tabs as faint marks.", _c.Editor.ShowWhitespace, v => _c.Editor.ShowWhitespace = v);
        Toggle("Line numbers", "Numbers in the left margin.", _c.Editor.ShowLineNumbers, v => _c.Editor.ShowLineNumbers = v);
        Hint($"Before saving over a file the editor keeps a .bak copy in {ConfigService.BackupDir} (last {BackupService.Keep} per file).");

        Section("keys");
        var keys = Btn("Edit shortcuts… (F1)", (_, _) => new ShortcutsWindow { Owner = Owner }.Show());
        keys.HorizontalAlignment = HorizontalAlignment.Left;
        _s.Children.Add(keys);

        // Integration (standalone only: inside EasyStart these would point at EasyStart.exe). Never rebuilt by a
        // reset: building it re-reads the real Windows state into the copy, which would drop unsaved changes.
        if (_only != null) { }
        else if (FilesHost.IsStandalone)
        {
            Section("integration");
            Hint("Optional and per user; uninstalling removes them.",
                "Everything here is optional, per-user (HKCU / Task Scheduler) and removed by uninstall.ps1. EasyFile never changes explorer.exe or HKLM.");
            Toggle("\"Open in EasyFile\" on folder right-click", "On Windows 11 it is under \"Show more options\".", ShellIntegrationService.IsInstalled(), v => _c.ContextMenuEntry = v);
            _c.ContextMenuEntry = ShellIntegrationService.IsInstalled();
            CheckBox? tray = null;
            // The tray icon can't be turned off while something needs it (the takeover and close-to-tray both do).
            void TrayNeeded() { if (tray != null) tray.IsEnabled = !_c.WinETakeover && !_c.CloseToTray; }
            ExplorerTakeoverToggle(() => TrayNeeded());
            Toggle("Start at login (in the tray)", "Creates a Task Scheduler logon task called EasyFile.", StartupService.TaskExists(), v => _c.StartAtLogin = v);
            _c.StartAtLogin = StartupService.TaskExists();
            tray = Toggle("Show tray icon", "Stays on while the File Explorer switch or closing to the tray needs it.", _c.ShowTray, v => _c.ShowTray = v,
                more: "Always on while \"Open EasyFile instead of File Explorer\" or \"Closing the window keeps EasyFile in the tray\" is on: both need it.");
            Toggle("Closing the window keeps EasyFile in the tray", "The window closes; Files keeps running in the tray.", _c.CloseToTray, v => { _c.CloseToTray = v; TrayNeeded(); });
            TrayNeeded();
        }
        else
        {
            // Inside EasyStart: only this one; EasyStart does the work while it runs.
            Section("integration");
            ExplorerTakeoverToggle(null);
        }

        Section("privacy");
        if (FilesHost.HostAllowNetwork != null)
            Hint($"Network features follow EasyStart's \"Allow network features\" switch (now {(FilesHost.NetworkAllowed ? "on" : "off")}).");
        else
            Toggle("Allow network features", "Off by default. SFTP and FTP remote locations only connect while this is on.",
                _c.AllowNetwork, v => _c.AllowNetwork = v);

        Section("files");
        var files = new WrapPanel();
        files.Children.Add(Btn("Export…", (_, _) => Export()));
        files.Children.Add(Btn("Import…", (_, _) => Import()));
        files.Children.Add(Btn("Open data folder", (_, _) => ShellService.OpenExplorer(ConfigService.DataDir)));
        files.Children.Add(Btn("Open log", (_, _) => OpenLog()));
        _s.Children.Add(files);
        _s.Children.Add(new TextBlock { Text = $"EasyFile {FilesHost.AppVersion} · {(ShellService.IsElevated ? "running as administrator" : "running as standard user")}", Style = S(_look.HintStyle), Margin = new Thickness(0, 14, 0, 0) });
    }

    /// <summary>True for the sections "Reset this page" can reset (not keyboard, Windows integration or the settings file).</summary>
    public static bool CanReset(string key) => key is "appearance" or "layout" or "behaviour" or "browsing" or "terminal" or "editor" or "privacy";

    /// <summary>
    /// Puts the defaults of one section's settings into this page's copy and rebuilds that section's panel in place.
    /// Nothing is saved until <see cref="Save"/>; settings that follow EasyStart while Files runs inside it are left alone.
    /// </summary>
    public void ResetSection(string key)
    {
        if (!CanReset(key)) return;
        var d = new AppConfig();
        switch (key)
        {
            case "appearance":
                if (!FilesHost.FollowsHostTheme) { _c.Theme = d.Theme; _c.Accent = d.Accent; _c.ReduceMotion = d.ReduceMotion; }
                _c.IconStyle = d.IconStyle; _c.FontSize = d.FontSize; _c.Density = d.Density;
                break;
            case "layout":
                _c.SinglePane = d.SinglePane; _c.RestoreTabs = d.RestoreTabs; _c.DefaultView = d.DefaultView;
                _c.LeftStartFolder = d.LeftStartFolder; _c.RightStartFolder = d.RightStartFolder;
                break;
            case "behaviour":
                _c.ConfirmRecycle = d.ConfirmRecycle; _c.ConfirmCopy = d.ConfirmCopy; _c.ConfirmMove = d.ConfirmMove; _c.VerifyAfterCopy = d.VerifyAfterCopy;
                break;
            case "browsing":
                _c.OpenTextInEditor = d.OpenTextInEditor; _c.ArchivesAsFolders = d.ArchivesAsFolders; _c.GitStatus = d.GitStatus;
                _c.ShowHidden = d.ShowHidden; _c.ShowSystem = d.ShowSystem; _c.ShowExtensions = d.ShowExtensions;
                break;
            case "terminal":
                _c.TerminalShell = d.TerminalShell; _c.TerminalFollow = d.TerminalFollow;
                break;
            case "editor":
                _c.Editor = new EditorConfig();
                break;
            case "privacy":
                if (FilesHost.HostAllowNetwork == null) _c.AllowNetwork = d.AllowNetwork;
                break;
        }
        _only = key;
        try { Build(); }
        finally { _only = null; }
    }

    private void ExplorerTakeoverToggle(Action? changed)
    {
        Toggle("Open EasyFile instead of File Explorer",
            "Win+E and other apps' \"Show in folder\" open EasyFile.", _c.WinETakeover, v => { _c.WinETakeover = v; changed?.Invoke(); },
            more: "Works while " + (FilesHost.IsStandalone ? "EasyFile runs (it stays in the tray)" : "EasyStart runs") +
            ". Nothing in Windows is changed: when EasyFile is closed, missing or has crashed, Win+E and \"Show in folder\" simply open File Explorer. " +
            "File Explorer itself, the desktop and the taskbar are never touched, and windows you open in File Explorer yourself stay there.");
    }

    /// <summary>
    /// Saves what changed on this page and applies it. Throws <see cref="EasyApp.Common.SettingsSaveException"/> when
    /// nothing could be written; returns the problems of the parts that were saved but couldn't be applied.
    /// </summary>
    public List<string> Save()
    {
        _c.Accent = EasyApp.Theme.Palette.ToHex(ThemeService.ParseColor(_c.Accent, EasyApp.Theme.Palette.DefaultAccent));
        bool iconsChanged = _c.IconStyle != ConfigService.Current.IconStyle;
        bool extensionsChanged = _c.ShowExtensions != ConfigService.Current.ShowExtensions;
        bool hiddenChanged = _c.ShowHidden != ConfigService.Current.ShowHidden || _c.ShowSystem != ConfigService.Current.ShowSystem;
        // Only what was changed here is saved; everything changed elsewhere meanwhile is kept
        // (unchanged values also keep their objects, e.g. the remote connections open connections update).
        ConfigService.SaveEdits(_atOpen, _c);

        var problems = new List<string>();
        if (FilesHost.IsStandalone)
        {
            try
            {
                if (_c.ContextMenuEntry && !ShellIntegrationService.IsInstalled()) ShellIntegrationService.Install();
                else if (!_c.ContextMenuEntry && ShellIntegrationService.IsInstalled()) ShellIntegrationService.Uninstall();
            }
            catch (Exception ex) { problems.Add("Context menu: " + ex.Message); }
            bool task = StartupService.TaskExists();
            if (_c.StartAtLogin && !task && !StartupService.CreateTask(ShellIntegrationService.ExePath)) problems.Add("Could not create the logon task.");
            if (!_c.StartAtLogin && task && !StartupService.DeleteTask()) problems.Add("Could not remove the logon task.");
        }

        IconService.ClearCache();
        FilesHost.ApplyIntegration();
        // Inside EasyStart the file manager may not be open; it reads the saved settings when it opens.
        if (FilesHost.MainWin is { } main)
        {
            ThemeService.Apply();
            main.Vm.SinglePane = ConfigService.Current.SinglePane; // as saved: F9 may have switched it while this page was open
            main.TerminalSettingsChanged();
            foreach (var p in new[] { main.Vm.Left, main.Vm.Right })
                foreach (var t in p.Tabs)
                {
                    if (iconsChanged) foreach (var i in t.Items) i.ResetIcon();
                    if (hiddenChanged) _ = t.RefreshAsync();
                }
            if (extensionsChanged) main.Vm.ExtensionsChanged();
        }
        return problems;
    }

    private void OpenLog()
    {
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Log.LogPath}\"")); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"Opening the log {Log.LogPath} in Notepad failed", ex);
            Dialogs.Info(Owner, "CAN'T OPEN THE LOG", $"Notepad could not be started ({ex.Message}). The log is at\n{Log.LogPath}", error: true);
        }
    }

    private void Export()
    {
        var d = new SaveFileDialog { FileName = "EasyFile-config.json", Filter = "JSON|*.json" };
        if (d.ShowDialog(Owner) != true) return;
        try { ConfigService.Export(d.FileName); FilesHost.MainWin?.Vm.Toast("Settings exported"); }
        catch (Exception ex) { Dialogs.Info(Owner, "EXPORT FAILED", Core.ErrorText.Friendly(ex), error: true); }
    }

    private void Import()
    {
        var d = new OpenFileDialog { Filter = "JSON|*.json" };
        if (d.ShowDialog(Owner) != true) return;
        AppConfig incoming;
        try { incoming = ConfigService.ReadImport(File.ReadAllText(d.FileName)); }
        catch (InvalidDataException ex) { Dialogs.Info(Owner, "CAN'T IMPORT", ex.Message, error: true); return; }
        catch (Exception ex) { Dialogs.Info(Owner, "CAN'T IMPORT", Core.ErrorText.Friendly(ex, d.FileName), error: true); return; }

        var skipped = FilesImportSafety.Clean(incoming, ConfigService.Current);
        var changes = skipped.Concat(ConfigService.DescribeImport(incoming)).ToList();
        if (changes.Count == 0) { Dialogs.Info(Owner, "NOTHING TO CHANGE", "The file matches your current settings."); return; }
        string list = string.Join("\n", changes.Take(15).Select(c => "• " + c)) + (changes.Count > 15 ? $"\n• and {changes.Count - 15} more" : "");
        if (!Dialogs.Confirm(Owner, "IMPORT SETTINGS",
                $"Importing {Path.GetFileName(d.FileName)} replaces all EasyFile settings. These will change:\n\n{list}\n\n" +
                "Your current settings are saved to a safety copy first.", "Import", destructive: true))
            return;
        try
        {
            string safety = ConfigService.Import(incoming);
            CommandService.ReloadBindings();
            ThemeService.Apply();
            FilesHost.ApplyIntegration();
            FilesHost.MainWin?.Vm.RefreshBookmarks();
            Dialogs.Info(Owner, "IMPORTED", $"Settings imported. Your previous settings are in\n{safety}");
            Imported?.Invoke();
        }
        catch (InvalidDataException ex) { Dialogs.Info(Owner, "IMPORT FAILED", ex.Message, error: true); }
        catch (Exception ex) { Dialogs.Info(Owner, "IMPORT FAILED", Core.ErrorText.Friendly(ex), error: true); }
    }
}
