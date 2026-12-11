using EasyFile.Core.IO;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

public partial class MainWindow
{
    private FileItem? FocusedFile() => Vm.Active.Targets.FirstOrDefault(i => !i.IsContainer && (i.Source == ItemSource.FileSystem));

    private void RegisterToolCommands()
    {
        const CommandScope W = CommandScope.Window;

        // Stage 2: editor and hex
        Reg("tool.edit", "Edit in text editor", "Tools", "F4", W, () =>
        {
            var f = FocusedFile();
            if (f != null) FilesHost.OpenEditor(f.FullPath);
            else if (Vm.Active.Targets.FirstOrDefault() is { Source: ItemSource.Archive, IsDirectory: false } a) Vm.OpenItem(a);
            else Vm.Toast("Select a file to edit.");
        });
        Reg("tool.hex", "Open in hex editor", "Tools", "F3", W, () =>
        {
            var f = FocusedFile();
            if (f != null) FilesHost.OpenHex(f.FullPath);
            else Vm.Toast("Select a file to view as hex.");
        });
        Reg("tool.newEditor", "New text file in editor", "Tools", "", W, () => Vm.NewFile());

        // Stage 3: search, archives, compare
        Reg("search.open", "Search files…", "Search", "Ctrl+F", W, () =>
        {
            string root = Vm.Active.Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var d = new SearchDialog(root) { Owner = this };
            if (d.ShowDialog() == true && d.Options != null) Vm.RunSearch(d.Options, d.InNewTab);
        });
        Reg("archive.extractHere", "Extract here", "Archive", "", W, () => Vm.Extract("here"));
        Reg("archive.extractFolder", "Extract to folder", "Archive", "", W, () => Vm.Extract("folder"));
        Reg("archive.extractOther", "Extract to other pane", "Archive", "", W, () => Vm.Extract("other"));
        Reg("archive.test", "Test archive integrity", "Archive", "", W, Vm.TestArchive);
        Reg("archive.create", "Create archive (zip / 7z / tar.gz)…", "Archive", "Alt+F5", W, Vm.CreateArchive);
        Reg("archive.addToOther", "Add to .zip in other pane", "Archive", "", W, Vm.AddToArchiveInOther);
        Reg("filter.focus", "Quick filter", "Search", "Ctrl+E", W, () => (Vm.Active == Vm.Left ? LeftPane : RightPane).FocusFilter());
        Reg("filter.clear", "Clear quick filter", "Search", "", W, () => Tab.FilterText = "");
        Reg("search.save", "Save search…", "Search", "", W, () =>
        {
            if (Tab.QueryRoot is { } root && Tab.QueryText is { } q) PaneView.PromptSaveSearch(Vm, root, q);
            else if (Tab.IsFileSystem) PaneView.PromptSaveSearch(Vm, Tab.Path, Tab.FilterText);
            else Vm.Toast("Open a folder and type a filter first.");
        });
        Reg("search.saved", "Run a saved search…", "Search", "", W, () =>
        {
            var list = ConfigService.Current.SavedSearches;
            if (list.Count == 0) { Vm.Toast("No saved searches yet. Type a filter, then Save search."); return; }
            new PaletteWindow(this, "Run a saved search…", list.Select(s => new PaletteEntry(s.Name, $"{s.Query} · {s.Root}", "",
                () => Vm.RunQuerySearch(s.Root, s.Query, newTab: true))).ToList()).Show();
        });
        Reg("tool.compareFiles", "Compare files", "Tools", "", W, Vm.CompareFiles);
        Reg("tool.compareFolders", "Compare / sync folders", "Tools", "", W, Vm.CompareFolders);
        Reg("sync.run", "Run a saved sync pair…", "Tools", "", W, () =>
        {
            var pairs = ConfigService.Current.SyncPairs;
            if (pairs.Count == 0) { Vm.Toast("No saved sync pairs yet. In Compare / sync folders, use Saved pairs > Save this pair."); return; }
            // Opens the compare window with the pair's preview; nothing is changed until Apply with Dry run unticked.
            new PaletteWindow(this, "Run a saved sync pair…", pairs.Select(p => new PaletteEntry(p.Name, $"{p.Left} ↔ {p.Right} · {p.Mode}", "", () =>
            {
                var w = new CompareFoldersWindow(Vm, p.Left, p.Right) { Owner = this };
                w.Show();
                _ = w.Run(p);
            })).ToList()).Show();
        });
        Reg("sync.logs", "Open sync logs folder", "Tools", "", W, () =>
        {
            Directory.CreateDirectory(ConfigService.SyncLogDir);
            Vm.Active.AddTab(ConfigService.SyncLogDir);
        });

        // Stage 4: navigation helpers, settings, tools
        const CommandScope G = CommandScope.Global;
        Reg("app.palette", "Command palette", "App", "Ctrl+Shift+P", G, () => PaletteWindow.ShowCommands(this));
        Reg("nav.quickJump", "Quick jump (bookmarks, recent, drives)", "Navigate", "Ctrl+G", G, () => PaletteWindow.ShowJump(this));
        Reg("app.shortcuts", "Keyboard shortcuts", "App", "F1", G, () => new ShortcutsWindow { Owner = this }.Show());
        Reg("app.settings", "Settings", "App", "Ctrl+,", G, () => SettingsWindow.Open(this));
        Reg("tool.hash", "Checksums (MD5 / SHA)", "Tools", "Ctrl+Alt+H", W, () =>
        {
            var files = SelectedFilePaths();
            if (files.Count > 1) { new HashListWindow(files) { Owner = this }.Show(); return; }
            var f = FocusedFile();
            if (f == null) { Vm.Toast("Select a file."); return; }
            new HashWindow(f.FullPath) { Owner = this }.Show();
        });
        // Id kept from the old "Folder size analyser" window (ids are saved in key bindings); it now opens a disk-usage tab.
        Reg("tool.folderSize", "Analyse this folder (disk usage)", "Tools", "", W, () =>
        {
            string? root = Vm.Active.Targets.FirstOrDefault(i => i.IsContainer && i.Source == ItemSource.FileSystem)?.FullPath ?? Vm.Active.Folder;
            if (root == null) { Vm.Toast("Open a folder or drive first."); return; }
            Vm.Active.AddTab(Location.DiskUsagePrefix + root);
        });
        Reg("tool.duplicates", "Find duplicates", "Tools", "", W, () =>
        {
            var roots = Vm.Active.Targets.Where(i => i.IsDirectory && i.Source == ItemSource.FileSystem).Select(i => i.FullPath).ToList();
            if (roots.Count == 0 && Vm.Active.Folder != null) roots.Add(Vm.Active.Folder);
            if (roots.Count == 0) { Vm.Toast("Open a folder first."); return; }
            new DuplicatesWindow(Vm, roots) { Owner = this }.Show();
        });
        Reg("tool.imageConvert", "Resize / convert images", "Tools", "", W, () =>
        {
            var imgs = Vm.Active.Targets.Where(i => i.Source == ItemSource.FileSystem && FileTypes.IsImage(i.FullPath)).Select(i => i.FullPath).ToList();
            if (imgs.Count == 0) { Vm.Toast("Select one or more images."); return; }
            new ImageToolsWindow(Vm, imgs) { Owner = this }.ShowDialog();
        });
        Reg("rename.undoLast", "Undo last batch rename", "File", "", W, Vm.UndoLastRename);
        Reg("tool.mergeText", "Merge text files", "Tools", "", W, MergeText);
        Reg("tool.split", "Split file into parts", "Tools", "", W, SplitFile);
        Reg("tool.join", "Join split parts (.001)", "Tools", "", W, JoinFile);
        Reg("tool.unblock", "Unblock downloaded files", "Tools", "", W, Unblock);
        Reg("tool.takeOwnership", "Take ownership (admin)", "Tools", "", W, TakeOwnership);
    }

