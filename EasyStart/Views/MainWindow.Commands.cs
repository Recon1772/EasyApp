using System.Windows;
using EasyApp.Common;
using EasyStart.Search;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>Every EasyStart action, registered once so the palette, shortcuts and Settings > Keyboard see it.</summary>
public partial class MainWindow
{
    /// <summary>The app that was selected in search when the palette opened (for Pin / Unpin).</summary>
    private AppEntry? _paletteTarget;

    /// <summary>The search result selected when the palette opened, for "Set alias".</summary>
    private LaunchItem? _paletteResult;

    private LaunchItem? AliasTarget => (_vm.IsCommands ? _paletteResult : _vm.IsSearch ? _vm.SelectedResult : null) is { HistoryKey: not null } r ? r : null;

    /// <summary>The search result the result actions work on (the one selected when the palette opened, from the palette).</summary>
    private LaunchItem? ResultTarget => (_vm.IsCommands ? _paletteResult : _vm.IsSearch ? _vm.SelectedResult : null) is { IsNotice: false } r ? r : null;

    private AppEntry? TargetApp => _vm.IsCommands ? _paletteTarget : _vm.IsSearch ? _vm.SelectedResult as AppEntry : null;

    /// <param name="destructive">Clears or resets data without asking: refused from the command line and links.</param>
    private static void Reg(string id, string title, string category, string gesture, Action run, Func<bool>? can = null, string keywords = "", bool destructive = false) =>
        CommandService.Register(new Command { Id = id, Title = title, Category = category, DefaultGesture = gesture, Execute = run, CanExecute = can, Keywords = keywords, Destructive = destructive });

