using System.Collections.ObjectModel;
using System.Windows;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Search;
using EasyFile.Services;
using EasyFile.Views;

namespace EasyFile.ViewModels;

public sealed partial class MainViewModel
{
    // ---- search -------------------------------------------------------------------------------

    /// <summary>Runs a search into a tab of the active pane; results are a virtual folder you can act on.</summary>
    public TabViewModel RunSearch(SearchOptions o, bool newTab, string? what = null)
    {
        var tab = newTab ? Active.AddTab(o.Root) : Tab;
        what ??= !string.IsNullOrEmpty(o.ContentText) ? $"\"{o.ContentText}\" in {o.NamePattern}" : o.NamePattern;
        string rootName = Path.GetFileName(o.Root.TrimEnd('\\'));
        if (rootName.Length == 0) rootName = o.Root;
        tab.BeginSearch($"{what} in {rootName}");
        tab.SearchCts?.Cancel();
        var cts = tab.SearchCts = new CancellationTokenSource();
        tab.IsSearching = true;
        tab.SearchStatus = "Searching…";
        var started = DateTime.Now;
        var dispatcher = Application.Current.Dispatcher;
        var progress = new Progress<string>(dir => { if (tab.IsSearching) tab.SearchStatus = $"{tab.Items.Count:N0} found · searching {dir}"; });
        Task.Run(() =>
        {
            try
            {
                int total = SearchEngine.Run(o, batch =>
                {
                    var items = batch.Select(h => new FileItem(Path.GetFileName(h.FullPath), h.FullPath, h.IsDirectory, h.Size, h.Modified, h.Modified, h.Attributes)
                    {
                        Detail = h.Line > 0 ? $"{h.Line}: {h.Preview}" : Path.GetDirectoryName(h.FullPath),
                        SearchLine = h.Line,
                    }).ToList();
                    dispatcher.BeginInvoke(() => tab.AddResults(items));
                }, progress, cts.Token);
                dispatcher.BeginInvoke(() => tab.SearchStatus = $"{total:N0} found in {(DateTime.Now - started).TotalSeconds:0.0} s · {o.Root}");
            }
            catch (OperationCanceledException) { dispatcher.BeginInvoke(() => tab.SearchStatus = $"Stopped · {tab.Items.Count:N0} found"); }
            catch (Exception ex)
            {
                Log.Error("Search failed", ex);
                dispatcher.BeginInvoke(() => tab.SearchStatus = "Search failed: " + Core.ErrorText.Friendly(ex));
            }
            finally { dispatcher.BeginInvoke(() => tab.IsSearching = false); }
        });
        return tab;
    }

    /// <summary>Searches a folder and its subfolders with the quick-filter language (type:, size:, modified:, name words).</summary>
    public void RunQuerySearch(string root, string query, bool newTab)
    {
        if (!Directory.Exists(root)) { Toast($"{root} is not available.", error: true); return; }
        var q = FileQuery.Parse(query);
        if (q.IsEmpty) { Toast("Type something to search for, e.g. type:video size:>1GB.", error: true); return; }
        var tab = RunSearch(new SearchOptions { Root = root, Query = q, IncludeHidden = ConfigService.Current.ShowHidden }, newTab, query.Trim());
        tab.QueryRoot = root;
        tab.QueryText = query.Trim();
    }

    // ---- saved searches -----------------------------------------------------------------------

    public ObservableCollection<SidebarItem> SavedSearches { get; } = new();

    public void RefreshSavedSearches()
    {
        SavedSearches.Clear();
        foreach (var s in ConfigService.Current.SavedSearches)
            SavedSearches.Add(new SidebarItem { Name = s.Name, Path = s.Root, Query = s.Query, Glyph = "", Detail = $"{s.Query}\nin {s.Root}", Removable = true });
    }

    public void SaveSearch(string name, string root, string query)
    {
        var list = ConfigService.Current.SavedSearches;
        list.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        list.Add(new SavedSearch { Name = name, Root = root, Query = query });
        ConfigService.Save();
        RefreshSavedSearches();
        Toast($"Saved search {name}");
    }

    public void RemoveSavedSearch(string name)
    {
        ConfigService.Current.SavedSearches.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        ConfigService.Save();
        RefreshSavedSearches();
    }

    // ---- archives -----------------------------------------------------------------------------

    private List<string> SelectedArchiveFiles() =>
        Active.Targets.Where(i => i.Source == ItemSource.FileSystem && !i.IsDirectory && ArchiveService.IsArchive(i.FullPath)).Select(i => i.FullPath).ToList();

    private void EnsurePassword(string archive)
    {
        if (ArchivePasswords.Get(archive) == null && ArchiveService.IsEncrypted(archive))
        {
            string? pw = Dialogs.Input(Window, "PASSWORD", $"\"{Path.GetFileName(archive)}\" is encrypted. Password:");
            if (pw != null) ArchivePasswords.Set(archive, pw);
        }
    }

