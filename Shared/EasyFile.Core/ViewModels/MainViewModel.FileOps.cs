using System.Text;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Rename;
using EasyFile.Core.Undo;
using EasyFile.Services;
using EasyFile.Views;

namespace EasyFile.ViewModels;

public sealed partial class MainViewModel
{
    private TabViewModel Tab => Active.Active;

    private bool RequireFolder(out string folder)
    {
        folder = Active.Folder ?? "";
        if (folder.Length > 0) return true;
        Toast(Tab.IsArchive ? "This works in a normal folder. Inside an archive, use Extract (F5)." : "Open a folder first.", error: true);
        return false;
    }

    private List<string> TargetPaths(PaneViewModel? pane = null) =>
        (pane ?? Active).Targets.Where(i => i.Source == ItemSource.FileSystem || i.Source == ItemSource.Drive).Select(i => i.FullPath).ToList();

    // ---- open -------------------------------------------------------------------------------

    public async void OpenItem(FileItem item, PaneViewModel? pane = null, bool forceSystem = false)
    {
        pane ??= Active;
        var tab = pane.Active;
        try
        {
            if (item.Source == ItemSource.RecycleBin) { RestoreFromBin(new[] { item }); return; }
            if (item.Source == ItemSource.Archive)
            {
                if (item.IsDirectory) { await tab.NavigateAsync(item.FullPath); return; }
                // Files inside archives open from a temp copy: view only, changes are not written back.
                string temp = await Task.Run(() => ArchiveService.ExtractToTemp(tab.Location!.ArchiveFile!, item.ArchiveKey!, ArchivePasswords.Get(tab.Location.ArchiveFile!)));
                if (FileTypes.IsExecutableOrScript(temp)) { if (ShellService.ConfirmRun(Window, temp) == "edit") FilesHost.OpenEditor(temp, readOnly: true); return; }
                if (FileTypes.IsKnownText(temp) && ConfigService.Current.OpenTextInEditor) FilesHost.OpenEditor(temp, readOnly: true);
                else ShellService.OpenDefault(Window, temp);
                Toast("Opened a temporary copy from the archive (read-only).");
                return;
            }
            if (item.Source == ItemSource.Remote && !item.IsContainer) { Toast("Files on a server open from a local copy: copy it to a local folder (F5) first."); return; }
            if (item.IsContainer) { await tab.NavigateAsync(item.FullPath); return; }
            if (item.SearchLine > 0 && !forceSystem && !FileTypes.IsExecutableOrScript(item.FullPath)) { FilesHost.OpenEditor(item.FullPath, line: item.SearchLine); return; }
            OpenFile(item.FullPath, tab, forceSystem);
        }
        catch (Exception ex)
        {
            Log.Error("Open failed", ex);
            Toast(Core.ErrorText.Friendly(ex, item.FullPath), error: true);
        }
    }

    public async void OpenFile(string path, TabViewModel? tab = null, bool forceSystem = false)
    {
        try { await OpenFileAsync(path, tab, forceSystem); }
        catch (Exception ex)
        {
            Log.Error("Open failed: " + path, ex);
            Toast(Core.ErrorText.Friendly(ex, path), error: true);
        }
    }

    private async Task OpenFileAsync(string path, TabViewModel? tab, bool forceSystem)
    {
        if (!File.Exists(path)) { Toast($"\"{Path.GetFileName(path)}\" no longer exists.", error: true); return; }
        if (!forceSystem && ConfigService.Current.ArchivesAsFolders && ArchiveService.IsArchive(path) && tab != null)
        {
            if (ArchiveService.IsEncrypted(path) && ArchivePasswords.Get(path) == null)
            {
                string? pw = Dialogs.Input(Window, "PASSWORD", $"\"{Path.GetFileName(path)}\" is encrypted. Enter its password (kept in memory for this session only).");
                if (pw == null) return;
                ArchivePasswords.Set(path, pw);
            }
            await tab.NavigateAsync(path);
            return;
        }
        if (FileTypes.IsExecutableOrScript(path))
        {
            if (ShellService.ConfirmRun(Window, path) == "edit") FilesHost.OpenEditor(path);
            return;
        }
        if (!forceSystem && ConfigService.Current.OpenTextInEditor && FileTypes.IsKnownText(path)) { FilesHost.OpenEditor(path); return; }
        ShellService.OpenDefault(Window, path);
    }

    public void OpenSelected(bool forceSystem = false)
    {
        var t = Active.Targets;
        if (t.Count == 0) return;
        if (t.Count > 1 && t.All(i => !i.IsContainer))
        {
            if (t.Count > 10 && !Dialogs.Confirm(Window, "OPEN MANY", $"Open {t.Count} files at once?", "Open all")) return;
            foreach (var i in t) OpenItem(i, Active, forceSystem);
            return;
        }
        OpenItem(t[0], Active, forceSystem);
    }

    public void OpenInOtherPane()
    {
        var f = Active.Focused;
        string? path = f is { IsContainer: true } ? f.FullPath : Tab.Path;
        if (SinglePane) SinglePane = false;
        _ = Other.Active.NavigateAsync(path);
    }

