using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>Builds the right-click menu from registered commands. Missing commands are simply left out.</summary>
public static class ContextMenus
{
    /// <summary>Left out of the Windows menu: Windows' own menu already has them (its verbs are routed to these commands).</summary>
    private static readonly HashSet<string> WindowsHas = new() { "file.open", "file.openSystem", "edit.cut", "edit.copy", "edit.paste",
        "file.rename", "file.delete", "shell.properties", "file.share", "edit.pasteShortcut" };
    private static readonly HashSet<string> WindowsHasTitles = new() { "Open with…", "Send to", "Show more options" };
    /// <summary>Shown directly at the top of the Windows menu; everything else of Files' goes in its sub-menu.</summary>
    private static readonly HashSet<string> TopOfWindowsMenu = new() { "tab.openInNew", "pane.openInOther", "edit.copyPath",
        "file.copyToOther", "file.moveToOther", "view.bookmark" };

    /// <summary>Files' entries for the Windows right-click menu, from the same items as the themed menu.</summary>
    public static Interop.ShellContextMenu.OwnItems ForWindowsMenu(MainViewModel vm, bool onItem)
    {
        var menu = Build(vm, onItem);
        var top = new List<object>();
        var more = new List<object>();
        foreach (var o in menu.Items.Cast<object>().ToList())
        {
            if (o is Separator)
            {
                if (more.Count > 0 && more[^1] is not Separator) more.Add(o);
                continue;
            }
            if (o is not MenuItem mi) continue;
            string? id = mi.Tag as string;
            if (id != null && WindowsHas.Contains(id) || mi.Header is string h && WindowsHasTitles.Contains(h)) continue;
            (id != null && TopOfWindowsMenu.Contains(id) ? top : more).Add(mi);
        }
        while (more.Count > 0 && more[^1] is Separator) more.RemoveAt(more.Count - 1);
        return new Interop.ShellContextMenu.OwnItems(top, more, "EasyFile");
    }

    public static ContextMenu Build(MainViewModel vm, bool onItem)
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        FilesHost.UseTheme(menu);
        var tab = vm.Active.Active;
        var targets = vm.Active.Targets;
        var first = targets.FirstOrDefault();
        bool fs = tab.IsFileSystem || tab.IsSearch;

        void Cmd(ItemsControl parent, string id, string? title = null)
        {
            var c = CommandService.Get(id);
            if (c == null || !(c.CanExecute?.Invoke() ?? true)) return;
            var mi = new MenuItem { Header = title ?? c.Title, InputGestureText = c.Gesture.Split('|')[0], Tag = id };
            mi.Click += (_, _) => CommandService.Safe(c);
            parent.Items.Add(mi);
        }
        void Act(ItemsControl parent, string title, Action a)
        {
            var mi = new MenuItem { Header = title };
            mi.Click += (_, _) => { try { a(); } catch (Exception ex) { vm.Toast(Core.ErrorText.Friendly(ex), true); } };
            parent.Items.Add(mi);
        }
        void Sep(ItemsControl parent)
        {
            if (parent.Items.Count > 0 && parent.Items[^1] is not Separator) parent.Items.Add(new Separator());
        }
        MenuItem Sub(string title) { var m = new MenuItem { Header = title }; menu.Items.Add(m); return m; }

        if (tab.IsRecycleBin)
        {
            if (onItem)
            {
                Act(menu, "Restore", () => vm.RestoreFromBin());
                Act(menu, "Delete permanently…", vm.DeleteFromBinPermanently);
                Sep(menu);
            }
            Act(menu, "Empty Recycle Bin…", vm.EmptyRecycleBin);
            Cmd(menu, "view.refresh");
            return menu;
        }