    /// <summary>where: "here" (next to the archive), "folder" (a new folder named after it), "other" (other pane).</summary>
    public void Extract(string where)
    {
        if (Tab.IsArchive)
        {
            var loc = Tab.Location!;
            var keys = Active.Targets.Select(i => i.ArchiveKey!).ToList();
            string dest = where == "other" ? Other.Folder ?? "" : Path.GetDirectoryName(loc.ArchiveFile!)!;
            if (where == "folder") dest = PathParser.MakeUnique(dest, Path.GetFileNameWithoutExtension(loc.ArchiveFile!));
            if (dest.Length == 0) { Toast("The other pane does not show a folder.", error: true); return; }
            Enqueue(ArchiveService.ExtractJob(loc.ArchiveFile!, keys, loc.ArchiveInner, dest, UiConflictResolver.Instance, ArchivePasswords.Get(loc.ArchiveFile!)));
            return;
        }
        var archives = SelectedArchiveFiles();
        if (archives.Count == 0) { Toast("Select an archive (.zip, .7z, .rar, .tar, .gz…)."); return; }
        foreach (var a in archives)
        {
            EnsurePassword(a);
            string baseDir = where == "other" ? Other.Folder ?? "" : Path.GetDirectoryName(a)!;
            if (baseDir.Length == 0) { Toast("The other pane does not show a folder.", error: true); return; }
            string stem = Path.GetFileName(a);
            foreach (var ext in new[] { ".tar.gz", ".tar.bz2", ".tar.xz" }) if (stem.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { stem = stem[..^ext.Length]; break; }
            if (stem == Path.GetFileName(a)) stem = Path.GetFileNameWithoutExtension(a);
            string dest = where == "here" ? baseDir : PathParser.MakeUnique(baseDir, stem);
            Enqueue(ArchiveService.ExtractJob(a, Array.Empty<string>(), "", dest, UiConflictResolver.Instance, ArchivePasswords.Get(a)));
        }
    }

    public void TestArchive()
    {
        string? a = Tab.IsArchive ? Tab.Location!.ArchiveFile : SelectedArchiveFiles().FirstOrDefault();
        if (a == null) { Toast("Select an archive to test."); return; }
        EnsurePassword(a);
        Enqueue(ArchiveService.TestJob(a, ArchivePasswords.Get(a)));
    }

    public void CreateArchive()
    {
        if (!RequireFolder(out var dir)) return;
        var paths = TargetPaths();
        if (paths.Count == 0) { Toast("Select files or folders to compress."); return; }
        var d = new CreateArchiveDialog(paths, dir, Other.Folder) { Owner = Window };
        if (d.ShowDialog() != true) return;
        Enqueue(ArchiveService.CreateJob(paths, d.Destination, d.Format, d.Level));
    }

    public void AddToArchiveInOther()
    {
        var paths = TargetPaths();
        if (paths.Count == 0) return;
        string? zip = Other.Active.IsArchive ? Other.Active.Location!.ArchiveFile : Other.Focused?.FullPath;
        string inner = Other.Active.IsArchive ? Other.Active.Location!.ArchiveInner : "";
        if (zip == null || !ArchiveService.CanAddTo(zip)) { Toast("Open or select a .zip in the other pane.", error: true); return; }
        Enqueue(ArchiveService.AddToZipJob(zip, paths, inner, UiConflictResolver.Instance));
    }

    // ---- compare ------------------------------------------------------------------------------

    public void CompareFiles()
    {
        var mine = Active.Targets.Where(i => !i.IsDirectory && i.Source == ItemSource.FileSystem).ToList();
        var theirs = Other.Targets.Where(i => !i.IsDirectory && i.Source == ItemSource.FileSystem).ToList();
        string? a = null, b = null;
        if (mine.Count >= 2) { a = mine[0].FullPath; b = mine[1].FullPath; }
        else if (mine.Count == 1 && theirs.Count >= 1 && Other != Active) { a = mine[0].FullPath; b = theirs[0].FullPath; }
        else if (mine.Count == 1 && Other.Folder is { } of && File.Exists(Path.Combine(of, mine[0].Name))) { a = mine[0].FullPath; b = Path.Combine(of, mine[0].Name); }
        if (a == null || b == null) { Toast("Select two files, or one file in each pane (or a file whose name also exists in the other pane)."); return; }
        new CompareFilesWindow(a, b) { Owner = Window }.Show();
    }

    public void CompareFolders()
    {
        string left = Left.Folder ?? "", right = SinglePane ? "" : Right.Folder ?? "";
        var sel = Active.Targets.Where(i => i.IsDirectory && i.Source == ItemSource.FileSystem).ToList();
        if (sel.Count == 2) { left = sel[0].FullPath; right = sel[1].FullPath; }
        new CompareFoldersWindow(this, left, right) { Owner = Window }.Show();
    }
}
