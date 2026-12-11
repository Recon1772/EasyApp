using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>The pinned grid: tile menus, folder and web pins, groups (pages) and page dots.</summary>
public partial class MainWindow
{
    private void RegisterPinCommands()
    {
        Reg("pins.addFolder", "Pin a folder…", "Pins", "", PinFolderDialog, keywords: "add folder grid");
        Reg("pins.addUrl", "Pin a web address…", "Pins", "", PinUrlDialog, keywords: "add link url website bookmark");
        Reg("pins.newGroup", "New pin group…", "Pins", "", NewGroupDialog, keywords: "page add group");
        Reg("pins.renameGroup", "Rename pin group…", "Pins", "", () => RenameGroupDialog(_vm.PageIndex), keywords: "page group name");
        Reg("pins.nextPage", "Next pin group", "Pins", "Ctrl+PgDn", () => ShowHomePage(_vm.PageIndex + 1), () => _vm.HasPages, "page group");
        Reg("pins.moveLeft", "Move focused pin left", "Pins", "Ctrl+Shift+Left", () => MoveFocusedPin(-1), () => FocusedPin != null, "reorder earlier");
        Reg("pins.moveRight", "Move focused pin right", "Pins", "Ctrl+Shift+Right", () => MoveFocusedPin(1), () => FocusedPin != null, "reorder later");
        Reg("pins.prevPage", "Previous pin group", "Pins", "Ctrl+PgUp", () => ShowHomePage(_vm.PageIndex - 1), () => _vm.HasPages, "page group");
    }

    private PinTile? FocusedPin => _vm.IsHome ? (Keyboard.FocusedElement as FrameworkElement)?.DataContext as PinTile : null;

    private void MoveFocusedPin(int delta)
    {
        if (FocusedPin is { } tile) MovePinBy(tile, delta);
    }

    /// <summary>Moves a pin one place within its group and keeps the keyboard focus on it.</summary>
    private void MovePinBy(PinTile tile, int delta)
    {
        if (!_vm.MovePinBy(tile, delta)) return;
        int index = _vm.Pinned.IndexOf(tile);
        Dispatcher.BeginInvoke(() => FocusPin(index), System.Windows.Threading.DispatcherPriority.Loaded);
        EasyApp.Theme.Announcer.Say(LiveText, $"{tile.Name} moved to position {index + 1}");
    }

    /// <summary>Back to Home on the given page (wrapping round).</summary>
    private void ShowHomePage(int index)
    {
        _vm.Query = "";
        _vm.Mode = ViewMode.Home;
        int n = _vm.Groups.Count;
        _vm.ShowPage(((index % n) + n) % n);
    }