        if (tab.IsRemote)
        {
            // Files on a server: transfer, rename, delete (permanent), new folder. Nothing opens in place.
            if (onItem && first != null)
            {
                if (first.IsContainer) { Cmd(menu, "file.open", "Open"); Cmd(menu, "tab.openInNew", "Open in new tab"); }
                Cmd(menu, "file.copyToOther", "Download to other pane");
                Cmd(menu, "file.rename");
                Act(menu, "Delete on server…", vm.DeletePermanently);
                Sep(menu);
            }
            Cmd(menu, "file.newFolder", "New folder");
            Cmd(menu, "view.refresh");
            return menu;
        }

        if (onItem && first != null)
        {
            Cmd(menu, "file.open", first.IsContainer ? "Open" : "Open");
            if (first.IsContainer)
            {
                Cmd(menu, "tab.openInNew", "Open in new tab");
                Cmd(menu, "pane.openInOther", "Open in other pane");
            }
            else if (first.Source == ItemSource.FileSystem)
            {
                Cmd(menu, "file.openSystem", "Open with default app");
                Act(menu, "Open with…", () => ShellService.OpenWith(vm.Window, first.FullPath));
                Cmd(menu, "tool.edit");
                Cmd(menu, "tool.hex");
            }
            Sep(menu);
        }

        if (tab.IsArchive)
        {
            Cmd(menu, "archive.extractOther", "Extract to other pane");
            Cmd(menu, "archive.extractHere", "Extract here…");
            Cmd(menu, "archive.test");
            Sep(menu);
        }

        if (fs)
        {
            if (onItem)
            {
                Cmd(menu, "edit.cut");
                Cmd(menu, "edit.copy");
                Cmd(menu, "edit.copyPath", "Copy full path");
            }
            if (tab.IsFileSystem) Cmd(menu, "edit.paste");
            if (tab.IsFileSystem && !onItem) Cmd(menu, "edit.pasteShortcut");
            if (!onItem && tab.IsFileSystem) Cmd(menu, "edit.copyPath", "Copy folder path");
            Sep(menu);
            if (onItem)
            {
                Cmd(menu, "file.copyToOther");
                Cmd(menu, "file.moveToOther");
                Cmd(menu, "file.rename");
                Cmd(menu, "file.delete");
                Cmd(menu, "file.deletePermanent");
                Sep(menu);
                if (tab.IsCloud)
                {
                    Cmd(menu, "cloud.keep");
                    Cmd(menu, "cloud.free");
                    Sep(menu);
                }
                var copyPath = Sub("Copy path as");
                Act(copyPath, "Name", () => vm.CopyPathText("name"));
                Act(copyPath, "Quoted path", () => vm.CopyPathText("quoted"));
                Act(copyPath, "Unix path (/c/…)", () => vm.CopyPathText("unix"));
                Act(copyPath, "WSL path (/mnt/c/…)", () => vm.CopyPathText("wsl"));
            }
        }

        if (tab.IsFileSystem)
        {
            var newMenu = Sub("New");
            Cmd(newMenu, "file.newFolder", "Folder");
            Cmd(newMenu, "file.newFile", "Text file");
            foreach (var t in MainViewModel.Templates())
                Act(newMenu, "From template: " + Path.GetFileName(t), () => vm.NewFile(t));
            // File types Windows offers under New (Word document, Bitmap image, …).
            if (ShellPlaces.NewTypes.Count > 0) Sep(newMenu);
            foreach (var t in ShellPlaces.NewTypes)
                Act(newMenu, $"{t.Name} ({t.Extension})", () => vm.NewOfType(t));
            Sep(newMenu);
            Act(newMenu, "Open templates folder", () => _ = vm.Active.Active.NavigateAsync(MainViewModel.TemplatesFolder));
            Cmd(newMenu, "file.newLink", "Symbolic link / junction…");
        }