    public void OpenInNewTab()
    {
        var folders = Active.Targets.Where(i => i.IsContainer).ToList();
        if (folders.Count == 0) { Active.AddTab(Tab.Path); return; }
        foreach (var f in folders.Take(10)) Active.AddTab(f.FullPath, activate: f == folders[^1]);
    }

    public void SwapPanes()
    {
        string a = Left.Active.Path, b = Right.Active.Path;
        _ = Left.Active.NavigateAsync(b);
        _ = Right.Active.NavigateAsync(a);
    }

    // ---- copy / move ----------------------------------------------------------------------

    public void CopyOrMoveToOther(bool move)
    {
        var src = Active;
        var dst = Other;
        if (src == dst) { Toast("Turn off single-pane mode (F9) to copy between panes, or use Ctrl+C / Ctrl+V.", error: true); return; }
        var items = src.Targets;
        if (items.Count == 0) { Toast("Select something first."); return; }
        var dstTab = dst.Active;
        if (src.Active.IsRemote || dstTab.IsRemote) { CopyRemote(src, dst, move); return; }

        // From an archive: extract into the other pane.
        if (src.Active.IsArchive)
        {
            if (!dstTab.IsFileSystem) { Toast("The other pane must show a folder to extract into.", error: true); return; }
            if (move) Toast("Items cannot be moved out of an archive; extracting a copy instead.");
            var loc = src.Active.Location!;
            Enqueue(ArchiveService.ExtractJob(loc.ArchiveFile!, items.Select(i => i.ArchiveKey!).ToList(), loc.ArchiveInner, dstTab.Path,
                UiConflictResolver.Instance, ArchivePasswords.Get(loc.ArchiveFile!)));
            return;
        }
        if (src.Active.IsRecycleBin) { Toast("Use Restore for items in the Recycle Bin.", error: true); return; }
        var paths = TargetPaths(src);

        // Into an archive: add (zip only).
        if (dstTab.IsArchive)
        {
            var loc = dstTab.Location!;
            if (!ArchiveService.CanAddTo(loc.ArchiveFile!)) { Toast("Adding files works for .zip archives only.", error: true); return; }
            if (move) { Toast("Moving into an archive is not supported; adding copies instead."); }
            Enqueue(ArchiveService.AddToZipJob(loc.ArchiveFile!, paths, loc.ArchiveInner, UiConflictResolver.Instance));
            return;
        }
        if (!dstTab.IsFileSystem) { Toast("The other pane does not show a folder.", error: true); return; }

        string dest = dstTab.Path;
        bool ask = move ? ConfigService.Current.ConfirmMove : ConfigService.Current.ConfirmCopy;
        if (ask)
        {
            string? edited = Dialogs.Input(Window, move ? "MOVE" : "COPY", $"{(move ? "Move" : "Copy")} {Describe(items)} to:", dest, ok: move ? "Move" : "Copy",
                validate: s => Directory.Exists(PathParser.Parse(s, Tab.FolderPath).Path) ? null : "That folder does not exist.");
            if (edited == null) return;
            dest = PathParser.Parse(edited, Tab.FolderPath).Path;
        }
        StartCopy(paths, dest, move);
    }

    public void StartCopy(IReadOnlyList<string> paths, string dest, bool move)
    {
        if (paths.Count == 0) return;
        Enqueue(ShellCopyJob.Create(paths, dest, new CopyOptions { Move = move, Verify = ConfigService.Current.VerifyAfterCopy }, UiConflictResolver.Instance));
    }

    private static string Describe(IReadOnlyList<FileItem> items) =>
        items.Count == 1 ? $"\"{items[0].Name}\"" : $"{items.Count} items";

    // ---- delete ---------------------------------------------------------------------------

    /// <summary>Del: Recycle Bin. Never permanent, even when the bin is not available.</summary>
    public void DeleteToBin()
    {
        if (Tab.IsRecycleBin) { DeleteFromBinPermanently(); return; }
        if (Tab.IsRemote) { DeleteRemote(); return; }
        if (Tab.IsArchive) { Toast("Deleting inside archives is not supported. Extract, change, and re-create the archive instead.", error: true); return; }
        var items = Active.Targets.Where(i => i.Source == ItemSource.FileSystem).ToList();
        if (items.Count == 0) return;
        var paths = items.Select(i => i.FullPath).ToList();
        if (!WindowsRecycleBin.DriveHasRecycleBin(paths[0], out var why))
        {
            Dialogs.Info(Window, "NO RECYCLE BIN", why ?? "This drive has no Recycle Bin.", error: true);
            return;
        }
        if (ConfigService.Current.ConfirmRecycle)
        {
            var (ok, dontAsk) = Dialogs.ConfirmWithCheck(Window, "DELETE", $"Move {Describe(items)} to the Recycle Bin? Ctrl+Z restores {(items.Count == 1 ? "it" : "them")}.",
                "Move to Recycle Bin", "Don't ask again for the Recycle Bin");
            if (!ok) return;
            if (dontAsk) { ConfigService.Current.ConfirmRecycle = false; ConfigService.Save(); }
        }
        Enqueue(DeleteJobs.Recycle(paths));
    }