    private async void Tile_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PinTile tile) return;
        e.Handled = true;
        await ShowTileMenuLogged(tile, (UIElement)sender, atMouse: true);
    }

    /// <summary>For async void event handlers: an error is logged with what failed instead of reaching the global handler bare.</summary>
    private async Task ShowTileMenuLogged(PinTile tile, UIElement target, bool atMouse)
    {
        try { await ShowTileMenu(tile, target, atMouse); }
        catch (Exception ex) { Log.Error($"Tile menu (jump list) for {tile.Name} failed", ex); }
    }

    /// <summary>The hover arrow on an app tile: the same menu, under the tile.</summary>
    private async void JumpArrow_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // not a click on the tile itself, so the app doesn't start
        _dragItem = null;
        if ((sender as FrameworkElement)?.DataContext is not PinTile tile) return;
        var tileBorder = FindTile((DependencyObject)sender);
        await ShowTileMenuLogged(tile, tileBorder ?? (UIElement)sender, atMouse: false);
    }

    private static UIElement? FindTile(DependencyObject d)
    {
        for (var p = System.Windows.Media.VisualTreeHelper.GetParent(d); p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
            if (p is Border { Name: "TileBd" } b) return b;
        return null;
    }

    private async Task ShowTileMenu(PinTile tile, UIElement target, bool atMouse)
    {
        var menu = new ContextMenu();
        if (tile.App is { } jumpApp && ConfigService.Current.ShowJumpLists) await AddJumpList(menu, jumpApp);
        if (!IsVisible || _hiding) return;
        if (tile.App is { } app)
        {
            menu.Items.Add(Item("Open", "", () => Launch(tile)));
            menu.Items.Add(Item("Run as administrator", "", () => Launch(app, admin: true), app.CanRunAsAdmin));
            menu.Items.Add(Item("Open file location", "", () => { AppIndexService.OpenFileLocation(app); HideMenu(); }, app.CanOpenLocation));
        }
        else if (tile.IsFolder)
        {
            menu.Items.Add(Item("Open", "", () => Launch(tile)));
            menu.Items.Add(Item("Open in File Explorer", "", () => { if (ShellService.Open(tile.Target)) HideMenu(); }));
        }
        else if (tile.IsWorkspace)
        {
            menu.Items.Add(Item("Launch", "", () => Launch(tile)));
            menu.Items.Add(Item("Edit workspace…", "", () => OpenWorkspaces(tile.Target)));
        }
        else
        {
            menu.Items.Add(Item("Open in browser", "", () => Launch(tile)));
            menu.Items.Add(Item("Copy address", "", () => { bool ok = ClipboardService.Copy(tile.Target); Toast(ok ? "Address copied" : "Couldn't copy: the clipboard is busy. Try again.", error: !ok); }));
        }
        menu.Items.Add(Item("Move left", "", () => MovePinBy(tile, -1), _vm.Pinned.IndexOf(tile) > 0, "Ctrl+Shift+Left"));
        menu.Items.Add(Item("Move right", "", () => MovePinBy(tile, 1), _vm.Pinned.IndexOf(tile) < _vm.Pinned.Count - 1, "Ctrl+Shift+Right"));
        AddMoveToItems(menu, tile);
        AddPackIconItem(menu, IconPackService.PinKey(tile.Entry), tile.IsFolder ? true : tile.IsApp ? false : null, target);
        menu.Items.Add(Item("Unpin", "", () => { _vm.Unpin(tile); Toast($"Unpinned {tile.Name}"); }));
        if (atMouse) { ShowContextMenu(menu, target); return; }
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>"Move to …" rows, one per other group (the shared menu style has no submenus).</summary>
    private void AddMoveToItems(ContextMenu menu, PinTile tile)
    {
        for (int i = 0; i < _vm.Groups.Count; i++)
        {
            int index = i;
            if (_vm.Groups[i].Id == tile.Entry.Group) continue;
            menu.Items.Add(Item("Move to " + _vm.Groups[i].Name, "", () => _vm.MoveToGroup(tile, index)));
        }
        menu.Items.Add(Item("Move to new group…", "", () =>
        {
            if (AskGroupName("NEW GROUP", "") is not { } name) return;
            _vm.AddGroup(name);
            _vm.MoveToGroup(tile, _vm.Groups.Count - 1);
        }));
    }

    private void AddPin_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Pin a folder…", "", PinFolderDialog));
        menu.Items.Add(Item("Pin a web address…", "", PinUrlDialog));
        menu.Items.Add(Item("New group…", "", NewGroupDialog));
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void PageTitle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { RenameGroupDialog(_vm.PageIndex); e.Handled = true; }
    }

    private void PageTitle_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        int page = _vm.PageIndex;
        var menu = new ContextMenu();
        menu.Items.Add(Item("Rename group…", "", () => RenameGroupDialog(page)));
        menu.Items.Add(Item("New group…", "", NewGroupDialog));
        string into = _vm.Groups.Count > 1 ? _vm.Groups[page == 0 ? 1 : 0].Name : "";
        menu.Items.Add(Item("Delete group" + (_vm.PinCount(page) > 0 ? $" (pins move to {into})" : ""), "",
            () => _vm.DeleteGroup(page), _vm.HasPages));
        AddPackIconItem(menu, IconPackService.GroupKey(_vm.Groups[page]), true, (UIElement)sender);
        ShowContextMenu(menu, (UIElement)sender);
    }

    private void PageDot_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PageDot d) _vm.ShowPage(d.Index);
    }

    private void PageDot_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(PinTile)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void PageDot_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PinTile)) is PinTile tile && (sender as FrameworkElement)?.DataContext is PageDot d)
            _vm.MoveToGroup(tile, d.Index);
        e.Handled = true;
    }

    /// <summary>The wheel scrolls a long page first, and turns the page once it is at the end in that direction.</summary>
    private void Pinned_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_vm.HasPages) return;
        bool down = e.Delta < 0;
        bool atEnd = down ? PinnedScroll.VerticalOffset >= PinnedScroll.ScrollableHeight - 0.5 : PinnedScroll.VerticalOffset <= 0.5;
        if (!atEnd) return;
        _vm.StepPage(down ? 1 : -1);
        PinnedScroll.ScrollToTop();
        e.Handled = true;
    }

    // ---- Dialogs ------------------------------------------------------------------------------

    /// <summary>Runs a dialog without the menu closing behind it, then gives focus back to the search box.</summary>
    private T WithDialog<T>(Func<T> show)
    {
        PreviewPane.Close(); // the preview's handler popup would sit on top of the dialog
        _suppressHide++;
        try { return show(); }
        finally
        {
            _suppressHide--;
            if (IsVisible) { Activate(); SearchBox.Focus(); }
        }
    }

    private string? AskGroupName(string title, string current) =>
        WithDialog(() => InputDialog.Ask(this, title, "Group name", current, "Save")?.First);

    private void NewGroupDialog()
    {
        if (AskGroupName("NEW GROUP", "") is { } name) { ShowHomePage(_vm.PageIndex); _vm.AddGroup(name); }
    }

    private void RenameGroupDialog(int index)
    {
        if (index < 0 || index >= _vm.Groups.Count) return;
        if (AskGroupName("RENAME GROUP", _vm.Groups[index].Name) is { } name) _vm.RenameGroup(index, name);
    }

    private void PinFolderDialog()
    {
        string? folder = WithDialog(() =>
        {
            try
            {
                var dlg = new OpenFolderDialog { Title = "Pin a folder to the grid" };
                return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
            }
            catch (Exception ex) { Log.Error("Folder picker failed", ex); return null; }
        });
        if (folder == null) return;
        ShowHomePage(_vm.PageIndex);
        _vm.PinFolder(folder);
    }

    private void PinUrlDialog()
    {
        var answer = WithDialog(() => InputDialog.Ask(this, "PIN A WEB ADDRESS", "Address (http or https)", "", "Pin",
            "Name (optional)", "", (url, _) => PinLayout.NormalizeUrl(url) == null ? "Type a web address such as github.com or https://example.org." : null));
        if (answer is not { } a) return;
        ShowHomePage(_vm.PageIndex);
        _vm.PinUrl(a.First, a.Second);
    }
}
