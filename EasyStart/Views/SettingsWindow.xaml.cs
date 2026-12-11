using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm = new();

    public SettingsWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        switch (_vm.Theme)
        {
            case "dark": ThemeDark.IsChecked = true; break;
            case "light": ThemeLight.IsChecked = true; break;
            default: ThemeAuto.IsChecked = true; break;
        }
        (_vm.MenuMonitor switch { "active" => MonitorActive, "primary" => MonitorPrimary, _ => MonitorMouse }).IsChecked = true;

        // Opens on the monitor it was last closed on, at that size.
        EasyApp.Theme.Placement.Remember(this, () => ConfigService.Current.SettingsPlacement,
            v => { if (SafeMode.IsOn) return; ConfigService.Current.SettingsPlacement = v; ConfigService.Save(); });

        AccentList.ItemsSource = SettingsViewModel.AccentChoices;

        for (int c = 4; c <= 8; c++)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Pill"), Content = c.ToString(), GroupName = "Cols", IsChecked = c == _vm.GridColumns, Tag = c };
            rb.Checked += (s, _) => _vm.GridColumns = (int)((RadioButton)s).Tag;
            ColumnPills.Children.Add(rb);
        }

        var choices = SettingsViewModel.HotkeyChoices.ToList();
        if (!choices.Contains(_vm.FallbackHotkey)) choices.Insert(0, _vm.FallbackHotkey);
        foreach (var h in choices)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Pill"), Content = h, GroupName = "Hotkey", IsChecked = h == _vm.FallbackHotkey, Tag = h };
            rb.Checked += (s, _) => _vm.FallbackHotkey = (string)((RadioButton)s).Tag;
            HotkeyPills.Children.Add(rb);
        }

        var grabChoices = SettingsViewModel.TextGrabChoices.ToList();
        if (!grabChoices.Contains(_vm.TextGrabHotkey, StringComparer.OrdinalIgnoreCase)) grabChoices.Insert(0, _vm.TextGrabHotkey);
        foreach (var h in grabChoices)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Pill"), Content = h, GroupName = "GrabKey", Tag = h,
                IsChecked = string.Equals(h, _vm.TextGrabHotkey, StringComparison.OrdinalIgnoreCase) };
            rb.Checked += (s, _) => _vm.TextGrabHotkey = (string)((RadioButton)s).Tag;
            TextGrabPills.Children.Add(rb);
        }

        foreach (var (value, label) in new[] { ("powershell", "PowerShell"), ("cmd", "Command Prompt") })
        {
            var rb = new RadioButton { Style = (Style)FindResource("Pill"), Content = label, GroupName = "Shell", IsChecked = value == _vm.CommandShell, Tag = value };
            rb.Checked += (s, _) => _vm.CommandShell = (string)((RadioButton)s).Tag;
            ShellPills.Children.Add(rb);
        }
        foreach (var (id, name, _) in Search.WebSearchPlugin.Engines)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Pill"), Content = name, GroupName = "Engine", IsChecked = id == _vm.WebEngine, Tag = id };
            rb.Checked += (s, _) => _vm.WebEngine = (string)((RadioButton)s).Tag;
            EnginePills.Children.Add(rb);
        }
        foreach (var (value, label) in new[] { ("index", "Windows index"), ("everything", "Everything"), ("both", "Both") })
        {
            var rb = new RadioButton { Style = (Style)FindResource("Pill"), Content = label, GroupName = "FileSource", IsChecked = value == _vm.FileSearchSource, Tag = value };
            rb.Checked += (s, _) => _vm.FileSearchSource = (string)((RadioButton)s).Tag;
            FileSourcePills.Children.Add(rb);
        }
        ClearHistoryButton.IsEnabled = Search.CommandRunner.History.Count > 0;
        ResetSearchHistoryButton.IsEnabled = ConfigService.Current.SearchHistory.Count > 0;

        HotkeyStatus.Text = "Opens the menu when the Windows key is taken. Now: " + HotkeyService.Status + ".";
        HotkeyStatus.ToolTip = "Win+Space is the Windows keyboard-layout switcher, so Windows may reserve it; EasyStart then catches it through the keyboard hook instead.";
        VersionText.Text = $"EasyStart {typeof(App).Assembly.GetName().Version?.ToString(3)} · running {(ShellService.IsElevated ? "elevated" : "as standard user")} · no telemetry · network features {(ConfigService.Current.AllowNetwork ? "allowed" : "off")}.";

        ShowPlugins();
        EasyApp.Plugins.PluginHost.Changed += OnPluginsChanged;
        Closed += (_, _) => EasyApp.Plugins.PluginHost.Changed -= OnPluginsChanged;

        ShowUpdate();
        UpdateService.Changed += ShowUpdate;
        Closed += (_, _) => UpdateService.Changed -= ShowUpdate;

        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        ThemeService.ThemeChanged += ApplyTitleBarTheme;
        Closed += (_, _) => ThemeService.ThemeChanged -= ApplyTitleBarTheme;

        AddResetButtons();

        _search = new EasyApp.Theme.SettingsSearch(this, SearchPages, Classify, e => ShowPage(e.Page));
        SearchHost.Content = _search.Box;
        SearchResultsHost.Content = _search.Results;
        _search.ActiveChanged += on =>
        {
            SearchScroll.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            PageScroll.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        };
        // Bubbling KeyDown: the shortcut boxes on the Keyboard page handle (and record) Ctrl+F themselves first.
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.F or Key.E && Keyboard.Modifiers == ModifierKeys.Control) { _search.Focus(); e.Handled = true; }
        };

        ShowPage("General");
    }

    // ---- reset ----------------------------------------------------------------------------------

    /// <summary>A "Reset this page" button under the title of each page that has one (not Advanced or About).</summary>
    private void AddResetButtons()
    {
        foreach (string page in SettingsViewModel.ResettablePages.Append("FileManager"))
        {
            if (FindName("Page" + page) is not StackPanel panel) continue;
            // Text content (not a string) keeps these out of the search results: every page has one.
            var b = new Button
            {
                Style = (Style)FindResource("OutlineButton"), Content = new TextBlock { Text = "Reset this page" }, Tag = page,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0),
                ToolTip = "Puts this page's settings back to their defaults. Nothing is saved until you press Save.",
            };
            System.Windows.Automation.AutomationProperties.SetName(b, "Reset this page");
            b.Click += ResetPage_Click;
            panel.Children.Insert(1, b); // under the page title
        }
    }

    private void ResetPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string page }) return;
        string name = Nav.Children.OfType<RadioButton>().FirstOrDefault(r => r.Tag as string == page)?.Content as string ?? page;
        string keeps = page switch
        {
            "General" => " Profiles and their time rules stay.",
            "Search" => " Aliases stay.",
            "Productivity" => " Macros stay.",
            "FileManager" => " Files' Windows integration (under Advanced) stays.",
            _ => "",
        };
        if (!ConfirmDialog.Ask(this, "RESET THIS PAGE",
                $"Put the settings on \"{name}\" back to their defaults?{keeps} Nothing is saved until you press Save; Cancel keeps your settings.", "Reset", destructive: false))
            return;
        if (page == "FileManager")
        {
            EnsureFilesSettings();
            foreach (var key in new[] { "appearance", "layout", "behaviour", "browsing", "terminal", "editor" }) _files?.Reset(key);
            return;
        }
        _vm.ResetPage(page);
        SyncChoices();
    }

    /// <summary>Selects the pills and radio buttons (made in code, not bound) that match the model again.</summary>
    private void SyncChoices()
    {
        static void Pick(Panel panel, Func<object?, bool> match)
        {
            foreach (var rb in panel.Children.OfType<RadioButton>()) if (match(rb.Tag)) rb.IsChecked = true;
        }
        static bool Same(object? tag, string value) => string.Equals(tag as string, value, StringComparison.OrdinalIgnoreCase);
        (_vm.Theme switch { "dark" => ThemeDark, "light" => ThemeLight, _ => ThemeAuto }).IsChecked = true;
        (_vm.MenuMonitor switch { "active" => MonitorActive, "primary" => MonitorPrimary, _ => MonitorMouse }).IsChecked = true;
        Pick(ColumnPills, t => t is int c && c == _vm.GridColumns);
        Pick(HotkeyPills, t => Same(t, _vm.FallbackHotkey));
        Pick(TextGrabPills, t => Same(t, _vm.TextGrabHotkey));
        Pick(ShellPills, t => Same(t, _vm.CommandShell));
        Pick(EnginePills, t => Same(t, _vm.WebEngine));
        Pick(FileSourcePills, t => Same(t, _vm.FileSearchSource));
    }

    // ---- search ---------------------------------------------------------------------------------

    private readonly EasyApp.Theme.SettingsSearch _search;

    /// <summary>Every page, in sidebar order. Builds the File manager page first, so Files' settings are found too.</summary>
    private IEnumerable<EasyApp.Theme.SettingsSearch.Page> SearchPages()
    {
        EnsureFilesSettings();
        foreach (var rb in Nav.Children.OfType<RadioButton>())
            if (rb.Tag is string tag && FindName("Page" + tag) is Panel root)
                yield return new EasyApp.Theme.SettingsSearch.Page(tag, rb.Content as string ?? tag, root);
    }

    private EasyApp.Theme.SettingsSearch.TextKind Classify(TextBlock tb)
    {
        var style = tb.Style;
        if (style == null) return EasyApp.Theme.SettingsSearch.TextKind.Label;
        if (style == FindResource("Hint")) return EasyApp.Theme.SettingsSearch.TextKind.Hint;
        if (style == FindResource("Section")) return EasyApp.Theme.SettingsSearch.TextKind.Header;
        if (style == FindResource("PageTitle")) return EasyApp.Theme.SettingsSearch.TextKind.Skip;
        return EasyApp.Theme.SettingsSearch.TextKind.Label;
    }

    // ---- pages ----------------------------------------------------------------------------------

    /// <summary>The page shown now (its sidebar Tag, e.g. "General").</summary>
    internal string CurrentPage { get; private set; } = "";

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string page }) return;
        if (_search?.Active == true) _search.Clear(); // picking a page leaves the search
        ShowPage(page);
    }

    /// <summary>Shows one page (by its sidebar Tag) and selects its sidebar entry.</summary>
    internal void ShowPage(string page)
    {
        if (FindName("Page" + page) is not FrameworkElement target) return;
        foreach (var rb in Nav.Children.OfType<RadioButton>())
            if (rb.Tag as string == page && rb.IsChecked != true) rb.IsChecked = true; // runs ShowPage again; harmless
        if (CurrentPage == page) return;
        CurrentPage = page;
        foreach (var p in Pages.Children.OfType<FrameworkElement>())
            p.Visibility = p == target ? Visibility.Visible : Visibility.Collapsed;
        if (page is "FileManager" or "Advanced") EnsureFilesSettings();
        PageScroll.ScrollToTop();
    }

    private FilesSettings? _files;
    private bool _filesTried;

    /// <summary>
    /// Builds Files' settings the first time File manager or Advanced is shown (that loads the file manager's code,
    /// so it isn't done when Settings opens).
    /// </summary>
    private void EnsureFilesSettings()
    {
        if (_filesTried) return;
        _filesTried = true;
        try { _files = FilesLauncher.SettingsFor(this); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Reflection.TargetInvocationException)
        {
            Log.Error("Loading Files' settings failed", ex);
            FilesPagePanel.Children.Add(new TextBlock { Style = (Style)FindResource("Hint"), Text = "Files' settings could not be loaded: " + ex.Message });
            return;
        }
        foreach (var key in new[] { "appearance", "layout", "behaviour", "browsing", "terminal", "editor" })
            if (_files.Sections.TryGetValue(key, out var panel)) FilesPagePanel.Children.Add(panel);
        if (_files.Sections.TryGetValue("integration", out var integration)) FilesIntegrationPanel.Children.Add(integration);
    }

    private void ApplyTitleBarTheme()
    {
        if (new WindowInteropHelper(this).Handle == IntPtr.Zero) return;
        EasyApp.Theme.Palette.ApplyTitleBar(this, ThemeService.IsLight, captionColours: false);
    }

    private void ShowUpdate()
    {
        var u = UpdateService.Available;
        UpdateRow.Visibility = u != null ? Visibility.Visible : Visibility.Collapsed;
        if (u != null) UpdateVersionRun.Text = $"EasyStart {u.Version} is available";
    }

    private void UpdateLink_Click(object sender, RoutedEventArgs e)
    {
        if (UpdateService.Available is { } u) ShellService.Open(u.Url);
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string t }) _vm.Theme = t;
    }

    private void MenuMonitor_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string t }) _vm.MenuMonitor = t;
    }

    private void Accent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string c }) _vm.Accent = c;
    }

    private void ClearRecent_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDialog.Ask(this, "CLEAR RECENT FILES",
                "Clear Windows' list of recently opened files for every app? This empties EasyStart's RECENT card, the recent part of every " +
                "jump list and File Explorer's Recent list. The files themselves are not touched, and items you pinned in jump lists stay. This can't be undone.",
                "Clear", destructive: true)) return;
        try { JumpListService.ClearRecent(); }
        catch (Exception ex) { Log.Error("Clearing recent files failed", ex); }
    }

    private void ChooseIconPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose an icon pack exported by Icon Studio (IconStudio_…)" };
        if (dlg.ShowDialog(this) != true) return;
        if (!IconPackService.LooksLikePack(dlg.FolderName))
        {
            ConfirmDialog.Info(this, "ICON PACK", "No Icon Studio icons were found in that folder. In Icon Studio, use \"Export full icon pack\", then pick the IconStudio_… folder it makes.");
            return;
        }
        _vm.IconPack = dlg.FolderName;
    }

    private void ClearIconPack_Click(object sender, RoutedEventArgs e) => _vm.IconPack = "";

    /// <summary>Marks the one-by-one pack icons to be forgotten on Save (Cancel keeps them).</summary>
    private void ForgetPackIcons_Click(object sender, RoutedEventArgs e)
    {
        _vm.ResetPackIcons = true;
        ForgetPackIconsButton.IsEnabled = false;
    }

    private void OpenIconStudio_Click(object sender, RoutedEventArgs e) => IconStudioLauncher.Open();

    private void RemoveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileRow r }) _vm.RemoveProfile(r);
    }

    private void AddRule_Click(object sender, RoutedEventArgs e) => _vm.AddRule();

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileRuleRow r }) _vm.ProfileRules.Remove(r);
    }

    /// <summary>Picks the profile a time rule switches to.</summary>
    private void RuleProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProfileRuleRow rule } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var p in _vm.Profiles)
        {
            var row = p;
            var item = new MenuItem { Header = p.Name, IsChecked = p.Id == rule.ProfileId };
            item.Click += (_, _) => { rule.ProfileId = row.Id; rule.ProfileName = row.Name; };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SectionUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LayoutRow r }) _vm.MoveSection(r, -1);
    }

    private void SectionDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LayoutRow r }) _vm.MoveSection(r, 1);
    }

    private void ResetLayout_Click(object sender, RoutedEventArgs e) => _vm.ResetLayout();

    private void WidgetUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WidgetToggle w }) _vm.MoveWidget(w, -1);
    }

    private void WidgetDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WidgetToggle w }) _vm.MoveWidget(w, 1);
    }

    private void ShortcutUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShortcutToggle s }) _vm.MoveShortcut(s, -1);
    }

    private void ShortcutDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShortcutToggle s }) _vm.MoveShortcut(s, 1);
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        Search.CommandRunner.ClearHistory();
        ClearHistoryButton.IsEnabled = false;
    }

    private void RemoveAlias_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AliasRow a }) _vm.Aliases.Remove(a);
    }

    private void ResetSearchHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDialog.Ask(this, "RESET SEARCH HISTORY", MainWindow.SearchHistoryResetText, "Reset", destructive: true)) return;
        Search.SearchHistory.Reset();
        ResetSearchHistoryButton.IsEnabled = false;
    }

    /// <summary>The page and sub-header each section name used by commands ("keys", "search", "widgets"…) opens.</summary>
    public static readonly IReadOnlyDictionary<string, (string Page, string Header)> Jumps = new Dictionary<string, (string Page, string Header)>
    {
        ["keys"] = ("Keyboard", nameof(KeysSection)), ["search"] = ("Search", nameof(SearchSection)),
        ["aliases"] = ("Search", nameof(AliasesSection)), ["macros"] = ("Productivity", nameof(MacrosSection)),
        ["widgets"] = ("StartMenu", nameof(WidgetsSection)), ["profiles"] = ("General", nameof(ProfilesSection)),
        ["plugins"] = ("Advanced", nameof(PluginsSection)),
    };

    /// <summary>Shows the page of a section ("keys", "search", "widgets"…) and scrolls to it.</summary>
    public void JumpTo(string section)
    {
        if (!Jumps.TryGetValue(section, out var j)) return;
        ShowPage(j.Page);
        if (FindName(j.Header) is FrameworkElement target)
            Dispatcher.BeginInvoke(() => target.BringIntoView(new Rect(0, 0, 10, 400)), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Records the pressed key combination into the shortcut box.</summary>
    private void Gesture_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ShortcutBinding b }) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return; // move focus / cancel the window as usual
        e.Handled = true;
        if (EasyApp.Theme.KeyGestures.IsModifier(key)) return;
        b.Gesture = key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None
            ? ""
            : EasyApp.Theme.KeyGestures.Format(key, Keyboard.Modifiers);
        _vm.UpdateBindingProblems();
    }

    private void ResetKeys_Click(object sender, RoutedEventArgs e) => _vm.ResetBindings();

    private void ExportBackup_Click(object sender, RoutedEventArgs e) => BackupFlow.Export(this);

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        // This window holds a copy of the old settings; close it so Save can't write them back.
        if (BackupFlow.Import(this)) Close();
    }

    private void ExportSettings_Click(object sender, RoutedEventArgs e) => BackupFlow.ExportSettings(this);

    private void ImportSettings_Click(object sender, RoutedEventArgs e)
    {
        // Same as a backup import: this window's copy of the old settings must not be saved back.
        if (BackupFlow.ImportSettings(this)) Close();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => ShellService.Open(ConfigService.DataDir);

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(EasyApp.Common.AppLog.Folder);
        ShellService.Open(EasyApp.Common.AppLog.Folder);
    }

    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (!ClipboardService.Copy(DiagnosticInfo.Build()))
        {
            ConfirmDialog.Info(this, "DIAGNOSTIC INFO", "The clipboard is busy (another app has it open). Try again in a moment.");
            return;
        }
        CopyDiagnosticsButton.Content = "Copied";
        await Task.Delay(2000);
        CopyDiagnosticsButton.Content = "Copy diagnostic info";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void NewMacro_Click(object sender, RoutedEventArgs e) => _vm.AddMacro();

    private void RemoveMacro_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MacroRow m }) _vm.Macros.Remove(m);
    }

    /// <summary>Lists every registered action by category (macros themselves can't be steps).</summary>
    private void AddStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MacroRow m } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var group in CommandService.All
                     .Where(c => c.Category != "Macros" && !c.Id.StartsWith(MacroService.CommandPrefix, StringComparison.Ordinal))
                     .GroupBy(c => c.Category).OrderBy(g => g.Key))
        {
            var sub = new MenuItem { Header = group.Key };
            foreach (var c in group.OrderBy(c => c.Title))
            {
                var item = new MenuItem { Header = c.Title };
                string id = c.Id;
                item.Click += (_, _) => m.Steps.Add(new MacroStepRow { Command = id });
                sub.Items.Add(item);
            }
            menu.Items.Add(sub);
        }
        menu.IsOpen = true;
    }

    private void StepUp_Click(object sender, RoutedEventArgs e) => MoveStep(sender, -1);
    private void StepDown_Click(object sender, RoutedEventArgs e) => MoveStep(sender, 1);

    private void MoveStep(object sender, int delta)
    {
        if (sender is FrameworkElement { DataContext: MacroStepRow s } && _vm.Macros.FirstOrDefault(m => m.Steps.Contains(s)) is { } m)
            SettingsViewModel.MoveStep(m, s, delta);
    }

    private void RemoveStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MacroStepRow s }) _vm.Macros.FirstOrDefault(m => m.Steps.Contains(s))?.Steps.Remove(s);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.BindingProblem is { } problem)
        {
            ConfirmDialog.Info(this, "KEYBOARD", "Fix this shortcut before saving:\n" + problem);
            return;
        }
        if (_vm.AliasProblem is { } aliasProblem)
        {
            ConfirmDialog.Info(this, "SEARCH", "Fix this alias before saving:\n" + aliasProblem);
            return;
        }
        if (_vm.TimerProblem is { } timerProblem)
        {
            ConfirmDialog.Info(this, "FOCUS TIMER", timerProblem);
            return;
        }
        if (_vm.ProfileProblem is { } profileProblem)
        {
            ConfirmDialog.Info(this, "PROFILES", profileProblem);
            return;
        }
        if (_vm.MacroProblem is { } macroProblem)
        {
            ConfirmDialog.Info(this, "MACROS", "Fix this macro before saving:\n" + macroProblem);
            return;
        }
        if (_vm.PluginProblem is { } prefixProblem)
        {
            ConfirmDialog.Info(this, "SEARCH", "Fix this prefix before saving:\n" + prefixProblem);
            return;
        }
        try
        {
            // Files' settings first (only if its page was opened): it has its own file, and a failure keeps the window open.
            var filesProblems = _files?.Save() ?? new List<string>();
            string? msg = _vm.Save();
            App.Current.ApplySettings();
            if (filesProblems.Count > 0)
                ConfirmDialog.Info(this, "FILES SETTINGS SAVED, WITH PROBLEMS", string.Join("\n", filesProblems));
            if (msg != null)
            {
                ConfirmDialog.Info(this, "STARTUP", msg);
            }
            Close();
        }
        catch (EasyApp.Common.SettingsSaveException ex)
        {
            // Nothing was written: keep the window open so the changes aren't lost.
            ConfirmDialog.Info(this, "SETTINGS NOT SAVED", ex.Message + "\n\nYour changes are still here. Fix the problem, then press Save again.");
        }
        catch (Exception ex)
        {
            Log.Error("Saving settings failed", ex);
            ConfirmDialog.Info(this, "SETTINGS", "Saving failed: " + ex.Message);
        }
    }
}