    /// <summary>Shift+Del: permanent, always confirmed with item count and total size.</summary>
    public async void DeletePermanently()
    {
        if (Tab.IsRecycleBin) { DeleteFromBinPermanently(); return; }
        if (Tab.IsRemote) { DeleteRemote(); return; }
        if (Tab.IsArchive) { Toast("Deleting inside archives is not supported.", error: true); return; }
        var paths = TargetPaths();
        if (paths.Count == 0) return;
        Toast("Counting…");
        int count, unreadable;
        long bytes;
        try { (count, bytes, unreadable) = await Task.Run(() => DeleteJobs.MeasureWithUnreadable(paths)); }
        catch (Exception ex)
        {
            Log.Error("Counting items to delete failed", ex);
            Toast("Could not count the items to delete: " + Core.ErrorText.Friendly(ex, paths[0]), error: true);
            return;
        }
        string list = string.Join("\n", paths.Take(8).Select(Path.GetFileName)) + (paths.Count > 8 ? $"\n… and {paths.Count - 8} more" : "");
        string unread = unreadable > 0 ? $" {unreadable:N0} folder(s) could not be read, so there may be more items than shown." : "";
        if (!Dialogs.Confirm(Window, "DELETE PERMANENTLY",
                $"Permanently delete {count:N0} item{(count == 1 ? "" : "s")} ({Format.Size(bytes)})? They will not go to the Recycle Bin and this cannot be undone.{unread}",
                $"Delete {count:N0} permanently", destructive: true, detail: list))
            return;
        Enqueue(DeleteJobs.Permanent(paths));
    }

    // ---- recycle bin view ---------------------------------------------------------------------

    public void RestoreFromBin(IReadOnlyList<FileItem>? items = null)
    {
        items ??= Active.Targets;
        var recycled = items.Where(i => i.Recycled != null).Select(i => i.Recycled!).ToList();
        if (recycled.Count == 0) return;
        Enqueue(new FileJob($"Restore {recycled.Count} item(s)", job =>
        {
            job.TotalItems = recycled.Count;
            foreach (var r in recycled)
            {
                job.Checkpoint();
                job.CurrentItem = r.OriginalPath;
                if (!WindowsRecycleBin.Restore(r, out var err)) job.AddError(r.OriginalPath, err ?? "Restore failed.");
                job.AffectedFolders.Add(r.OriginalFolder);
                job.ItemDone();
            }
            job.Summary = $"{job.DoneItems - job.ErrorCount} restored";
        }, "delete"));
    }

    public void DeleteFromBinPermanently()
    {
        var recycled = Active.Targets.Where(i => i.Recycled != null).Select(i => i.Recycled!).ToList();
        if (recycled.Count == 0) return;
        if (!Dialogs.Confirm(Window, "DELETE PERMANENTLY", $"Permanently delete {recycled.Count} item(s) ({Format.Size(recycled.Sum(r => r.Size))}) from the Recycle Bin? This cannot be undone.",
                "Delete permanently", destructive: true))
            return;
        Enqueue(new FileJob($"Purge {recycled.Count} item(s) from Recycle Bin", job =>
        {
            foreach (var r in recycled)
                if (!WindowsRecycleBin.DeletePermanently(r, out var err)) job.AddError(r.OriginalPath, err ?? "Failed.");
        }, "delete"));
    }

    public void EmptyRecycleBin()
    {
        var all = WindowsRecycleBin.Instance.List();
        if (all.Count == 0) { Toast("The Recycle Bin is already empty."); return; }
        if (!Dialogs.Confirm(Window, "EMPTY RECYCLE BIN", $"Permanently delete all {all.Count:N0} items ({Format.Size(all.Sum(a => a.Size))}) in the Recycle Bin? This cannot be undone.",
                "Empty Recycle Bin", destructive: true))
            return;
        var hwnd = ShellService.Hwnd(Window);
        Enqueue(new FileJob("Empty Recycle Bin", job =>
        {
            job.Indeterminate = true;
            if (!WindowsRecycleBin.Empty(hwnd, out var err)) job.AddError("", err ?? "Failed.");
        }, "delete"));
    }

    // ---- rename -----------------------------------------------------------------------------