    private void RegisterCommands()
    {
        Reg("app.palette", "Command palette", "App", "Ctrl+Shift+P", ShowPalette, keywords: "commands actions");
        Reg("app.settings", "EasyStart settings", "App", "Ctrl+,", () => App.Current.OpenSettings(), keywords: "preferences options");
        Reg("app.keyboard", "Keyboard shortcuts", "App", "", () => App.Current.OpenSettings("keys"), keywords: "remap keys bindings");
        Reg("app.checkUpdates", "Check for updates now", "App", "", CheckUpdatesNow, keywords: "update version release new");
        Reg("view.home","Show pinned apps", "View", "", () => { _vm.Query = ""; _vm.Mode = ViewMode.Home; });
        Reg("view.allApps", "Show all apps", "View", "", () => AllApps_Click(this, new RoutedEventArgs()), keywords: "list a-z");
        Reg("view.clipboard", "Clipboard history", "Clipboard", "Ctrl+Shift+V", () => { _vm.ShowClipboard(); SearchBox.Focus(); }, keywords: "paste copied");
        Reg("clipboard.clear", "Clear clipboard history (keeps pinned)", "Clipboard", "", () => ClearClips_Click(this, new RoutedEventArgs()), () => _vm.HasClips);
        Reg("app.pin", "Pin selected app", "Apps", "", () => { if (TargetApp is { } a) { _vm.Pin(a); Toast($"Pinned {a.Name}"); } },
            () => TargetApp is { } a && !_vm.IsPinned(a));
        Reg("app.unpin", "Unpin selected app", "Apps", "", () => { if (TargetApp is { } a) { _vm.Unpin(a); Toast($"Unpinned {a.Name}"); } },
            () => TargetApp is { } a && _vm.IsPinned(a));
        Reg("files.open", "Open Files", "Apps", "", () => { FilesLauncher.Open(); HideMenu(); }, keywords: "file manager explorer");
        // Its own global key (config textGrabHotkey) works with the menu closed; this command is the palette's way in.
        TextGrabService.ApplyHotkey();
        Reg("textGrab.start", "Grab text from screen", "Tools", "", () => { HideMenu(animate: false); TextGrabService.Start(delayMs: 200); },
            keywords: "ocr copy text screenshot recognise read picture extract");
        RegisterPinCommands();
        RegisterJumpListCommands();
        RegisterQuickToggleCommands();
        RegisterWidgetCommands();
        RegisterLayoutCommands();
        RegisterProfileCommands();
        RegisterIconPackCommands();
        RegisterWorkspaceCommands();

        Reg("backup.export", "Export settings backup…", "Backup", "", () => { HideMenu(animate: false); BackupFlow.Export(null); }, keywords: "save settings file sync");
        Reg("backup.import", "Import settings backup…", "Backup", "", () => { HideMenu(animate: false); BackupFlow.Import(null); }, keywords: "restore settings file sync");

        // Appearance. Files opened from EasyStart follows these too.
        foreach (var (value, label) in new[] { ("auto", "Follow Windows"), ("dark", "Dark"), ("light", "Light") })
            Reg("theme." + value, "Theme: " + label, "Appearance", "", () => SetAppearance(theme: value),
                () => ConfigService.Current.Theme != value, "colour mode dark light");
        foreach (var (name, hex) in EasyApp.Theme.Palette.AccentPresets)
            Reg("accent." + name.Replace(" ", "").ToLowerInvariant(), "Accent: " + name, "Appearance", "", () => SetAppearance(accent: hex),
                () => !string.Equals(ConfigService.Current.Accent, hex, StringComparison.OrdinalIgnoreCase), "colour color");
        Reg("accent.wallpaper", "Accent from wallpaper: turn on or off", "Appearance", "", () =>
        {
            ConfigService.Current.AccentFromWallpaper = !ConfigService.Current.AccentFromWallpaper;
            ConfigService.Save();
            ThemeService.Apply();
            Toast(ConfigService.Current.AccentFromWallpaper ? "Accent from wallpaper on" : "Accent from wallpaper off");
        }, () => !SafeMode.IsOn, "colour color background picture");
        Reg("appearance.reduceMotion", "Reduce animations: turn on or off", "Appearance", "", () =>
        {
            ConfigService.Current.ReduceMotion = !ConfigService.Current.ReduceMotion;
            ConfigService.Save();
            ThemeService.Apply();
            Toast(ConfigService.Current.ReduceMotion ? "Reduce animations on" : "Reduce animations off");
        }, keywords: "motion animation accessibility zoom");

        // Search plugins: on/off from the palette; prefixes and the rest live in Settings > Search.
        Reg("search.settings", "Search settings", "Search", "", () => App.Current.OpenSettings("search"), keywords: "plugins prefix calculator web commands");
        foreach (var p in SearchPlugins.All)
            Reg("search.toggle." + p.Id, "Search: turn " + p.Name.ToLowerInvariant() + " on or off", "Search", "",
                () =>
                {
                    SearchPlugins.SetEnabled(p.Id, !SearchPlugins.IsSwitchedOn(p));
                    Toast($"Search: {p.Name.ToLowerInvariant()} {(SearchPlugins.IsSwitchedOn(p) ? "on" : "off")}");
                }, keywords: "plugin enable disable");
        Reg("window.switch", "Switch window", "Windows", "Ctrl+Tab", ShowWindowSwitcher,
            () => SearchPlugins.Get(WindowSwitcherPlugin.PluginId) is { } w && SearchPlugins.IsEnabled(w), "open windows alt tab task");
        ProcessPlugin.Confirm = (title, message, button) => WithDialog(() => ConfirmDialog.Ask(this, title, message, button, destructive: true));
        ProcessPlugin.Inform = (title, message) => ConfirmDialog.Info(IsVisible ? this : null, title, message);
        Reg("process.search", "End or restart a running app…", "Search", "", () => { _vm.Mode = ViewMode.Home; SetQuery("kill "); SearchBox.Focus(); },
            () => SearchPlugins.Get(ProcessPlugin.PluginId) is { } pp && SearchPlugins.IsEnabled(pp), "kill end task manager process close frozen not responding restart");
        Reg("search.clearHistory", "Search: clear command history", "Search", "", () => { CommandRunner.ClearHistory(); Toast("Command history cleared"); },
            () => CommandRunner.History.Count > 0, "run commands", destructive: true);
        // Result actions (also in each result's right-click menu).
        Reg("result.openLocation", "Open file location of selected result", "Search", "Ctrl+Enter", () => { if (ResultTarget is { } r) OpenLocation(r); },
            () => ResultTarget is { } r && ResultActions.PathOf(r) != null, "folder files show in folder");
        Reg("result.runAdmin", "Run selected result as administrator", "Search", "Ctrl+Shift+Enter", () => { if (ResultTarget is { } r) RunAsAdmin(r); },
            () => ResultTarget is { } r && ResultActions.CanRunAsAdmin(r), "elevated uac admin");
        Reg("result.copyPath", "Copy path of selected result", "Search", "Ctrl+Shift+C", () => { if (ResultTarget is { } r) CopyPath(r); },
            () => ResultTarget is { } r && ResultActions.PathOf(r) != null, "clipboard file name");
        Reg("result.openWith", "Open selected result with…", "Search", "", () => { if (ResultTarget is { } r) OpenWith(r); },
            () => ResultTarget is { } r && ResultActions.CanOpenWith(r), "program app choose");
        // Space stays a space in the search box, so the preview has its own key.
        Reg("result.preview", "Preview selected file (open or close)", "Search", "Ctrl+Shift+Space", TogglePreview,
            () => _vm.IsSearch && (PreviewPane.IsOpen || PreviewPanel.CanPreview(_vm.SelectedResult)), "quick look peek space");
        Reg("search.setAlias", "Set alias for selected result…", "Search", "", () => { if (AliasTarget is { } i) SetAliasDialog(i); },
            () => AliasTarget != null, "short name nickname shortcut keyword");
        Reg("search.aliases", "Manage search aliases", "Search", "", () => App.Current.OpenSettings("aliases"), keywords: "short name nickname");
        Reg("search.resetHistory", "Reset search history…", "Search", "", ResetSearchHistoryDialog,
            () => ConfigService.Current.SearchHistory.Count > 0, "learned ranking frecency privacy forget");
        Reg("plugins.manage", "Manage plugins", "Plugins", "", () => App.Current.OpenSettings("plugins"), keywords: "extensions add-ons outside scripts");
        PluginVerbs.RunAction = RunPluginAction;

        // Every tile in the right-hand column (Power ones keep their confirmation).
        foreach (var s in CatalogService.Shortcuts.Where(s => s.Id != CatalogService.ClipboardId))
            Reg("shortcut." + s.Id, s.Name, s.Group, "", () => RunShortcut(s), keywords: s.Keywords);

        RegisterMacroCommands(); // last: its search words name the other commands
    }