    private List<string> SelectedFilePaths() =>
        Vm.Active.Targets.Where(i => !i.IsDirectory && i.Source == ItemSource.FileSystem).Select(i => i.FullPath).ToList();

    private void MergeText()
    {
        var files = SelectedFilePaths();
        if (files.Count < 2 || Vm.Active.Folder is not { } dir) { Vm.Toast("Select two or more text files (they are joined in list order)."); return; }
        string? name = Dialogs.Input(this, "MERGE", $"Join {files.Count} files, in the order shown, into:", "merged.txt", selectStem: true, ok: "Merge",
            validate: s => !PathParser.IsValidFileName(s, out var e) ? e : File.Exists(Path.Combine(dir, s)) ? "That file already exists." : null);
        if (name == null) return;
        string target = Path.Combine(dir, name);
        var ordered = Vm.Active.Active.Items.Where(i => files.Contains(i.FullPath)).Select(i => i.FullPath).ToList();
        try
        {
            Core.Tools.TextTools.Merge(ordered, target, headers: false);
            Vm.Undo.Push(new Core.Undo.CreateUndo(target, false));
            Vm.RefreshFolders(new[] { dir }, new[] { name });
        }
        catch (Exception ex) { Dialogs.Info(this, "MERGE FAILED", Core.ErrorText.Friendly(ex), error: true); }
    }