    public void Rename()
    {
        if (Tab.IsRemote) { RenameRemote(); return; }
        if (!Tab.IsFileSystem && !Tab.IsSearch) { Toast("Rename works in folders and search results.", error: true); return; }
        var items = Active.Targets.Where(i => i.Source == ItemSource.FileSystem).ToList();
        if (items.Count == 0) return;
        if (items.Count > 1) { BatchRenameWindow.Show(Window, items.Select(i => i.FullPath).ToList(), this); return; }
        var item = items[0];
        string dir = Path.GetDirectoryName(item.FullPath)!;
        string? newName = Dialogs.Input(Window, "RENAME", "", item.Name, selectStem: !item.IsDirectory, ok: "Rename", validate: s =>
        {
            s = s.Trim();
            if (!PathParser.IsValidFileName(s, out var err)) return err;
            string target = Path.Combine(dir, s);
            if (!string.Equals(s, item.Name, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target)))
                return "An item with this name already exists here.";
            return null;
        });
        if (newName == null) return;
        newName = newName.Trim();
        if (newName == item.Name) return;
        if (!item.IsDirectory && !string.Equals(Path.GetExtension(newName), Path.GetExtension(item.Name), StringComparison.OrdinalIgnoreCase) &&
            !Dialogs.Confirm(Window, "CHANGE EXTENSION", $"Change the extension from \"{Path.GetExtension(item.Name)}\" to \"{Path.GetExtension(newName)}\"? The file may open with a different app.", "Change"))
            return;
        Enqueue(RenameJob(item.FullPath, newName));
    }

    /// <summary>
    /// One rename through Windows' file operation engine: a file in use gets Windows' Retry/Skip, a protected
    /// folder the admin prompt. Batch rename keeps <see cref="ApplyRenames"/> (it needs temp names for swaps).
    /// </summary>
    internal static FileJob RenameJob(string path, string newName) =>
        new($"Rename \"{Path.GetFileName(path)}\" to \"{newName}\"", job =>
        {
            job.TotalItems = 1;
            job.AffectedFolders.Add(Path.GetDirectoryName(path)!);
            var op = new ShellFileOperation();
            op.Rename(path, newName);
            var r = op.Run(job, job.SetFraction, out bool cancelled)[0];
            if (r.Done)
            {
                string to = r.NewPath ?? Path.Combine(Path.GetDirectoryName(path)!, newName);
                job.UndoEntry = new RenameUndo(path, to);
                job.Outputs.Add(to);
                job.ItemDone();
            }
            if (cancelled) throw new OperationCanceledException();
        }, "rename");

    public bool ApplyRenames(IReadOnlyList<RenamePreview> previews)
    {
        try
        {
            var pairs = BatchRename.Apply(previews);
            if (pairs.Count > 0) Undo.Push(new RenameUndo(pairs));
            var dirs = pairs.Select(p => Path.GetDirectoryName(p.To)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            RefreshFolders(dirs, pairs.Select(p => Path.GetFileName(p.To)).ToList());
            Toast(pairs.Count == 1 ? $"Renamed to {Path.GetFileName(pairs[0].To)}" : $"Renamed {pairs.Count} items");
            return true;
        }
        catch (Exception ex)
        {
            Dialogs.Info(Window, "RENAME FAILED", ex is RenameIncompleteException ? ex.Message : Core.ErrorText.Friendly(ex) + " Nothing was renamed.", error: true);
            return false;
        }
    }

    public void RefreshFolders(IReadOnlyCollection<string> folders, IReadOnlyList<string>? select = null)
    {
        foreach (var pane in new[] { Left, Right })
            foreach (var tab in pane.Tabs)
            {
                if (tab.IsSearch) { tab.PruneMissing(); continue; }
                if (tab.IsFileSystem && folders.Any(f => PathParser.PathEquals(f, tab.Path)))
                {
                    _ = tab.RefreshAsync();
                    if (select != null && pane.Active == tab) pane.SelectNames?.Invoke(select);
                }
            }
    }

    // ---- create -------------------------------------------------------------------------

    public void NewFolder()
    {
        if (Tab.IsRemote) { NewRemoteFolder(); return; }
        if (!RequireFolder(out var dir)) return;
        string suggested = Path.GetFileName(PathParser.MakeUnique(dir, "New folder"));
        string? name = Dialogs.Input(Window, "NEW FOLDER", "", suggested, ok: "Create", validate: s => ValidateNew(dir, s));
        if (name == null) return;
        string path = Path.Combine(dir, name.Trim());
        try
        {
            Directory.CreateDirectory(path);
            Undo.Push(new CreateUndo(path, true));
            RefreshFolders(new[] { dir }, new[] { name.Trim() });
        }
        catch (Exception ex) { Toast(Core.ErrorText.Friendly(ex, path), error: true); }
    }

    public void NewFile(string? template = null)
    {
        if (!RequireFolder(out var dir)) return;
        string ext = template != null ? Path.GetExtension(template) : ".txt";
        string suggested = Path.GetFileName(PathParser.MakeUnique(dir, "New file" + ext));
        string? name = Dialogs.Input(Window, "NEW FILE", template != null ? $"From template {Path.GetFileName(template)}" : "", suggested, selectStem: true, ok: "Create", validate: s => ValidateNew(dir, s));
        if (name == null) return;
        string path = Path.Combine(dir, name.Trim());
        try
        {
            if (template != null) File.Copy(template, path, overwrite: false);
            else using (new FileStream(path, FileMode.CreateNew)) { }
            Undo.Push(new CreateUndo(path, false));
            RefreshFolders(new[] { dir }, new[] { name.Trim() });
            if (template == null && ConfigService.Current.OpenTextInEditor && FileTypes.IsKnownText(path)) FilesHost.OpenEditor(path);
        }
        catch (Exception ex) { Toast(Core.ErrorText.Friendly(ex, path), error: true); }
    }

    /// <summary>New → a file type Windows registers (ShellNew: empty file, built-in data or its template).</summary>
    public void NewOfType(ShellNewType type)
    {
        if (!RequireFolder(out var dir)) return;
        string suggested = Path.GetFileName(PathParser.MakeUnique(dir, ShellPlaces.SuggestedName(type)));
        string? name = Dialogs.Input(Window, "NEW FILE", type.Name, suggested, selectStem: true, ok: "Create", validate: s => ValidateNew(dir, s));
        if (name == null) return;
        string path = Path.Combine(dir, name.Trim());
        try
        {
            ShellPlaces.Create(type, path);
            Undo.Push(new CreateUndo(path, false));
            RefreshFolders(new[] { dir }, new[] { name.Trim() });
        }
        catch (Exception ex) { Toast(Core.ErrorText.Friendly(ex, path), error: true); }
    }

    public static string TemplatesFolder => Path.Combine(ConfigService.DataDir, "templates");

    public static IReadOnlyList<string> Templates()
    {
        try
        {
            if (!Directory.Exists(TemplatesFolder))
            {
                Directory.CreateDirectory(TemplatesFolder);
                File.WriteAllText(Path.Combine(TemplatesFolder, "Markdown.md"), "# Title\n\n");
                File.WriteAllText(Path.Combine(TemplatesFolder, "Script.ps1"), "#Requires -Version 5.1\n[CmdletBinding()]\nparam()\n\n");
                File.WriteAllText(Path.Combine(TemplatesFolder, "Web page.html"), "<!doctype html>\n<html lang=\"en\">\n<head><meta charset=\"utf-8\"><title></title></head>\n<body>\n</body>\n</html>\n");
                File.WriteAllText(Path.Combine(TemplatesFolder, "Data.json"), "{\n}\n");
            }
            return Directory.GetFiles(TemplatesFolder).OrderBy(f => f).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    private static string? ValidateNew(string dir, string s)
    {
        s = s.Trim();
        if (!PathParser.IsValidFileName(s, out var err)) return err;
        string target = Path.Combine(dir, s);
        return File.Exists(target) || Directory.Exists(target) ? "An item with this name already exists here." : null;
    }

    /// <summary>Symbolic link or junction. Symlinks need admin (or Developer Mode): we offer a UAC prompt.</summary>
    public void NewLink()
    {
        if (!RequireFolder(out var dir)) return;
        var target = Active.Focused ?? Other.Focused;
        string initialTarget = target?.FullPath ?? "";
        string? targetPath = Dialogs.Input(Window, "NEW LINK", "Link target (file or folder):", initialTarget, ok: "Next",
            validate: s => File.Exists(s.Trim('"')) || Directory.Exists(s.Trim('"')) ? null : "The target does not exist.");
        if (targetPath == null) return;
        targetPath = targetPath.Trim('"');
        bool isDir = Directory.Exists(targetPath);
        int kind = isDir ? Dialogs.Choose(Window, "LINK TYPE", "Junctions work without admin rights but only for local folders. Symbolic links need administrator rights (or Developer Mode).",
            new[] { "Junction", "Symbolic link", "Cancel" }) : 1;
        if (kind < 0 || kind == 2) return;
        string? name = Dialogs.Input(Window, "LINK NAME", "", Path.GetFileName(targetPath.TrimEnd('\\')) + " - link", ok: "Create", validate: s => ValidateNew(dir, s));
        if (name == null) return;
        string link = Path.Combine(dir, name.Trim());
        try
        {
            if (kind == 0) Junction.Create(link, targetPath);
            else
            {
                try
                {
                    if (isDir) Directory.CreateSymbolicLink(link, targetPath); else File.CreateSymbolicLink(link, targetPath);
                }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) == 1314)
                {
                    // cmd would expand %name% in a path, and here it runs as administrator.
                    if (link.Contains('%') || targetPath.Contains('%'))
                    {
                        Toast("A symbolic link with % in its name or target needs Developer Mode (Settings > System > For developers); it can't be made with a UAC prompt.", error: true);
                        return;
                    }
                    if (!Dialogs.Confirm(Window, "ADMIN NEEDED", "Creating a symbolic link needs administrator rights. Continue with a UAC prompt?", "Continue")) return;
                    ShellService.RunElevated(ShellService.SystemExe("cmd.exe"), ShellService.MklinkArgs(link, targetPath, isDir));
                }
            }
            if (File.Exists(link) || Directory.Exists(link))
            {
                Undo.Push(new CreateUndo(link, isDir));
                RefreshFolders(new[] { dir }, new[] { name.Trim() });
            }
            else Toast("The link was not created.", error: true);
        }
        catch (Exception ex) { Toast(Core.ErrorText.Friendly(ex, link), error: true); }
    }

    // ---- clipboard ------------------------------------------------------------------------

    public void ClipboardCopy(bool cut)
    {
        var paths = TargetPaths();
        if (paths.Count == 0) return;
        FileClipboard.Set(paths, cut);
        Toast($"{(cut ? "Cut" : "Copied")} {paths.Count} item(s)");
    }

    public void ClipboardPaste()
    {
        var (paths, cut) = FileClipboard.Get();
        if (paths.Count == 0) { PasteVirtualFiles(); return; }
        if (Tab.IsArchive && ArchiveService.CanAddTo(Tab.Location!.ArchiveFile!))
        {
            Enqueue(ArchiveService.AddToZipJob(Tab.Location.ArchiveFile!, paths, Tab.Location.ArchiveInner, UiConflictResolver.Instance));
            return;
        }
        if (!RequireFolder(out var dir)) return;
        StartCopy(paths, dir, cut);
        if (cut) FileClipboard.SetText(""); // a cut is consumed by one paste, like Explorer
    }

    /// <summary>Files copied from inside a zip in Explorer, Outlook attachments…: written into this folder.</summary>
    private void PasteVirtualFiles()
    {
        var data = VirtualFiles.Clipboard();
        bool present = false;
        if (data != null)
        {
            var fmt = new System.Runtime.InteropServices.ComTypes.FORMATETC
            {
                cfFormat = (short)System.Windows.DataFormats.GetDataFormat(VirtualFiles.DescriptorFormat).Id,
                dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1,
                tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL,
            };
            present = data.QueryGetData(ref fmt) == 0;
        }
        if (!present) { Toast("The clipboard has no files."); return; }
        if (!RequireFolder(out var dir)) return;
        WriteVirtualFiles(data!, dir);
    }

    /// <summary>Writes virtual files (paste or drop) and selects them. Runs now: the other program's data is only valid now.</summary>
    public void WriteVirtualFiles(System.Runtime.InteropServices.ComTypes.IDataObject data, string dir)
    {
        var old = System.Windows.Input.Mouse.OverrideCursor;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var names = VirtualFiles.WriteAll(data, dir);
            RefreshFolders(new[] { dir }, names);
            Toast(names.Count == 1 ? $"Saved {names[0]}" : $"Saved {names.Count} items");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Warn($"Saving virtual files into {dir} failed: {ex.Message}");
            Toast("Could not save the items: " + Core.ErrorText.Friendly(ex), true);
            RefreshFolders(new[] { dir });
        }
        finally { System.Windows.Input.Mouse.OverrideCursor = old; }
    }

    public void CopyPathText(string kind)
    {
        var items = Active.Targets;
        IEnumerable<string> lines = items.Count == 0 ? new[] { Tab.Path } : items.Select(i => i.FullPath);
        lines = kind switch
        {
            "name" => items.Select(i => i.Name),
            "unix" => lines.Select(PathParser.ToUnixPath),
            "wsl" => lines.Select(PathParser.ToWslPath),
            "quoted" => lines.Select(l => $"\"{l}\""),
            _ => lines,
        };
        string text = string.Join(Environment.NewLine, lines);
        FileClipboard.SetText(text);
        Toast(items.Count <= 1 ? $"Copied {text}" : $"Copied {items.Count} {(kind == "name" ? "names" : "paths")}");
    }

    // ---- undo -----------------------------------------------------------------------------

    /// <summary>Undoes the last step only if it was a rename, so a later copy or delete is never undone by mistake.</summary>
    public void UndoLastRename()
    {
        if (Undo.Next is RenameUndo) UndoLast();
        else Toast(Undo.CanUndo ? "The last file operation was not a rename; use Ctrl+Z to undo it." : "Nothing to undo.");
    }

    public async void UndoLast()
    {
        if (!Undo.CanUndo) { Toast("Nothing to undo."); return; }
        string? desc = Undo.NextDescription;
        try { await UndoLastAsync(desc); }
        catch (Exception ex)
        {
            Log.Error($"Undo of {desc} failed", ex);
            RefreshAfterUndo();
            Dialogs.Info(Window, "UNDO", $"Could not undo {desc}: {Core.ErrorText.Friendly(ex)}", error: true);
        }
    }

    private async Task UndoLastAsync(string? desc)
    {
        UndoResult r;
        if (Undo.Next is MoveUndoWithCleanup { CrossesDrives: true } or MoveUndo { CrossesDrives: true })
        {
            // Moving back to another drive copies every file: run it as a task with progress and Cancel.
            UndoResult? jobResult = null;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var job = new FileJob($"Undo {desc}", j => jobResult = Undo.Undo(j.Token), "undo");
            job.Finished += _ => done.TrySetResult();
            Enqueue(job);
            await done.Task;
            r = jobResult ?? new UndoResult(false, $"Could not undo {desc}.", Array.Empty<string>());
        }
        else r = await Task.Run(() => Undo.Undo());
        RefreshAfterUndo();
        if (r.Success && r.PartialMoves.Count == 0) Toast(r.Message);
        else Dialogs.Info(Window, "UNDO", r.Message, r.Problems.Count > 0 ? string.Join("\n", r.Problems.Take(12)) : null, error: true);
        Log.Info($"Undo of {desc}: {r.Message}");
        foreach (var pm in r.PartialMoves) await OfferMoveBack(pm);
    }

    public async void RedoLast()
    {
        if (!Undo.CanRedo) { Toast("Nothing to redo."); return; }
        string? desc = Undo.NextRedoDescription;
        try
        {
            UndoResult r;
            if (Undo.NextRedo is { CrossesDrives: true })
            {
                // Moving to another drive copies every file: run it as a task with progress and Cancel.
                UndoResult? jobResult = null;
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var job = new FileJob($"Redo {desc}", j => jobResult = Undo.Redo(j.Token), "undo");
                job.Finished += _ => done.TrySetResult();
                Enqueue(job);
                await done.Task;
                r = jobResult ?? new UndoResult(false, $"Could not redo {desc}.", Array.Empty<string>());
            }
            else r = await Task.Run(() => Undo.Redo());
            RefreshAfterUndo();
            if (r.Success && r.Problems.Count == 0) Toast(r.Message);
            else Dialogs.Info(Window, "REDO", r.Message, r.Problems.Count > 0 ? string.Join("\n", r.Problems.Take(12)) : null, error: true);
            Log.Info($"Redo of {desc}: {r.Message}");
        }
        catch (Exception ex)
        {
            Log.Error($"Redo of {desc} failed", ex);
            RefreshAfterUndo();
            Dialogs.Info(Window, "REDO", $"Could not redo {desc}: {Core.ErrorText.Friendly(ex)}", error: true);
        }
    }

    private void RefreshAfterUndo()
    {
        foreach (var pane in new[] { Left, Right })
            foreach (var tab in pane.Tabs) if (tab.IsFileSystem || tab.IsRecycleBin) _ = tab.RefreshAsync();
            else if (tab.IsSearch) tab.PruneMissing();
    }

    /// <summary>A folder undo to another drive stopped part-way: say what moved and offer to put it back.</summary>
    private async Task OfferMoveBack(PartialMoveException pm)
    {
        int c = Dialogs.Choose(Window, "MOVE STOPPED PART-WAY", pm.Message,
            new[] { $"Move {pm.MovedFiles.Count} file(s) back", "Leave as is" });
        if (c != 0) { Log.Info($"Partial move left as is: {pm.Message}"); return; }
        var problems = await Task.Run(pm.MoveBack);
        RefreshAfterUndo();
        if (problems.Count == 0) Toast($"Moved {pm.MovedFiles.Count} file(s) back to \"{pm.From}\".");
        else Dialogs.Info(Window, "MOVE BACK", $"{problems.Count} file(s) could not be moved back.", string.Join("\n", problems.Take(12)), error: true);
        Log.Info($"Move back after partial move of {pm.From}: {problems.Count} problem(s)");
    }

    // ---- selection --------------------------------------------------------------------------

    public void SelectByPattern(bool deselect = false)
    {
        string? pattern = Dialogs.Input(Window, deselect ? "DESELECT" : "SELECT", "Wildcards (*.jpg;*.png) or /regex/", lastPattern, ok: deselect ? "Deselect" : "Select");
        if (pattern == null) return;
        lastPattern = pattern;
        Func<string, bool> match;
        if (pattern.Length > 2 && pattern.StartsWith('/') && pattern.EndsWith('/'))
        {
            try
            {
                var rx = new System.Text.RegularExpressions.Regex(pattern[1..^1], System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                match = rx.IsMatch;
            }
            catch (ArgumentException ex) { Toast("Invalid regex: " + ex.Message, error: true); return; }
        }
        else
        {
            var rx = Wildcard.ToRegex(pattern);
            match = rx.IsMatch;
        }
        var current = new HashSet<FileItem>(Active.Selection);
        Active.SelectWhere?.Invoke(i => deselect ? current.Contains(i) && !match(i.Name) : current.Contains(i) || match(i.Name));
    }

    private string lastPattern = "*.*";

    public void InvertSelection()
    {
        var current = new HashSet<FileItem>(Active.Selection);
        Active.SelectWhere?.Invoke(i => !current.Contains(i));
    }

    public void SelectSameType()
    {
        var types = Active.Targets.Select(i => i.IsDirectory ? "<dir>" : i.Extension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (types.Count == 0) return;
        Active.SelectWhere?.Invoke(i => types.Contains(i.IsDirectory ? "<dir>" : i.Extension));
    }

    // ---- misc -----------------------------------------------------------------------------

    public void ToggleHidden()
    {
        ConfigService.Current.ShowHidden = !ConfigService.Current.ShowHidden;
        ConfigService.Save();
        foreach (var p in new[] { Left, Right }) foreach (var t in p.Tabs) _ = t.RefreshAsync();
        Toast(ConfigService.Current.ShowHidden ? "Showing hidden items" : "Hiding hidden items");
    }

    public void ToggleExtensions()
    {
        ConfigService.Current.ShowExtensions = !ConfigService.Current.ShowExtensions;
        ConfigService.Save();
        ExtensionsChanged();
        Toast(ConfigService.Current.ShowExtensions ? "Showing file name extensions" : "Hiding file name extensions");
    }

    /// <summary>Redraws every row's name in both panes after the extensions setting changed.</summary>
    public void ExtensionsChanged()
    {
        foreach (var p in new[] { Left, Right }) foreach (var t in p.Tabs) foreach (var i in t.Items) i.ExtensionsChanged();
    }

    public void BookmarkCurrent()
    {
        var f = Active.Focused;
        string path = f is { IsDirectory: true, Source: ItemSource.FileSystem } && Active.Selection.Count == 1 ? f.FullPath : Tab.Path;
        if (!Tab.IsFileSystem && !(f?.IsDirectory ?? false)) { Toast("Only folders can be bookmarked.", error: true); return; }
        AddBookmark(path);
    }

    public void AddNetworkLocation()
    {
        string? p = Dialogs.Input(Window, "NETWORK LOCATION", "Share path, e.g. \\\\server\\share", @"\\", ok: "Add",
            validate: s => s.StartsWith(@"\\") && s.Trim('\\').Contains('\\') ? null : "Use the form \\\\server\\share");
        if (p == null) return;
        ConfigService.Current.NetworkLocations.Add(p.TrimEnd('\\'));
        ConfigService.Save();
        RefreshNetwork();
        _ = Tab.NavigateAsync(p);
    }

    /// <summary>
    /// "Always keep on this device" / "Free up space" for the selection in a cloud-synced folder.
    /// Folders are done with everything inside them. Runs as a background task; the provider does the transfer.
    /// </summary>
    public void SetCloudKeep(bool keep)
    {
        if (!Tab.IsCloud) { Toast("This works in a OneDrive (cloud-synced) folder.", error: true); return; }
        var paths = Active.Targets.Where(i => i.Source == ItemSource.FileSystem).Select(i => i.FullPath).ToList();
        if (paths.Count == 0) { Toast("Select something first."); return; }
        string what = paths.Count == 1 ? $"\"{Path.GetFileName(paths[0])}\"" : $"{paths.Count} items";
        Enqueue(new FileJob(keep ? $"Keep {what} on this device" : $"Free up space used by {what}", job =>
        {
            job.Indeterminate = true;
            int done = 0;
            void One(string p)
            {
                job.Checkpoint();
                job.CurrentItem = p;
                try { CloudFiles.SetKeep(p, keep); done++; }
                catch (Exception ex) { job.AddError(p, Core.ErrorText.Friendly(ex, p)); }
            }
            // Listing a cloud folder only reads names; it never downloads file contents.
            // Cloud folders are reparse points, so walk by hand and skip only real links (symlinks / junctions).
            void Walk(string dir)
            {
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
                {
                    One(e.FullName);
                    if (e is DirectoryInfo d && d.LinkTarget == null) Walk(d.FullName);
                }
            }
            foreach (var p in paths)
            {
                job.AffectedFolders.Add(Path.GetDirectoryName(p) ?? p);
                One(p);
                var info = new DirectoryInfo(p);
                if (info.Exists && info.LinkTarget == null)
                {
                    try { Walk(p); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { job.AddError(p, Core.ErrorText.Friendly(ex, p)); }
                }
            }
            job.Summary = keep ? $"{done} item(s) marked to stay on this device; OneDrive downloads them now."
                               : $"{done} item(s) marked online-only; OneDrive frees the space once they are synced.";
        }, "cloud"));
    }

    public void ShowWindowsProperties()
    {
        var t = Active.Targets;
        ShellService.ShowProperties(Window, t.Count > 0 && t[0].Source == ItemSource.FileSystem ? t[0].FullPath : Tab.Path);
    }

    public void ShellMenu(System.Windows.Point screen)
    {
        if (Window == null) return;
        var paths = TargetPaths();
        bool ext = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        bool ran = paths.Count > 0
            ? Interop.ShellContextMenu.ShowForItems(Window, paths, screen, ext, runFilesCommand: RunCommand)
            : Tab.IsFileSystem && Interop.ShellContextMenu.ShowForFolderBackground(Window, Tab.Path, screen, ext, runFilesCommand: RunCommand);
        if (ran) _ = Tab.RefreshAsync();
    }

    /// <summary>
    /// Right-click with Windows' own menu (setting "Use the Windows right-click menu"), Files' entries on top.
    /// False when it doesn't apply (setting off, Recycle Bin, archives, servers, This PC…): show the themed menu instead.
    /// </summary>
    public bool WindowsMenu(System.Windows.Point screen, bool onItem)
    {
        if (Window == null || !ConfigService.Current.NativeContextMenu) return false;
        var targets = Active.Targets;
        if (onItem ? targets.Count == 0 || !(Tab.IsFileSystem || Tab.IsSearch) || targets.Any(i => i.Source != ItemSource.FileSystem)
                   : !Tab.IsFileSystem)
            return false;
        var own = Views.ContextMenus.ForWindowsMenu(this, onItem);
        bool ext = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        bool ran = onItem
            ? Interop.ShellContextMenu.ShowForItems(Window, targets.Select(i => i.FullPath).ToList(), screen, ext, own, RunCommand)
            : Interop.ShellContextMenu.ShowForFolderBackground(Window, Tab.Path, screen, ext, own, RunCommand);
        if (ran) _ = Tab.RefreshAsync();
        return true;
    }

    private static void RunCommand(string id)
    {
        if (CommandService.Get(id) is { } c) CommandService.Safe(c);
        else Log.Warn($"Command {id} is not registered.");
    }

    public void OpenTerminalHere(bool admin = false)
    {
        string dir = Tab.IsFileSystem ? Tab.Path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ShellService.OpenTerminal(dir, admin);
    }

    public void RevealInExplorer()
    {
        var t = Active.Targets;
        if (t.Count > 0 && t[0].Source == ItemSource.FileSystem) ShellService.RevealInExplorer(t[0].FullPath);
        else ShellService.OpenExplorer(Tab.IsFileSystem ? Tab.Path : null);
    }

    public async void CalculateFolderSizes()
    {
        var dirs = (Active.Selection.Count > 0 ? Active.Selection : Tab.Items).Where(i => i.IsDirectory && i.Source == ItemSource.FileSystem).ToList();
        if (dirs.Count == 0) return;
        Toast($"Calculating {dirs.Count} folder size(s)…");
        string current = "";
        try
        {
            await Task.Run(() =>
            {
                foreach (var d in dirs)
                {
                    current = d.FullPath;
                    var (_, bytes) = DeleteJobs.Measure(new[] { d.FullPath });
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(() => d.Size = bytes);
                }
            });
        }
        catch (Exception ex)
        {
            Log.Error("Folder size failed: " + current, ex);
            Toast(Core.ErrorText.Friendly(ex, current), error: true);
        }
        StatusChanged();
    }
}