    /// <summary>Asks for the short name of a search result; an empty name removes its alias.</summary>
    private void SetAliasDialog(LaunchItem item)
    {
        var all = ConfigService.Current.SearchAliases;
        var answer = WithDialog(() => InputDialog.Ask(this, "ALIAS", $"Short name for {item.Name} (empty removes it)",
            SearchAliases.AliasOf(all, item), "Save",
            validate: (a, _) => a.Trim().Length == 0 ? null : SearchAliases.Problem(all, a, item.HistoryKey!)));
        if (answer == null) return;
        SearchAliases.Set(all, answer.Value.First, item);
        ConfigService.Save();
    }

    private void ResetSearchHistoryDialog()
    {
        if (!WithDialog(() => ConfirmDialog.Ask(this, "RESET SEARCH HISTORY", SearchHistoryResetText, "Reset", destructive: true))) return;
        SearchHistory.Reset();
        _vm.RefreshSearch();
    }

    public const string SearchHistoryResetText =
        "Forget which results you open most? Search goes back to ranking by name only. Aliases are kept. This can't be undone.";

    /// <summary>Palette "Check for updates now": ignores the daily limit, still needs both switches.</summary>
    private async void CheckUpdatesNow()
    {
        HideMenu(animate: false);
        const string title = "UPDATES";
        if (!UpdateService.IsEnabled(ConfigService.Current))
        {
            ConfirmDialog.Info(null, title, "Turn on \"Allow network features\" and \"Check for updates\" in Settings > Privacy first.");
            return;
        }
        if (!await UpdateService.CheckAsync())
        {
            ConfirmDialog.Info(null, title, "Couldn't get the latest release from GitHub. It will be tried again tomorrow, or run this again later.");
            return;
        }
        ConfirmDialog.Info(null, title, UpdateService.Available is { } u
            ? $"EasyStart {u.Version} is available (you have {UpdateService.CurrentVersion}). Open it from the red dot in the Start menu or in Settings."
            : $"You have the latest version ({UpdateService.CurrentVersion}).");
    }

    private void SetAppearance(string? theme = null, string? accent = null)
    {
        if (theme != null) ConfigService.Current.Theme = theme;
        if (accent != null) { ConfigService.Current.Accent = accent; ConfigService.Current.AccentFromWallpaper = false; }
        ConfigService.Save();
        ThemeService.Apply();
        Toast(theme != null ? $"Theme: {(theme == "auto" ? "follow Windows" : theme)}" : "Accent changed");
    }

    /// <summary>Lists every open window by typing the switcher's prefix into the search box.</summary>
    private void ShowWindowSwitcher()
    {
        if (SearchPlugins.Get(WindowSwitcherPlugin.PluginId) is not { } w || SearchPlugins.PrefixOf(w) is not { Length: > 0 } prefix) return;
        _vm.Mode = ViewMode.Home;
        SetQuery(prefix);
        SearchBox.Focus();
    }

    private void ShowPalette()
    {
        _paletteTarget = _vm.IsSearch ? _vm.SelectedResult as AppEntry : null;
        _paletteResult = _vm.IsSearch ? _vm.SelectedResult : null;
        _vm.ShowCommands();
        SearchBox.Focus();
    }
}
