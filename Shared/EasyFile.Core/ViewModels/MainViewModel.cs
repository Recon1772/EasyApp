using System.Collections.ObjectModel;
using System.Windows;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Undo;
using EasyFile.Services;

namespace EasyFile.ViewModels;

public sealed class SidebarItem : ObservableObject
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string Glyph { get; init; } = "";
    public string Section { get; init; } = "";
    public string? Detail { get; init; }
    public double UsedFraction { get; init; } = -1;
    public bool HasBar => UsedFraction >= 0;
    public bool Removable { get; init; }
    /// <summary>Set for a saved search: the query to run in Path.</summary>
    public string? Query { get; init; }
    private bool _isOffline;
    /// <summary>A network share or mapped drive that did not answer the last check.</summary>
    public bool IsOffline { get => _isOffline; set => Set(ref _isOffline, value); }
    /// <summary>Set for a saved SFTP / FTP connection.</summary>
    public string? RemoteId { get; init; }
}

/// <summary>Application state shared by both panes: sidebar, job queue, undo, status bar, toasts.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private PaneViewModel _active;
    private bool _singlePane;
    private string _statusItems = "", _statusSelection = "", _statusFree = "";
    private int _activeJobs;
    private double _jobsProgress;

    public MainViewModel()
    {
        Left = new PaneViewModel(this, 0);
        Right = new PaneViewModel(this, 1);
        _active = Left;
        Left.IsActive = true;
        _singlePane = ConfigService.Current.SinglePane;
        Undo = new UndoManager();
        Undo.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() => Raise(nameof(UndoText)));
        Queue = new FileOperationQueue();
        Queue.JobAdded += j => Application.Current.Dispatcher.BeginInvoke(() => OnJobAdded(j));
        Queue.JobFinished += j => Application.Current.Dispatcher.BeginInvoke(() => OnJobFinished(j));
        BuildSidebar();
    }

    public Window? Window { get; set; }
    public PaneViewModel Left { get; }
    public PaneViewModel Right { get; }
    public PaneViewModel Active => _active;
    public PaneViewModel Other => _singlePane ? _active : (_active == Left ? Right : Left);
    public UndoManager Undo { get; }
    public FileOperationQueue Queue { get; }
    public ObservableCollection<FileJob> Jobs { get; } = new();

    public event Action<string, bool>? ToastRequested;

    public bool SinglePane
    {
        get => _singlePane;
        set
        {
            if (!Set(ref _singlePane, value)) return;
            ConfigService.Current.SinglePane = value;
            if (value && _active == Right) SetActive(Left);
            Raise(nameof(Other));
        }
    }

    public void SetActive(PaneViewModel pane)
    {
        if (_active == pane) return;
        _active.IsActive = false;
        _active = pane;
        pane.IsActive = true;
        Raise(nameof(Active));
        Raise(nameof(Other));
        StatusChanged();
    }

    public void SwitchPane()
    {
        if (_singlePane) return;
        SetActive(Other);
        _active.FocusList?.Invoke();
    }

    public void Toast(string message, bool error = false)
    {
        if (error) Log.Info("Shown to user: " + message);
        ToastRequested?.Invoke(message, error);
    }

    // ---- sidebar ------------------------------------------------------------------------------
    public ObservableCollection<SidebarItem> QuickAccess { get; } = new();
    public ObservableCollection<SidebarItem> Bookmarks { get; } = new();
    public ObservableCollection<SidebarItem> Drives { get; } = new();
    public ObservableCollection<SidebarItem> Recent { get; } = new();
    public ObservableCollection<SidebarItem> Places { get; } = new();
    /// <summary>Windows libraries (Documents, Music…); each opens its save folder.</summary>
    public ObservableCollection<SidebarItem> Libraries { get; } = new();
    /// <summary>Mapped drives and saved \\server\share paths.</summary>
    public ObservableCollection<SidebarItem> Network { get; } = new();

    private void BuildSidebar()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        void Q(string name, string? path, string glyph) { if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) QuickAccess.Add(new SidebarItem { Name = name, Path = path, Glyph = glyph }); }
        Q("Home", home, "");
        Q("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "");
        Q("Downloads", PathParser.Downloads, "");
        Q("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "");
        Q("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "");
        Q("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "");
        Q("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "");
        Places.Add(new SidebarItem { Name = "This PC", Path = PathParser.ThisPC, Glyph = "" });
        Places.Add(new SidebarItem { Name = "Recycle Bin", Path = PathParser.RecycleBin, Glyph = "" });
        Places.Add(new SidebarItem { Name = "Network", Path = PathParser.Network, Glyph = "" });
        RefreshBookmarks();
        RefreshSavedSearches();
        RefreshDrives();
        RefreshNetwork();
        RefreshRemote();
        RecentChanged();
        LoadExplorerPlaces();
    }

    /// <summary>Folders pinned in File Explorer's Quick Access, libraries and the New file types; read off the UI thread.</summary>
    private void LoadExplorerPlaces()
    {
        ShellPlaces.LoadNewTypesInBackground();
        Task.Run(() =>
        {
            var pins = ShellPlaces.PinnedQuickAccess().Where(Directory.Exists).ToList();
            var libraries = ShellPlaces.Libraries();
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                foreach (var p in pins)
                    if (!QuickAccess.Any(q => string.Equals(q.Path.TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                        QuickAccess.Add(new SidebarItem { Name = Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p, Path = p, Glyph = "", Detail = p + " (pinned in File Explorer)" });
                foreach (var l in libraries)
                    Libraries.Add(new SidebarItem { Name = l.Name, Path = l.Folder, Glyph = "", Detail = string.Join("\n", l.Folders) });
            });
        });
    }

    public void RefreshBookmarks()
    {
        Bookmarks.Clear();
        foreach (var b in ConfigService.Current.Bookmarks)
            Bookmarks.Add(new SidebarItem { Name = Path.GetFileName(b.TrimEnd('\\')) is { Length: > 0 } n ? n : b, Path = b, Glyph = "", Detail = b, Removable = true });
    }

    private bool _drivesScanning, _drivesAgain;

    /// <summary>
    /// Re-reads the drive list on a worker: IsReady and sizes can block for seconds on a waking USB,
    /// card or optical drive. One scan at a time; a request during a scan runs one more scan after it.
    /// </summary>
    public async void RefreshDrives()
    {
        if (_drivesScanning) { _drivesAgain = true; return; }
        _drivesScanning = true;
        try
        {
            do
            {
                _drivesAgain = false;
                var items = await Task.Run(ScanDrives);
                if (items.Select(i => i.Path + i.Detail).SequenceEqual(Drives.Select(i => i.Path + i.Detail))) continue;
                Drives.Clear();
                foreach (var i in items) Drives.Add(i);
            } while (_drivesAgain);
        }
        catch (Exception ex) { Log.Error("Reading the drive list failed", ex); }
        finally { _drivesScanning = false; }
    }

    /// <summary>
    /// A drive, card, disc or network drive came or went: update the sidebar at once, refresh "This PC" tabs and move
    /// tabs whose drive is gone to This PC (they would only show an error).
    /// </summary>
    public void DrivesChanged()
    {
        RefreshDrives();
        RefreshNetwork(probe: false);
        // Drive letters only (no disk access): IsReady or Directory.Exists could block on a waking or offline drive.
        var roots = new HashSet<string>(DriveInfo.GetDrives().Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
        var removed = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in Left.Tabs.Concat(Right.Tabs).ToList())
        {
            if (tab.Location?.Kind == LocationKind.ThisPC) { _ = tab.RefreshAsync(); continue; }
            if (tab.Location?.Kind is not (LocationKind.FileSystem or LocationKind.Archive)) continue;
            if (MissingDrive(tab.Location.ArchiveFile ?? tab.Path, roots) is not { } gone) continue;
            _ = tab.NavigateAsync(PathParser.ThisPC);
            removed.Add(gone[..2]);
        }
        if (removed.Count > 0) Toast($"{(removed.Count == 1 ? "Drive" : "Drives")} {string.Join(", ", removed)} removed; tabs moved to This PC.");
    }

    /// <summary>The drive root of a drive-letter path whose drive is no longer in <paramref name="roots"/>; null otherwise (UNC paths too).</summary>
    internal static string? MissingDrive(string path, ISet<string> roots)
    {
        if (path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return null;
        string root = char.ToUpperInvariant(path[0]) + ":\\";
        return roots.Contains(root) ? null : root;
    }

    private static List<SidebarItem> ScanDrives()
    {
        var items = new List<SidebarItem>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                // Network drives are listed under NETWORK; IsReady on an offline one blocks.
                if (d.DriveType == DriveType.Network || !d.IsReady) continue;
                string label = d.VolumeLabel.Length > 0 ? d.VolumeLabel : d.DriveType == DriveType.Fixed ? "Local disk" : d.DriveType.ToString();
                items.Add(new SidebarItem
                {
                    Name = $"{label} ({d.Name.TrimEnd('\\')})",
                    Path = d.RootDirectory.FullName,
                    Glyph = d.DriveType switch { DriveType.Removable => "", DriveType.Network => "", DriveType.CDRom => "", _ => "" },
                    UsedFraction = d.TotalSize > 0 ? 1 - (double)d.AvailableFreeSpace / d.TotalSize : 0,
                    Detail = $"{Format.Size(d.AvailableFreeSpace)} free of {Format.Size(d.TotalSize)}",
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The drive was removed or locked between GetDrives and reading it: leave it out until the next scan.
                Log.Info($"Drive {d.Name} skipped: {ex.Message}");
            }
        }
        return items;
    }

    public void RecentChanged()
    {
        var top = ConfigService.Current.RecentFolders.Where(NetworkPaths.ExistsNoWait).Take(8).ToList();
        if (top.SequenceEqual(Recent.Select(r => r.Path), StringComparer.OrdinalIgnoreCase)) return;
        Recent.Clear();
        foreach (var r in top)
            Recent.Add(new SidebarItem { Name = Path.GetFileName(r.TrimEnd('\\')) is { Length: > 0 } n ? n : r, Path = r, Glyph = "", Detail = r });
    }

    public void AddBookmark(string path)
    {
        var list = ConfigService.Current.Bookmarks;
        if (list.Any(b => string.Equals(b, path, StringComparison.OrdinalIgnoreCase))) { Toast("Already bookmarked."); return; }
        list.Add(path);
        ConfigService.Save();
        RefreshBookmarks();
        Toast($"Bookmarked {Path.GetFileName(path.TrimEnd('\\'))}");
    }

    public void RemoveBookmark(string path)
    {
        ConfigService.Current.Bookmarks.RemoveAll(b => string.Equals(b, path, StringComparison.OrdinalIgnoreCase));
        ConfigService.Current.NetworkLocations.RemoveAll(b => string.Equals(b, path, StringComparison.OrdinalIgnoreCase));
        ConfigService.Save();
        RefreshBookmarks();
        RefreshNetwork();
    }

    /// <summary>
    /// Rebuilds the NETWORK section (mapped drives + saved shares) from local information only, then checks
    /// each share on a worker. Nothing here waits for the network.
    /// </summary>
    public void RefreshNetwork(bool probe = true)
    {
        var items = new List<SidebarItem>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
        {
            string root = d.Name;
            string? target = NetworkPaths.MappedTarget(root);
            items.Add(new SidebarItem
            {
                Name = target != null ? $"{root.TrimEnd('\\')} {target}" : root.TrimEnd('\\'),
                Path = root,
                Glyph = "",
                Detail = "Mapped drive" + (target != null ? " · " + target : ""),
            });
        }
        foreach (var n in ConfigService.Current.NetworkLocations)
            items.Add(new SidebarItem { Name = n, Path = n, Glyph = "", Detail = "Saved network location", Removable = true });
        foreach (var i in items) i.IsOffline = NetworkPaths.StateOf(i.Path) == NetState.Offline || IsDisconnected(i.Path);
        bool changed = !items.Select(i => i.Path).SequenceEqual(Network.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        if (changed)
        {
            Network.Clear();
            foreach (var i in items) Network.Add(i);
        }
        if (probe || changed)
            foreach (var i in Network)
                _ = ProbeNetworkItem(i);
    }

    private static bool IsDisconnected(string path) => path.Length == 3 && path[1] == ':' && NetworkPaths.IsDisconnectedMapping(path);

    private async Task ProbeNetworkItem(SidebarItem item)
    {
        bool online = await NetworkPaths.ProbeAsync(item.Path);
        Window?.Dispatcher.BeginInvoke(() => item.IsOffline = !online);
    }

    // ---- status bar ---------------------------------------------------------------------------
    public string StatusItems { get => _statusItems; private set => Set(ref _statusItems, value); }
    public string StatusSelection { get => _statusSelection; private set => Set(ref _statusSelection, value); }
    public string StatusFree { get => _statusFree; private set => Set(ref _statusFree, value); }
    public string UndoText =>
        (Undo.NextDescription is { } d ? "Undo " + d : "Nothing to undo") +
        (Undo.NextRedoDescription is { } r ? " · Ctrl+Y redoes " + r : "");

    public void StatusChanged()
    {
        var tab = _active.Active;
        if (tab == null) return;
        int folders = 0, files = 0;
        foreach (var i in tab.Items) { if (i.IsContainer) folders++; else files++; }
        StatusItems = tab.IsSearch ? $"{tab.Items.Count:N0} found" : $"{folders:N0} folders · {files:N0} files";
        var sel = _active.Selection;
        if (sel.Count == 0) StatusSelection = "";
        else
        {
            long bytes = sel.Where(s => !s.IsDirectory && s.Size > 0).Sum(s => s.Size);
            int dirs = sel.Count(s => s.IsDirectory);
            StatusSelection = $"{sel.Count:N0} selected" + (bytes > 0 ? $" · {Format.Size(bytes)}" : "") + (dirs > 0 ? $" ({dirs} folder{(dirs == 1 ? "" : "s")})" : "");
        }
        StatusFree = tab.FreeSpace >= 0 ? $"{Format.Size(tab.FreeSpace)} free" : "";
    }

    // ---- jobs -------------------------------------------------------------------------------
    public int ActiveJobs { get => _activeJobs; private set { Set(ref _activeJobs, value); Raise(nameof(HasJobs)); } }
    public bool HasJobs => Jobs.Count > 0;
    public double JobsProgress { get => _jobsProgress; private set => Set(ref _jobsProgress, value); }

    private void OnJobAdded(FileJob j)
    {
        Jobs.Insert(0, j);
        j.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileJob.Progress)) Application.Current?.Dispatcher.BeginInvoke(UpdateJobsProgress);
        };
        UpdateJobsProgress();
        Raise(nameof(HasJobs));
    }

    private void UpdateJobsProgress()
    {
        var active = Jobs.Where(j => j.IsActive).ToList();
        ActiveJobs = active.Count;
        JobsProgress = active.Count == 0 ? 0 : active.Average(j => j.Progress);
    }

    private void OnJobFinished(FileJob j)
    {
        UpdateJobsProgress();
        if (j.UndoEntry != null && j.Status is JobStatus.Completed or JobStatus.CompletedWithErrors or JobStatus.Cancelled) Undo.Push(j.UndoEntry);
        foreach (var pane in new[] { Left, Right })
            foreach (var tab in pane.Tabs)
            {
                if (tab.IsSearch) { tab.PruneMissing(); continue; }
                if (tab.IsArchive && j.AffectedFolders.Any(f => tab.Location?.ArchiveFile is { } a && PathParser.PathEquals(Path.GetDirectoryName(a) ?? "", f)))
                {
                    Core.Archives.ArchiveService.Invalidate(tab.Location!.ArchiveFile!);
                    _ = tab.RefreshAsync();
                }
                else if (tab.IsFileSystem && j.AffectedFolders.Any(f => PathParser.PathEquals(f, tab.Path))) _ = tab.RefreshAsync();
                else if (tab.IsRecycleBin && j.Kind == "delete") _ = tab.RefreshAsync();
                else if (tab.IsRemote && j.AffectedFolders.Contains(tab.Path)) _ = tab.RefreshAsync();
            }
        RefreshDrives();
        TrimFinishedJobs();
        switch (j.Status)
        {
            case JobStatus.Completed: Toast($"{j.Title}: {j.StatusText}"); break;
            case JobStatus.CompletedWithErrors:
                Toast($"{j.Title}: {j.ErrorCount} problem(s). Open the task list for details.", error: true);
                break;
            case JobStatus.Failed: Toast($"{j.Title} failed: {j.Errors.FirstOrDefault()?.Message}", error: true); break;
            case JobStatus.Cancelled: Toast($"{j.Title} cancelled" + (j.UndoEntry != null ? " (Ctrl+Z undoes what was done)" : "")); break;
        }
        // Select the new items in the destination pane.
        if (j.Outputs.Count > 0 && j.Kind is "copy" or "move" or "extract" or "compress" or "rename")
        {
            string? dir = Path.GetDirectoryName(j.Outputs[0]);
            foreach (var pane in new[] { Left, Right })
                if (pane.Folder != null && dir != null && PathParser.PathEquals(pane.Folder, dir))
                    pane.SelectNames?.Invoke(j.Outputs.Select(o => Path.GetFileName(o)!));
        }
    }

    public void ClearFinishedJobs()
    {
        foreach (var j in Jobs.Where(j => j.IsFinished).ToList()) Jobs.Remove(j);
        Queue.ClearFinished();
        UpdateJobsProgress();
        Raise(nameof(HasJobs));
    }

    /// <summary>Finished jobs hold their output lists and errors; keep only the most recent ones.</summary>
    private void TrimFinishedJobs()
    {
        const int keep = 20;
        var old = Jobs.Where(x => x.IsFinished).Skip(keep).ToList();
        if (old.Count == 0) return;
        foreach (var x in old) Jobs.Remove(x);
        Queue.Forget(old);
        Raise(nameof(HasJobs));
    }

    public FileJob Enqueue(FileJob job) => Queue.Enqueue(job);

    // ---- session ----------------------------------------------------------------------------
    private StateService.Session CurrentSession(bool cleanExit) => new()
    {
        Panes = new List<StateService.PaneState> { Left.Snapshot(), Right.Snapshot() },
        ActivePane = _active.Index,
        CleanExit = cleanExit,
    };

    /// <summary>The window is closing normally: tabs, folder views and settings.</summary>
    public void SaveSession()
    {
        if (FilesHost.IsExtraWindow) return; // the first window owns session.json, folders.json and config.json
        StateService.SaveSession(CurrentSession(cleanExit: true));
        StateService.SaveFolders();
        ConfigService.Save();
    }

    /// <summary>Every few seconds while open, so a crash loses at most that much of the open tabs.</summary>
    public void SaveSessionIfChanged()
    {
        if (!FilesHost.IsExtraWindow) StateService.SaveSessionIfChanged(CurrentSession(cleanExit: false));
    }

    /// <summary><paramref name="fresh"/>: a new window (Ctrl+N) that ignores the saved tabs and starts in the first given folder.</summary>
    public void RestoreSession(IReadOnlyList<string> extraPaths, bool fresh = false)
    {
        var cfg = ConfigService.Current;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var s = fresh ? null : StateService.LoadSession();
        if (s is { CleanExit: false }) Log.Info("Restoring tabs after an unclean exit");
        else if (!cfg.RestoreTabs) s = null;
        string? leftStart = null;
        if (fresh && extraPaths.Count > 0) { leftStart = extraPaths[0]; extraPaths = extraPaths.Skip(1).ToList(); }
        var panes = new[] { Left, Right };
        for (int i = 0; i < 2; i++)
        {
            var ps = s?.Panes.ElementAtOrDefault(i);
            var tabs = ps?.Tabs.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new List<string>();
            if (tabs.Count == 0)
            {
                string start = i == 0 ? leftStart ?? cfg.LeftStartFolder : cfg.RightStartFolder;
                tabs.Add(string.IsNullOrWhiteSpace(start) ? (i == 0 ? home : PathParser.Downloads) : start);
            }
            foreach (var t in tabs) panes[i].AddTab(t, activate: false);
            panes[i].Active = panes[i].Tabs[Math.Clamp(ps?.Active ?? 0, 0, panes[i].Tabs.Count - 1)];
        }
        if (s != null && s.ActivePane == 1 && !_singlePane) SetActive(Right);
        foreach (var p in extraPaths) OpenPathInNewTab(p);
    }

    // ---- tabs across panes / workspaces --------------------------------------------------------

    public void MoveTabToOther(TabViewModel? tab = null)
    {
        tab ??= Active.Active;
        if (SinglePane) SinglePane = false;
        var target = tab.Pane == Left ? Right : Left;
        target.TakeTab(tab);
        SetActive(target);
    }

    /// <summary>Saves both panes' tabs under a name, replacing a workspace with the same name.</summary>
    public void SaveWorkspace(string name)
    {
        var list = ConfigService.Current.Workspaces;
        list.RemoveAll(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
        list.Add(new Workspace { Name = name, Panes = new List<StateService.PaneState> { Left.Snapshot(), Right.Snapshot() }, ActivePane = _active.Index });
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        ConfigService.Save();
        Toast($"Saved workspace {name}");
    }

    public void OpenWorkspace(Workspace w)
    {
        var panes = new[] { Left, Right };
        for (int i = 0; i < 2; i++)
        {
            var ps = w.Panes.ElementAtOrDefault(i);
            var tabs = ps?.Tabs.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            if (tabs is { Count: > 0 }) panes[i].ReplaceTabs(tabs, ps!.Active);
        }
        SetActive(w.ActivePane == 1 && !_singlePane ? Right : Left);
        Toast($"Opened workspace {w.Name}");
    }

    public void DeleteWorkspace(string name)
    {
        ConfigService.Current.Workspaces.RemoveAll(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
        ConfigService.Save();
        Toast($"Deleted workspace {name}");
    }

    /// <summary>Opens a path from the command line / another instance / the shell menu as a new tab.</summary>
    public void OpenPathInNewTab(string path)
    {
        string p = path.Trim().Trim('"');
        if (File.Exists(p) && !Core.Archives.ArchiveService.IsArchive(p))
        {
            var tab = _active.AddTab(Path.GetDirectoryName(p)!);
            tab.ItemsReplaced += SelectOnce;
            void SelectOnce(TabViewModel t, IReadOnlyList<string>? _, string? __)
            {
                t.ItemsReplaced -= SelectOnce;
                _active.SelectNames?.Invoke(new[] { Path.GetFileName(p) });
            }
            return;
        }
        _active.AddTab(p);
    }
}
