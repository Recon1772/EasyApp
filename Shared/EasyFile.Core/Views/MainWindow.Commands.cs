using System.Windows;
using System.Windows.Input;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

public partial class MainWindow
{
    private void Reg(string id, string title, string cat, string gesture, CommandScope scope, Action run, Func<bool>? can = null) =>
        CommandService.Register(new AppCommand { Id = id, Title = title, Category = cat, DefaultGesture = gesture, Scope = scope, Execute = run, CanExecute = can });

    private TabViewModel Tab => Vm.Active.Active;

    private void ToggleExplorerTakeover()
    {
        bool on = !ConfigService.Current.WinETakeover;
        ConfigService.Current.WinETakeover = on;
        ConfigService.Save();
        FilesHost.ApplyIntegration(); // standalone; EasyStart follows config.json
        Vm.Toast(on ? "Win+E and \"Show in folder\" now open EasyFile" : "Win+E and \"Show in folder\" open File Explorer again");
    }

    private void RegisterCommands()
    {
        const CommandScope G = CommandScope.Global, W = CommandScope.Window, L = CommandScope.List;

        // File
        Reg("file.open", "Open", "File", "Enter", L, () => Vm.OpenSelected());
        Reg("file.openSystem", "Open with default app", "File", "Shift+Enter", L, () => Vm.OpenSelected(forceSystem: true));
        Reg("file.copyToOther", "Copy to other pane", "File", "F5", W, () => Vm.CopyOrMoveToOther(false));
        Reg("file.moveToOther", "Move to other pane", "File", "F6", W, () => Vm.CopyOrMoveToOther(true));
        Reg("file.rename", "Rename / batch rename", "File", "F2", L, Vm.Rename);
        Reg("file.delete", "Delete to Recycle Bin", "File", "Del|F8", L, Vm.DeleteToBin);
        Reg("file.deletePermanent", "Delete permanently", "File", "Shift+Del|Shift+F8", L, Vm.DeletePermanently);
        Reg("file.newFolder", "New folder", "File", "F7|Ctrl+Shift+N", W, Vm.NewFolder);
        Reg("file.newFile", "New text file", "File", "Ctrl+Alt+N", W, () => Vm.NewFile());
        Reg("file.newLink", "New symbolic link / junction", "File", "", W, Vm.NewLink);

        // Edit
        Reg("edit.copy", "Copy", "Edit", "Ctrl+C", L, () => Vm.ClipboardCopy(false));
        Reg("edit.cut", "Cut", "Edit", "Ctrl+X", L, () => Vm.ClipboardCopy(true));
        Reg("edit.paste", "Paste", "Edit", "Ctrl+V", L, Vm.ClipboardPaste);
        Reg("edit.pasteShortcut", "Paste shortcut", "Edit", "", W, Vm.PasteShortcut);
        Reg("file.share", "Share…", "File", "", L, Vm.Share);
        Reg("window.new", "New window", "Window", "Ctrl+N", G, Vm.NewWindow);
        Reg("edit.undo","Undo last file operation", "Edit", "Ctrl+Z", W, Vm.UndoLast);
        Reg("edit.redo", "Redo last undone file operation", "Edit", "Ctrl+Y", W, Vm.RedoLast);
        Reg("edit.copyPath", "Copy full path", "Edit", "Ctrl+Shift+C", W, () => Vm.CopyPathText("full"));
        Reg("edit.copyName", "Copy name", "Edit", "", W, () => Vm.CopyPathText("name"));
        Reg("edit.copyUnix", "Copy as Unix path", "Edit", "", W, () => Vm.CopyPathText("unix"));
        Reg("edit.copyWsl", "Copy as WSL path", "Edit", "", W, () => Vm.CopyPathText("wsl"));

        // Select
        Reg("select.all", "Select all", "Select", "Ctrl+A", L, () => Vm.Active.SelectWhere?.Invoke(_ => true));
        Reg("select.none", "Select none", "Select", "Ctrl+Shift+A", L, () => Vm.Active.SelectWhere?.Invoke(_ => false));
        Reg("select.invert", "Invert selection", "Select", "Ctrl+I", L, Vm.InvertSelection);
        // List scope: numpad +/- must not fire while the sidebar or a tab header has focus.
        Reg("select.pattern", "Select by pattern", "Select", "Ctrl+Alt+A|Add", L, () => Vm.SelectByPattern());
        Reg("select.deselectPattern", "Deselect by pattern", "Select", "Ctrl+Alt+D|Subtract", L, () => Vm.SelectByPattern(deselect: true));
        Reg("select.sameType", "Select same type", "Select", "Ctrl+Alt+T", L, Vm.SelectSameType);

        // Navigate
        Reg("nav.back", "Back", "Navigate", "Alt+Left|BrowserBack", W, () => _ = Tab.GoBackAsync());
        Reg("nav.forward", "Forward", "Navigate", "Alt+Right|BrowserForward", W, () => _ = Tab.GoForwardAsync());
        Reg("nav.up", "Up one folder", "Navigate", "Backspace|Alt+Up", L, () => _ = Tab.GoUpAsync());
        Reg("nav.editPath", "Edit path", "Navigate", "Ctrl+L|Alt+D", W, () => Vm.Active.EditPath?.Invoke());
        Reg("nav.home", "Go to home folder", "Navigate", "Alt+Home", W, () => _ = Tab.NavigateAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Reg("nav.thisPc", "Go to This PC", "Navigate", "", W, () => _ = Tab.NavigateAsync(Core.IO.PathParser.ThisPC));
        Reg("nav.recycleBin", "Open Recycle Bin", "Navigate", "", W, () => _ = Tab.NavigateAsync(Core.IO.PathParser.RecycleBin));

        // Panes & tabs
        // Tab in the left list goes to the right list; in the right list (or with one pane) it can't run, so the key
        // passes on and moves focus as usual. Otherwise the lists would trap the keyboard.
        Reg("pane.tabRight", "Go to right pane (Tab)", "Pane", "Tab", L, Vm.SwitchPane, () => !Vm.SinglePane && Vm.Active == Vm.Left);
        Reg("pane.switch", "Switch pane", "Pane", "", L, Vm.SwitchPane, () => !Vm.SinglePane);
        Reg("pane.nextArea", "Focus next area (sidebar, panes, tool strip, header)", "Pane", "Ctrl+F6", G, FocusNextArea);
        Reg("pane.openInOther", "Open in other pane", "Pane", "Ctrl+Shift+O", W, Vm.OpenInOtherPane);
        Reg("pane.sameFolder", "Same folder in other pane", "Pane", "Ctrl+Shift+=", W, () => { if (Vm.SinglePane) Vm.SinglePane = false; _ = Vm.Other.Active.NavigateAsync(Tab.Path); });
        Reg("pane.swap", "Swap panes", "Pane", "Ctrl+U", W, Vm.SwapPanes);
        Reg("tab.new", "New tab", "Tab", "Ctrl+T", G, () => Vm.Active.AddTab(Tab.IsSearch ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Tab.Usage?.Root ?? Tab.Path));
        Reg("tab.close", "Close tab", "Tab", "Ctrl+W|Ctrl+F4", G, () => Vm.Active.CloseTab());
        Reg("tab.next", "Next tab", "Tab", "Ctrl+Tab", G, () => Vm.Active.NextTab(1));
        Reg("tab.prev", "Previous tab", "Tab", "Ctrl+Shift+Tab", G, () => Vm.Active.NextTab(-1));
        Reg("tab.reopen", "Reopen closed tab", "Tab", "Ctrl+Shift+T", G, () => Vm.Active.ReopenClosed());
        Reg("tab.openInNew", "Open folder in new tab", "Tab", "Ctrl+Enter", L, Vm.OpenInNewTab);
        Reg("tab.duplicate", "Duplicate tab", "Tab", "Ctrl+Shift+K", G, () => Vm.Active.DuplicateTab());
        Reg("tab.moveToOther", "Move tab to other pane", "Tab", "Ctrl+Shift+M", G, () => Vm.MoveTabToOther());
        Reg("tab.closeOthers", "Close other tabs", "Tab", "", G, () => Vm.Active.CloseOthers());
        Reg("workspace.save", "Save tabs as workspace…", "Workspace", "", W, SaveWorkspace);
        Reg("workspace.open", "Open workspace…", "Workspace", "Ctrl+Alt+W", W, () => PickWorkspace("Open a workspace…", Vm.OpenWorkspace));
        Reg("workspace.delete", "Delete workspace…", "Workspace", "", W, () => PickWorkspace("Delete a workspace…", w =>
        {
            if (Dialogs.Confirm(this, "DELETE WORKSPACE", $"Delete the workspace \"{w.Name}\"? Your folders are not touched.", "Delete", destructive: true)) Vm.DeleteWorkspace(w.Name);
        }));

        // View
        Reg("view.refresh", "Refresh", "View", "Ctrl+R", W, () => _ = Tab.RefreshAsync());
        Reg("view.details", "Details view", "View", "Ctrl+1", W, () => Tab.View = "details");
        Reg("view.list", "List view", "View", "Ctrl+2", W, () => Tab.View = "list");
        Reg("view.grid", "Grid view", "View", "Ctrl+3", W, () => Tab.View = "grid");
        Reg("view.cycle", "Next view (details, list, grid)", "View", "", W, () => Tab.View = Tab.View == "grid" ? "details" : TabViewModel.StepView(Tab.View, 1));
        Reg("view.toggleHidden", "Show / hide hidden files", "View", "Ctrl+H", W, Vm.ToggleHidden);
        Reg("view.toggleExtensions", "Show / hide file name extensions", "View", "", W, Vm.ToggleExtensions);
        Reg("view.sidebar", "Toggle sidebar", "View", "Ctrl+B", W, ToggleSidebar);
        Reg("view.singlePane", "Toggle single pane", "View", "F9", G, () => Vm.SinglePane = !Vm.SinglePane);
        Reg("view.preview", "Toggle preview pane", "View", "Ctrl+P", G, () => ToggleSidePanel("preview"));
        Reg("view.properties", "Toggle properties panel", "View", "Alt+Enter", W,() => ToggleSidePanel("properties"));
        Reg("view.bookmark", "Bookmark folder", "View", "Ctrl+D", W, Vm.BookmarkCurrent);
        Reg("view.density", "Toggle dense / comfortable layout", "View", "Ctrl+Shift+D", W, () =>
        {
            ConfigService.Current.Density = ConfigService.Current.Density == "dense" ? "comfortable" : "dense";
            ConfigService.Save();
            ThemeService.Apply();
            Vm.Toast(ConfigService.Current.Density == "dense" ? "Dense layout" : "Comfortable layout");
        });
        Reg("view.theme", "Switch light / dark theme", "View", "Ctrl+Shift+L", W, () =>
        {
            if (FilesHost.FollowsHostTheme) { Vm.Toast("Files follows EasyStart's theme. Change it in EasyStart settings."); return; }
            ConfigService.Current.Theme = ThemeService.IsLight ? "dark" : "light";
            ConfigService.Save();
            ThemeService.Apply();
            Vm.Toast($"{(ThemeService.IsLight ? "Light" : "Dark")} theme. Settings > Theme > Follow Windows switches back.");
        });
        Reg("view.reduceMotion", "Reduce animations: turn on or off", "View", "", W, () =>
        {
            if (FilesHost.FollowsHostTheme) { Vm.Toast("Files follows EasyStart's Reduce animations setting. Change it in EasyStart settings."); return; }
            ConfigService.Current.ReduceMotion = !ConfigService.Current.ReduceMotion;
            ConfigService.Save();
            ThemeService.Apply();
            Vm.Toast(ConfigService.Current.ReduceMotion ? "Reduce animations on." : "Reduce animations off.");
        });
        Reg("view.iconStyle", "Switch glyph / Windows icons", "View", "", W, () =>
        {
            ConfigService.Current.IconStyle = ConfigService.Current.IconStyle == "real" ? "glyph" : "real";
            ConfigService.Save();
            foreach (var p in new[] { Vm.Left, Vm.Right }) foreach (var t in p.Tabs) foreach (var i in t.Items) i.ResetIcon();
        });

        // Shell & system
        Reg("menu.context", "Context menu", "Shell", "Shift+F10|Apps", L, ShowContextMenuForFocus);
        Reg("shell.menu", "Show more options (Windows right-click menu)", "Shell", "Ctrl+Shift+F10", W, () =>
        {
            var pos = Mouse.GetPosition(this);
            Vm.ShellMenu(PointToScreen(pos));
        });
        Reg("shell.properties", "Windows properties dialog", "Shell", "Ctrl+Alt+Enter", W, Vm.ShowWindowsProperties);
        Reg("terminal.open", "Open terminal here", "Shell", "Ctrl+Shift+`", W, () => Vm.OpenTerminalHere());
        Reg("terminal.openAdmin", "Open terminal here as administrator", "Shell", "", W, () => Vm.OpenTerminalHere(true));
        Reg("terminal.toggle", "Toggle terminal pane", "Shell", "Ctrl+`", G, ToggleTerminal);
        Reg("terminal.follow", "Terminal: follow folder on / off", "Shell", "Ctrl+Shift+F", W,() => { EnsureTerminal(); _terminal!.ToggleFollow(); });
        Reg("explorer.reveal", "Show in File Explorer", "Shell", "Ctrl+Alt+E", W, Vm.RevealInExplorer);
        Reg("integration.explorerTakeover", "Open EasyFile instead of File Explorer: on / off", "Shell", "", G, ToggleExplorerTakeover);
        Reg("bin.restore", "Restore from Recycle Bin", "Recycle Bin", "", W, () => Vm.RestoreFromBin(), () => Tab.IsRecycleBin);
        Reg("bin.empty", "Empty Recycle Bin", "Recycle Bin", "", W, Vm.EmptyRecycleBin);
        Reg("tool.folderSizes", "Calculate folder sizes", "Tools", "Ctrl+Shift+S", W, Vm.CalculateFolderSizes);
        Reg("net.add", "Add network location", "Navigate", "", W, Vm.AddNetworkLocation);
        Reg("remote.add", "Add SFTP / FTP server", "Navigate", "", W, Vm.AddRemote);
        Reg("cloud.keep", "Always keep on this device", "Cloud", "", W, () => Vm.SetCloudKeep(true), () => Tab.IsCloud);
        Reg("cloud.free", "Free up space", "Cloud", "", W, () => Vm.SetCloudKeep(false), () => Tab.IsCloud);
    }

    private void SaveWorkspace()
    {
        string? name = Dialogs.Input(this, "SAVE WORKSPACE", "Name for the tabs open in both panes. A workspace with the same name is replaced.", "", ok: "Save",
            validate: s => s.Trim().Length == 0 ? "Type a name." : null);
        if (name != null) Vm.SaveWorkspace(name.Trim());
    }

    private void PickWorkspace(string prompt, Action<Workspace> run)
    {
        var list = ConfigService.Current.Workspaces;
        if (list.Count == 0) { Vm.Toast("No workspaces yet. Use \"Save tabs as workspace…\" first."); return; }
        var entries = list.Select(w => new PaletteEntry(w.Name,
            string.Join("  ·  ", w.Panes.Select(p => $"{p.Tabs.Count} tab{(p.Tabs.Count == 1 ? "" : "s")}")), "", () => run(w))).ToList();
        new PaletteWindow(this, prompt, entries).Show();
    }

    private void ShowContextMenuForFocus()
    {
        var pane = Vm.Active == Vm.Left ? LeftPane : RightPane;
        // Windows' menu opens at the focused row (or the list's middle), like Explorer's Shift+F10.
        var list = pane.FileList;
        FrameworkElement at = list.FocusedFile is { } f && list.ItemContainerGenerator.ContainerFromItem(f) is FrameworkElement row ? row : list;
        if (Vm.WindowsMenu(at.PointToScreen(new Point(Math.Min(40, at.ActualWidth / 2), at.ActualHeight / 2)), Vm.Active.Targets.Count > 0)) return;
        var menu = ContextMenus.Build(Vm, Vm.Active.Targets.Count > 0);
        menu.PlacementTarget = pane.FileList;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Center;
        menu.IsOpen = true;
    }
}