    private void SplitFile()
    {
        var f = FocusedFile();
        if (f == null || Vm.Active.Folder is not { } dir) { Vm.Toast("Select a file to split."); return; }
        string? size = Dialogs.Input(this, "SPLIT", $"{f.Name} is {Format.Size(f.Size)}. Size of each part (e.g. 100MB, 4GB):", "100MB", ok: "Split",
            validate: s => { try { return SearchDialog.ParseSize(s) is long n && n >= 1024 ? null : "At least 1KB."; } catch (FormatException e) { return e.Message; } });
        if (size == null) return;
        Vm.Enqueue(Core.Tools.SplitJoin.Split(f.FullPath, SearchDialog.ParseSize(size)!.Value, dir));
    }

    private void JoinFile()
    {
        var f = FocusedFile();
        if (f == null || !System.Text.RegularExpressions.Regex.IsMatch(f.Name, @"\.\d{3}$")) { Vm.Toast("Select the first part (name ends in .001)."); return; }
        var parts = Core.Tools.SplitJoin.Parts(f.FullPath);
        string target = PathParser.MakeUnique(Path.GetDirectoryName(f.FullPath)!, f.Name[..^4]);
        if (!Dialogs.Confirm(this, "JOIN", $"Join {parts.Count} part(s) into \"{Path.GetFileName(target)}\"?", "Join")) return;
        Vm.Enqueue(Core.Tools.SplitJoin.Join(f.FullPath, target));
    }

    private void Unblock()
    {
        var files = SelectedFilePaths();
        if (files.Count == 0) { Vm.Toast("Select downloaded files to unblock."); return; }
        int blocked = files.Count(Core.Tools.TextTools.IsBlocked);
        if (blocked == 0) { Vm.Toast("None of the selected files are marked as downloaded."); return; }
        if (!Dialogs.Confirm(this, "UNBLOCK", $"Remove the \"downloaded from the internet\" mark from {blocked} file(s)? Windows will stop warning before opening them. Only do this for files you trust.", "Unblock"))
            return;
        int done = files.Count(Core.Tools.TextTools.Unblock);
        Vm.Toast($"Unblocked {done} file(s)");
    }

    private async void TakeOwnership()
    {
        var t = Vm.Active.Targets.Where(i => i.Source == ItemSource.FileSystem).ToList();
        if (t.Count != 1) { Vm.Toast("Select one file or folder."); return; }
        var item = t[0];
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        string user = me.Name;
        if (!Dialogs.Confirm(this, "TAKE OWNERSHIP", $"Make {user} the owner of \"{item.Name}\"{(item.IsDirectory ? " and everything inside it" : "")} and grant full control? This changes NTFS permissions and needs administrator rights (UAC prompt).",
                "Continue", destructive: true, detail: item.FullPath))
            return;
        Core.Tools.Ownership.Result r;
        try
        {
            var (path, isDirectory, sid) = (item.FullPath, item.IsDirectory, me.User!);
            r = await Task.Run(() => Core.Tools.Ownership.Take(path, isDirectory, sid, (exe, args) => ShellService.RunElevated(ShellService.SystemExe(exe), args)));
        }
        catch (Exception ex)
        {
            Log.Error("Take ownership failed", ex);
            Dialogs.Info(this, "TAKE OWNERSHIP", Core.ErrorText.Friendly(ex, item.FullPath), error: true);
            return;
        }
        _ = Vm.Active.Active.RefreshAsync();
        switch (r.Outcome)
        {
            case Core.Tools.Ownership.Outcome.Done: Vm.Toast("Ownership taken"); break;
            case Core.Tools.Ownership.Outcome.Cancelled: Vm.Toast("Cancelled."); break;
            case Core.Tools.Ownership.Outcome.IsLink:
                Dialogs.Info(this, "TAKE OWNERSHIP", $"\"{item.Name}\" is a link to another place. Take ownership of the item it points to instead.", error: true);
                break;
            case Core.Tools.Ownership.Outcome.LinkInside:
                Dialogs.Info(this, "TAKE OWNERSHIP", $"This folder contains a link to another place, and Windows would change that place too. The items inside were left as they are. Take ownership of the subfolders you need one by one.\n\nLink: {r.Path}", error: true);
                break;
            case Core.Tools.Ownership.Outcome.HiddenInside:
                Dialogs.Info(this, "TAKE OWNERSHIP", $"EasyFile can't look inside one of the subfolders to check it for links to other places, so the items inside were left as they are. Take ownership of that subfolder first, then try again.\n\nSubfolder: {r.Path}", error: true);
                break;
            default:
                Dialogs.Info(this, "TAKE OWNERSHIP", $"Windows didn't allow everything{(r.Failures > 0 ? $": {r.Failures} item(s) still have no full control for you" : "")}. Details are in the log.\n\nFirst: {r.Path}", error: true);
                break;
        }
    }
}