        if (onItem && fs)
        {
            var arch = Sub("Archive");
            if (first != null && first.Source == ItemSource.FileSystem && !first.IsDirectory && ArchiveService.IsArchive(first.FullPath))
            {
                Cmd(arch, "archive.extractHere", "Extract here…");
                Cmd(arch, "archive.extractFolder", "Extract to folder");
                Cmd(arch, "archive.extractOther", "Extract to other pane");
                Cmd(arch, "archive.test", "Test integrity");
                Sep(arch);
            }
            Cmd(arch, "archive.create", "Create archive…");
            if (vm.Other.Active.IsArchive || vm.Other.Focused is { } of && ArchiveService.CanAddTo(of.FullPath))
                Cmd(arch, "archive.addToOther", "Add to archive in other pane");
            if (arch.Items.Count == 0) menu.Items.Remove(arch);

            var tools = Sub("Tools");
            Cmd(tools, "tool.hash", "Checksums…");
            Cmd(tools, "tool.compareFiles", "Compare files…");
            Cmd(tools, "tool.compareFolders", "Compare folders…");
            Cmd(tools, "tool.folderSize", "Analyse this folder");
            Cmd(tools, "tool.duplicates", "Find duplicates…");
            Sep(tools);
            Cmd(tools, "tool.imageConvert", "Resize / convert images…");
            Cmd(tools, "tool.mergeText", "Merge text files…");
            Cmd(tools, "tool.split", "Split file…");
            Cmd(tools, "tool.join", "Join split file…");
            Sep(tools);
            Cmd(tools, "tool.unblock", "Unblock downloaded files");
            Cmd(tools, "tool.takeOwnership", "Take ownership… (admin)");
            Cmd(tools, "tool.folderSizes", "Calculate folder sizes");
            if (tools.Items.Count == 0) menu.Items.Remove(tools);
        }

        // Only when EasyStart hosts us: hand one folder, drive, shortcut or file (its type) to Icon Studio.
        if (onItem && first != null && targets.Count == 1 && first.Source is ItemSource.FileSystem or ItemSource.Drive
            && FilesHost.ChangeIconHandler is { } changeIcon)
        {
            Sep(menu);
            Act(menu, "Change icon…", () => changeIcon(first.FullPath));
        }

        if (onItem && targets.Count > 0 && targets.All(t => t.Source == ItemSource.FileSystem && !t.IsDirectory)) Cmd(menu, "file.share", "Share");

        // Send to: the user's Send To folder, dropped on the way Explorer does it.
        if (onItem && targets.Count > 0 && targets.All(t => t.Source == ItemSource.FileSystem) && vm.Window is { } owner)
        {
            var sendTo = Sub("Send to");
            var paths = targets.Select(t => t.FullPath).ToList();
            foreach (var (name, path) in Interop.ShellContextMenu.SendToTargets())
                Act(sendTo, name, () =>
                {
                    if (!Interop.ShellContextMenu.SendTo(owner, path, paths)) vm.Toast($"\"{name}\" did not accept these items", true);
                });
            if (sendTo.Items.Count == 0) menu.Items.Remove(sendTo);
        }

        Sep(menu);
        if (onItem) Cmd(menu, "view.properties", "Properties");
        if (tab.IsFileSystem || onItem) Cmd(menu, "shell.properties", "Windows properties");
        if (tab.IsFileSystem) Cmd(menu, "view.bookmark", onItem ? "Bookmark" : "Bookmark this folder");
        if (tab.IsFileSystem || (onItem && fs))
        {
            Sep(menu);
            var shell = new MenuItem { Header = "Show more options", InputGestureText = CommandService.Get("shell.menu")?.Gesture ?? "" };
            shell.Click += (_, _) =>
            {
                var w = vm.Window;
                if (w == null) return;
                var p = w.PointToScreen(Mouse.GetPosition(w));
                w.Dispatcher.BeginInvoke(() => vm.ShellMenu(p));
            };
            menu.Items.Add(shell);
        }
        if (!onItem)
        {
            Sep(menu);
            Cmd(menu, "view.refresh");
            Cmd(menu, "view.toggleHidden");
            Cmd(menu, "view.toggleExtensions");
            Cmd(menu, "terminal.open");
        }
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        return menu;
    }
}
