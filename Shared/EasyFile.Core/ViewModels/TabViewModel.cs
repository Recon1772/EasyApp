using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using EasyFile.Core.Git;
using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.ViewModels;

public sealed record Crumb(string Name, string Path, bool IsLast);

/// <summary>One tab: a location, its listing, history, sort and view mode.</summary>
public sealed class TabViewModel : ObservableObject
{
    private Location? _location;
    private string _path = "";
    private ObservableCollection<FileItem> _items = new();
    private bool _isLoading;
    private string? _error;
    private string? _gitBranch;
    private string _view = ConfigService.Current.DefaultView;
    private string _sortColumn = "Name";
    private bool _sortDesc;
    private double[]? _columnWidths;
    private readonly List<string> _back = new();
    private readonly List<string> _forward = new();
    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _debounce;
    private long _freeSpace = -1;
    private string _searchStatus = "";
    private bool _isSearching;

    public TabViewModel(PaneViewModel pane)
    {
        Pane = pane;
        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await RefreshAsync(); };
    }

    /// <summary>The pane that holds this tab; changes when the tab is dragged to the other pane.</summary>
    public PaneViewModel Pane { get; internal set; }
    public Location? Location { get => _location; private set { Set(ref _location, value); Raise(nameof(IsFileSystem)); Raise(nameof(IsRecycleBin)); Raise(nameof(IsArchive)); Raise(nameof(IsSearch)); Raise(nameof(IsDiskUsage)); Raise(nameof(IsRemote)); } }
    public string Path { get => _path; private set { if (Set(ref _path, value)) { Raise(nameof(Title)); Raise(nameof(Segments)); } } }
    public string Title => _location?.Kind == LocationKind.Search ? "Search" : _location?.Title ?? "…";
    public IReadOnlyList<Crumb> Segments => BuildSegments();
    public ObservableCollection<FileItem> Items { get => _items; private set => Set(ref _items, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(IsEmpty)); } }
    public bool IsEmpty => !_isLoading && _items.Count == 0;
    public string? GitBranch { get => _gitBranch; private set => Set(ref _gitBranch, value); }
    public long FreeSpace { get => _freeSpace; private set => Set(ref _freeSpace, value); }
    public bool IsFileSystem => _location?.Kind == LocationKind.FileSystem;
    public bool IsRecycleBin => _location?.Kind == LocationKind.RecycleBin;
    public bool IsArchive => _location?.Kind == LocationKind.Archive;
    public bool IsSearch => _location?.Kind == LocationKind.Search;
    public bool IsDiskUsage => _location?.Kind == LocationKind.DiskUsage;
    public bool IsRemote => _location?.Kind == LocationKind.Remote;
    private bool _isUnencrypted;
    /// <summary>A plain-FTP tab: the path bar shows UNENCRYPTED.</summary>
    public bool IsUnencrypted { get => _isUnencrypted; private set => Set(ref _isUnencrypted, value); }
    /// <summary>For a remote tab: its saved connection and the folder on the server.</summary>
    public (Core.Remote.RemoteConnection Conn, string Dir)? RemoteTarget =>
        IsRemote && Core.Remote.RemoteService.FindByUrl(_path, out var dir) is { } c ? (c, dir) : null;
    private DiskUsageScan? _usage;
    /// <summary>The scan shown when this tab is a disk-usage tab; null otherwise.</summary>
    public DiskUsageScan? Usage { get => _usage; private set => Set(ref _usage, value); }
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    public string SearchStatus { get => _searchStatus; set => Set(ref _searchStatus, value); }
    public bool IsSearching { get => _isSearching; set => Set(ref _isSearching, value); }
    public CancellationTokenSource? SearchCts { get; set; }

    private string _filterText = "";
    /// <summary>Quick filter typed in the pane (hides rows that don't match). Cleared when the tab opens another location.</summary>
    public string FilterText { get => _filterText; set => Set(ref _filterText, value ?? ""); }
    /// <summary>For a search started from the quick filter: the folder and query, so it can be saved.</summary>
    public string? QueryRoot { get; set; }
    private string? _queryText;
    public string? QueryText { get => _queryText; set => Set(ref _queryText, value); }

    public string View { get => _view; set { if (Set(ref _view, value)) SaveFolderView(); } }

    private static readonly string[] ViewOrder = { "details", "list", "grid" };

    /// <summary>The view <paramref name="step"/> places after <paramref name="view"/> in details, list, grid; stops at the ends.</summary>
    public static string StepView(string view, int step) =>
        ViewOrder[Math.Clamp(Array.IndexOf(ViewOrder, view) is var i and >= 0 ? i + step : 0, 0, ViewOrder.Length - 1)];
    public string SortColumn => _sortColumn;
    public bool SortDescending => _sortDesc;
    public double[]? ColumnWidths { get => _columnWidths; set { _columnWidths = value; SaveFolderView(); } }

    /// <summary>Raised after Items is replaced; carries the names the view should select.</summary>
    public event Action<TabViewModel, IReadOnlyList<string>?, string?>? ItemsReplaced;

    /// <summary>
    /// Raised after a refresh updated Items in place (rows kept, added, removed, moved). Carries names to select,
    /// or null to leave the selection and scroll position as they are.
    /// </summary>
    public event Action<TabViewModel, IReadOnlyList<string>?>? ItemsMerged;

    /// <summary>Supplied by the view: names currently selected (to keep across refreshes).</summary>
    public Func<IReadOnlyList<string>>? CaptureSelection { get; set; }

    public string? FolderPath => IsFileSystem ? _path : null;

    private IReadOnlyList<Crumb> BuildSegments()
    {
        if (_location?.Kind == LocationKind.Search) return new[] { new Crumb(_path[7..], _path, true) };
        if (_location?.Kind == LocationKind.DiskUsage) return new[] { new Crumb("Disk usage of " + _path[Location.DiskUsagePrefix.Length..], _path, true) };
        if (RemoteTarget is { } rt)
        {
            var crumbs = new List<(string Name, string Path)> { ($"{rt.Conn.User}@{rt.Conn.Host}", rt.Conn.Root) };
            string acc = "";
            foreach (var part in rt.Dir.Split('/', StringSplitOptions.RemoveEmptyEntries))
                crumbs.Add((part, Core.Remote.RemoteUrl.Format(rt.Conn, acc += "/" + part)));
            return crumbs.Select((x, i) => new Crumb(x.Name, x.Path, i == crumbs.Count - 1)).ToList();
        }
        var s = PathParser.Segments(_path);
        return s.Select((x, i) => new Crumb(x.Name, x.Path, i == s.Count - 1)).ToList();
    }

    // ---- navigation -------------------------------------------------------------------------

    // True for a background tab that knows its folder but hasn't listed it yet (see EnsureLoaded).
    private bool _loadPending;

    /// <summary>Lists the folder of a background tab the first time it is shown.</summary>
    public void EnsureLoaded()
    {
        if (!_loadPending || _location == null) return;
        _loadPending = false;
        _ = LoadAsync(_location, null, null, newLocation: true);
    }

    /// <param name="deferIfHidden">Opening a tab in the background (session restore): find the location now but
    /// list it only when the tab is first shown, so many restored tabs don't slow the start.</param>
    public async Task<bool> NavigateAsync(string input, bool pushHistory = true, string? selectName = null, bool deferIfHidden = false)
    {
        if (Core.Remote.RemoteUrl.IsRemote(input) && !FilesHost.NetworkAllowed)
        {
            Pane.Main.Toast("Remote connections are off. Turn on \"Allow network features\" in Settings › Privacy and network.", error: true);
            return false;
        }
        string? current = IsFileSystem ? _path : null;
        Location? loc;
        string? err;
        if (NetworkTarget(input, current) is { } share)
        {
            // Resolving touches the share; an offline one must not block the UI thread.
            // A share found offline a few seconds ago answers at once instead of waiting for another timeout.
            bool recentlyOffline = NetworkPaths.StateOf(share) == NetState.Offline && NetworkPaths.CheckedUtc(share) > DateTime.UtcNow.AddSeconds(-15);
            if (recentlyOffline || !await NetworkPaths.ProbeAsync(share))
            {
                Pane.Main.Toast($"{NetworkPaths.ShareRoot(share)} is offline or not responding.", error: true);
                return false;
            }
            try { (loc, err) = await NetworkPaths.RunAsync(share, () => (LocationLoader.Resolve(input, current, out var e), e), TimeSpan.FromSeconds(10)); }
            catch (TimeoutException ex) { (loc, err) = (null, ex.Message); }
        }
        else loc = LocationLoader.Resolve(input, current, out err);
        if (loc == null)
        {
            Pane.Main.Toast(err ?? "Cannot open that location.", error: true);
            return false;
        }
        if (loc.Kind == LocationKind.Search) return false;
        if (loc.Kind == LocationKind.DiskUsage) { BeginDiskUsage(loc, pushHistory); return true; }
        if (pushHistory && _location != null && !string.Equals(_path, loc.Path, StringComparison.OrdinalIgnoreCase))
        {
            _back.Add(_path);
            if (_back.Count > 100) _back.RemoveAt(0);
            _forward.Clear();
        }
        SearchCts?.Cancel();
        EndDiskUsage();
        if (deferIfHidden && Pane.Active != this && _location == null && loc.Kind is LocationKind.FileSystem or LocationKind.Archive)
        {
            Location = loc;
            Path = loc.Path;
            LoadFolderView();
            Raise(nameof(Title));
            _loadPending = true;
        }
        else
        {
            _loadPending = false;
            await LoadAsync(loc, selectName != null ? new[] { selectName } : null, selectName, newLocation: true);
        }
        if (loc.Kind == LocationKind.FileSystem)
        {
            ConfigService.AddRecent(loc.Path);
            Pane.Main.RecentChanged();
        }
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoForward));
        return true;
    }

    /// <summary>The folder path when input points at a network share or mapped drive, else null.</summary>
    private static string? NetworkTarget(string input, string? current)
    {
        if (input.StartsWith("search:", StringComparison.OrdinalIgnoreCase)) return null;
        if (input.StartsWith(Location.DiskUsagePrefix, StringComparison.OrdinalIgnoreCase)) input = input[Location.DiskUsagePrefix.Length..];
        var parsed = PathParser.Parse(input, current);
        if (parsed.Kind != PathKind.FileSystem || !NetworkPaths.IsNetwork(parsed.Path)) return null;
        // "\\server" alone: Resolve explains that a share name is needed.
        if (parsed.Path.StartsWith(@"\\") && parsed.Path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2) return null;
        return parsed.Path;
    }

    public async Task GoBackAsync()
    {
        if (_back.Count == 0) return;
        string target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _forward.Add(_path);
        string from = _path;
        if (!await NavigateAsync(target, pushHistory: false, selectName: ChildName(target, from))) _forward.RemoveAt(_forward.Count - 1);
        Raise(nameof(CanGoBack)); Raise(nameof(CanGoForward));
    }

    public async Task GoForwardAsync()
    {
        if (_forward.Count == 0) return;
        string target = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        _back.Add(_path);
        if (!await NavigateAsync(target, pushHistory: false))
        {
            // Navigation failed: put the history back the way it was.
            _back.RemoveAt(_back.Count - 1);
            _forward.Add(target);
        }
        Raise(nameof(CanGoBack)); Raise(nameof(CanGoForward));
    }

    public async Task GoUpAsync()
    {
        string? parent = ParentOf(_path);
        if (parent == null) return;
        await NavigateAsync(parent, selectName: System.IO.Path.GetFileName(_path.TrimEnd('\\')) is { Length: > 0 } n ? n : _path);
    }

    public string? ParentOf(string path)
    {
        if (_location?.Kind is LocationKind.ThisPC or LocationKind.RecycleBin or LocationKind.Network or LocationKind.Search or LocationKind.DiskUsage) return null;
        if (IsRemote) return RemoteTarget is { } rt && Core.Remote.RemotePath.Parent(rt.Dir) is { } up ? Core.Remote.RemoteUrl.Format(rt.Conn, up) : null;
        string trimmed = path.TrimEnd('\\');
        string? parent = System.IO.Path.GetDirectoryName(trimmed);
        if (parent == null) return PathParser.ThisPC; // drive root -> This PC
        if (trimmed.StartsWith(@"\\") && parent.Count(c => c == '\\') < 3) return PathParser.Network;
        return parent;
    }

    private static string? ChildName(string parent, string child)
    {
        if (!child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return child[(parent.TrimEnd('\\').Length + 1)..].Split('\\')[0];
    }

    public Task RefreshAsync(string? selectName = null)
    {
        if (_location == null || _location.Kind == LocationKind.Search) { ApplySearchSort(); return Task.CompletedTask; }
        if (_loadPending) return Task.CompletedTask; // not listed yet: it lists fresh when first shown
        if (_location.Kind == LocationKind.DiskUsage) { Usage?.Start(); return Task.CompletedTask; } // F5 scans again
        var keep = selectName != null ? new[] { selectName } : CaptureSelection?.Invoke();
        return LoadAsync(_location, keep, selectName, newLocation: false);
    }

    private async Task LoadAsync(Location loc, IReadOnlyList<string>? select, string? focus, bool newLocation)
    {
        long loadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        if (newLocation)
        {
            IconService.CancelPending();
            Location = loc;
            Path = loc.Path;
            FilterText = "";
            QueryRoot = QueryText = null;
            LoadFolderView();
            Raise(nameof(Title));
            StopWatching();
            GitBranch = null;
            IsCloud = false;
            IsUnencrypted = false;
            if (loc.Kind == LocationKind.Remote) FreeSpace = -1;
        }
        IsLoading = true;
        var cfg = ConfigService.Current;
        string sortCol = _sortColumn;
        bool desc = _sortDesc;
        LoadResult result;
        if (loc.Kind == LocationKind.Remote)
        {
            result = await LoadRemoteAsync(loc, cfg.ShowHidden, sortCol, desc, cts.Token);
            if (cts.IsCancellationRequested) return;
            Error = result.Error;
            Items = new ObservableCollection<FileItem>(result.Items);
            IsLoading = false;
            Raise(nameof(IsEmpty));
            ItemsReplaced?.Invoke(this, select, focus);
            Pane.Main.StatusChanged();
            return;
        }
        bool onNetwork = loc.Kind is LocationKind.FileSystem or LocationKind.Archive && NetworkPaths.IsNetwork(loc.ArchiveFile ?? loc.Path);
        try
        {
            var work = Task.Run(() =>
            {
                var r = LocationLoader.Load(loc, cfg.ShowHidden, cfg.ShowSystem, cts.Token);
                r.Items.Sort(new FileItemComparer(sortCol, desc));
                return r;
            }, cts.Token);
            // A share that stops answering mid-listing must not leave the tab loading forever.
            result = onNetwork ? await work.WaitAsync(TimeSpan.FromSeconds(60)) : await work;
        }
        catch (OperationCanceledException) { return; }
        catch (TimeoutException)
        {
            if (cts.IsCancellationRequested) return;
            NetworkPaths.Record(NetworkPaths.ShareRoot(loc.Path), NetState.Offline);
            result = new LoadResult { Location = loc, Error = $"{NetworkPaths.ShareRoot(loc.Path)} stopped responding." };
        }
        if (cts.IsCancellationRequested) return;

        // A refresh of the folder already shown updates the rows in place: no flicker, selection/scroll/icons stay.
        var items = result.Items;
        bool merged = !newLocation && loc.Kind == LocationKind.FileSystem && result.Error == null && Error == null
            && MergeInto(_items, items);
        if (merged) items = _items.ToList();
        Error = result.Error;
        if (!merged) Items = new ObservableCollection<FileItem>(items);
        IsLoading = false;
        Raise(nameof(IsEmpty));
        if (merged) ItemsMerged?.Invoke(this, focus != null ? select : null);
        else ItemsReplaced?.Invoke(this, select, focus);
        if (loc.Kind == LocationKind.FileSystem) FilesHost.FolderShown(loc.Path, items.Count, loadStarted);

        if (loc.Kind == LocationKind.FileSystem && result.Error == null)
        {
            if (newLocation) StartWatching(loc.Path, onNetwork, cts.Token);
            UpdateFreeSpace(loc.Path);
            if (cfg.GitStatus) _ = LoadGitAsync(loc.Path, items, cts.Token);
            if (!onNetwork) _ = LoadCloudAsync(loc.Path, items, cts.Token);
        }
        else if (loc.Kind == LocationKind.Archive) UpdateFreeSpace(loc.ArchiveFile!);
        Pane.Main.StatusChanged();
    }

    /// <summary>Lists a folder on a server through the shared browsing connection (timeouts inside RemoteService).</summary>
    private async Task<LoadResult> LoadRemoteAsync(Location loc, bool showHidden, string sortCol, bool desc, CancellationToken ct)
    {
        var conn = Core.Remote.RemoteService.FindByUrl(loc.Path, out var dir);
        if (conn == null) return new LoadResult { Location = loc, Error = "This connection is no longer saved." };
        try
        {
            var entries = await Core.Remote.RemoteService.BrowseAsync(conn, c => c.List(dir), ct);
            IsUnencrypted = Core.Remote.RemoteService.IsPlain(conn);
            var items = entries
                .Where(e => showHidden || !e.Name.StartsWith('.'))
                .Select(e => new FileItem(e.Name, Core.Remote.RemoteUrl.Format(conn, Core.Remote.RemotePath.Combine(dir, e.Name)), e.IsDirectory,
                    e.Size, e.Modified, e.Modified, (e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal) | (e.IsLink ? FileAttributes.ReparsePoint : 0),
                    ItemSource.Remote))
                .ToList();
            items.Sort(new FileItemComparer(sortCol, desc));
            return new LoadResult { Location = loc, Items = items };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new LoadResult { Location = loc, Error = "Not connected." };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Listing {loc.Path} failed: {ex.Message}");
            return new LoadResult { Location = loc, Error = ex is Core.Remote.RemoteException ? ex.Message : Core.ErrorText.Friendly(ex) };
        }
    }

    /// <summary>Bumped on every free-space request, so a slow reply for a folder already left is dropped.</summary>
    private int _freeSpaceRequest;

    private async void UpdateFreeSpace(string path)
    {
        int request = ++_freeSpaceRequest;
        if (NetworkPaths.IsNetwork(path))
        {
            long free;
            try
            {
                free = await NetworkPaths.RunAsync(path,
                    () => Interop.NativeMethods.GetDiskFreeSpaceEx(path, out ulong f, out _, out _) ? (long)f : -1, TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                Log.Info($"Free space of {path} unknown: {ex.Message}");
                free = -1;
            }
            if (request == _freeSpaceRequest) FreeSpace = free;
            return;
        }
        try
        {
            FreeSpace = Interop.NativeMethods.GetDiskFreeSpaceEx(path, out ulong free, out _, out _) ? (long)free : -1;
        }
        catch { FreeSpace = -1; }
    }

    private async Task LoadGitAsync(string folder, List<FileItem> items, CancellationToken ct)
    {
        try
        {
            var (repo, status) = await Task.Run(() =>
            {
                var r = GitReader.FindRepo(folder);
                return r == null ? (null, null) : (r, GitReader.StatusForFolder(r, folder, ct));
            }, ct);
            if (ct.IsCancellationRequested) return;
            GitBranch = repo?.Branch;
            if (status == null) return;
            foreach (var it in items)
                if (status.TryGetValue(it.Name, out var s)) it.Git = s;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warn("Git status failed: " + ex.Message); }
    }

    private bool _isCloud;
    /// <summary>The folder is inside a OneDrive (or other cloud-files) sync root.</summary>
    public bool IsCloud { get => _isCloud; private set => Set(ref _isCloud, value); }

    /// <summary>Cloud sync icons: attributes first (free), then which items are still syncing or failed.</summary>
    private async Task LoadCloudAsync(string folder, List<FileItem> items, CancellationToken ct)
    {
        try
        {
            var states = await Task.Run(() =>
            {
                if (!CloudFiles.IsInSyncRoot(folder)) return null;
                var notInSync = CloudFiles.NotInSync(folder, ct);
                var s = new CloudState[items.Count];
                for (int i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    s[i] = notInSync.Contains(items[i].Name) ? CloudFiles.SyncingOrError(items[i].FullPath) : CloudFiles.FromAttributes(items[i].Attributes);
                }
                return s;
            }, ct);
            if (ct.IsCancellationRequested) return;
            IsCloud = states != null;
            if (states == null) return;
            for (int i = 0; i < items.Count; i++) items[i].Cloud = states[i];
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warn("Cloud status failed: " + ex.Message); }
    }

    /// <summary>More changes than this in one refresh: replacing the list is cheaper than editing it row by row.</summary>
    internal const int MaxMergeChanges = 5000;

    /// <summary>
    /// Edits <paramref name="current"/> so it ends up as <paramref name="fresh"/> (same order), keeping the existing row
    /// object for every name that is still there (its details updated in place). Returns false, changing nothing, when
    /// there are too many changes to be worth it.
    /// </summary>
    internal static bool MergeInto(ObservableCollection<FileItem> current, List<FileItem> fresh)
    {
        var old = new Dictionary<string, FileItem>(current.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var it in current) old.TryAdd(it.Name, it);
        var target = new List<FileItem>(fresh.Count);
        var keep = new HashSet<FileItem>(ReferenceEqualityComparer.Instance);
        int changes = 0;
        foreach (var f in fresh)
        {
            // Exact name: a case-only rename (Readme -> README) gets a new row so the new spelling shows.
            if (old.TryGetValue(f.Name, out var o) && o.Name == f.Name && o.IsDirectory == f.IsDirectory && o.Source == f.Source && keep.Add(o))
            {
                if (!o.SameAs(f)) changes++;
                target.Add(o);
            }
            else { target.Add(f); changes++; }
        }
        changes += current.Count - keep.Count;
        if (changes > MaxMergeChanges) return false;

        for (int i = 0; i < fresh.Count; i++)
            if (!ReferenceEquals(target[i], fresh[i]) && !target[i].SameAs(fresh[i])) target[i].UpdateFrom(fresh[i]);
        for (int i = current.Count - 1; i >= 0; i--)
            if (!keep.Contains(current[i])) current.RemoveAt(i);
        for (int i = 0; i < target.Count; i++)
        {
            if (i < current.Count && ReferenceEquals(current[i], target[i])) continue;
            int at = keep.Contains(target[i]) ? IndexOf(current, target[i], i + 1) : -1;
            if (at >= 0) current.Move(at, i);
            else current.Insert(i, target[i]);
        }
        return true;
    }

    private static int IndexOf(ObservableCollection<FileItem> list, FileItem item, int from)
    {
        for (int i = from; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return i;
        return -1;
    }

    // ---- watcher ------------------------------------------------------------------------------

    private async void StartWatching(string path, bool onNetwork, CancellationToken ct)
    {
        if (onNetwork)
        {
            // Creating a watcher on a share talks to the server: do it on a worker.
            FileSystemWatcher? w = null;
            try { w = await NetworkPaths.RunAsync(path, () => CreateWatcher(path), TimeSpan.FromSeconds(10)); }
            catch (Exception ex) { Log.Info($"Not watching {path}: {ex.Message}"); }
            if (w == null) return;
            if (ct.IsCancellationRequested || _watcher != null) { w.Dispose(); return; }
            _watcher = w;
            return;
        }
        try { _watcher = CreateWatcher(path); }
        catch (Exception ex) { Log.Info($"Not watching {path}: {ex.Message}"); }
    }

    private FileSystemWatcher CreateWatcher(string path)
    {
        var w = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
            InternalBufferSize = 64 * 1024,
        };
        FileSystemEventHandler h = (_, _) => Poke();
        w.Created += h; w.Deleted += h; w.Changed += h;
        w.Renamed += (_, _) => Poke();
        w.Error += (_, _) => Poke();
        w.EnableRaisingEvents = true;
        return w;
    }

    private void Poke()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // An event queued just before Close() must not restart the refresh timer of a closed tab.
            if (_closed) return;
            // Big folders refresh less often so a flood of changes cannot stall the UI.
            _debounce.Interval = TimeSpan.FromMilliseconds(_items.Count > 20000 ? 2000 : 400);
            _debounce.Stop();
            _debounce.Start();
        });
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    private bool _closed;

    public void Close()
    {
        _closed = true;
        _loadCts?.Cancel();
        SearchCts?.Cancel();
        EndDiskUsage();
        StopWatching();
        _debounce.Stop();
    }

    /// <summary>
    /// Turns this tab into a disk-usage view of a folder (a treemap, scanned in the background).
    /// The file list is emptied, so file commands (delete, rename…) have nothing selected to act on.
    /// </summary>
    private void BeginDiskUsage(Location loc, bool pushHistory)
    {
        _loadCts?.Cancel();
        SearchCts?.Cancel();
        StopWatching();
        if (pushHistory && _location != null && !string.Equals(_path, loc.Path, StringComparison.OrdinalIgnoreCase))
        {
            _back.Add(_path);
            if (_back.Count > 100) _back.RemoveAt(0);
            _forward.Clear();
        }
        FilterText = "";
        QueryRoot = QueryText = null;
        EndDiskUsage();
        Location = loc;
        Path = loc.Path;
        Raise(nameof(Title));
        Items = new ObservableCollection<FileItem>();
        Error = null;
        GitBranch = null;
        ItemsReplaced?.Invoke(this, null, null);
        Usage = new DiskUsageScan(loc.Path[Location.DiskUsagePrefix.Length..]);
        Usage.Start();
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoForward));
    }

    private void EndDiskUsage()
    {
        Usage?.Cancel();
        Usage = null;
    }

    // ---- sort / view ----------------------------------------------------------------------

    public void SortBy(string column)
    {
        if (_sortColumn == column) _sortDesc = !_sortDesc;
        else { _sortColumn = column; _sortDesc = column is "Size" or "Modified"; }
        Raise(nameof(SortColumn));
        Raise(nameof(SortDescending));
        SaveFolderView();
        var keep = CaptureSelection?.Invoke();
        var sorted = _items.ToList();
        sorted.Sort(new FileItemComparer(_sortColumn, _sortDesc));
        Items = new ObservableCollection<FileItem>(sorted);
        ItemsReplaced?.Invoke(this, keep, null);
    }

    private void ApplySearchSort()
    {
        var sorted = _items.ToList();
        sorted.Sort(new FileItemComparer(_sortColumn, _sortDesc));
        Items = new ObservableCollection<FileItem>(sorted);
        ItemsReplaced?.Invoke(this, CaptureSelection?.Invoke(), null);
    }

    private void LoadFolderView()
    {
        var v = _location?.Kind == LocationKind.FileSystem ? StateService.GetView(_path) : null;
        _view = v?.View ?? (_location?.Kind == LocationKind.ThisPC ? "grid" : ConfigService.Current.DefaultView);
        _sortColumn = v?.Sort ?? (_location?.Kind == LocationKind.RecycleBin ? "Modified" : "Name");
        _sortDesc = v?.Descending ?? _location?.Kind == LocationKind.RecycleBin;
        _columnWidths = v?.Columns;
        Raise(nameof(View));
        Raise(nameof(SortColumn));
        Raise(nameof(SortDescending));
        Raise(nameof(ColumnWidths));
    }

    private void SaveFolderView()
    {
        if (_location?.Kind != LocationKind.FileSystem) return;
        StateService.SetView(_path, new StateService.FolderView { View = _view, Sort = _sortColumn, Descending = _sortDesc, Columns = _columnWidths });
    }

    // ---- search results ---------------------------------------------------------------------

    public void BeginSearch(string title)
    {
        _loadCts?.Cancel();
        StopWatching();
        if (_location != null && _location.Kind != LocationKind.Search) { _back.Add(_path); _forward.Clear(); }
        EndDiskUsage();
        FilterText = "";
        QueryRoot = QueryText = null;
        Location = new Location(LocationKind.Search, "search:" + title);
        Path = "search:" + title;
        _view = "details";
        _sortColumn = "Name";
        _sortDesc = false;
        Raise(nameof(View));
        Raise(nameof(Title));
        Items = new ObservableCollection<FileItem>();
        Error = null;
        GitBranch = null;
        ItemsReplaced?.Invoke(this, null, null);
        Raise(nameof(CanGoBack));
    }

    public void AddResults(IEnumerable<FileItem> batch)
    {
        foreach (var i in batch) _items.Add(i);
        Raise(nameof(IsEmpty));
        Pane.Main.StatusChanged();
    }

    /// <summary>Removes rows whose files are gone (after deletes inside search results).</summary>
    public void PruneMissing()
    {
        for (int i = _items.Count - 1; i >= 0; i--)
            if (!File.Exists(_items[i].FullPath) && !Directory.Exists(_items[i].FullPath)) _items.RemoveAt(i);
        Raise(nameof(IsEmpty));
    }
}
