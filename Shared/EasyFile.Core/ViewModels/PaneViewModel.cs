using System.Collections.ObjectModel;
using EasyFile.Services;

namespace EasyFile.ViewModels;

/// <summary>One side of the dual-pane window: a strip of tabs.</summary>
public sealed class PaneViewModel : ObservableObject
{
    private TabViewModel? _active;
    private bool _isActive;
    private readonly Stack<string> _closed = new();

    public PaneViewModel(MainViewModel main, int index)
    {
        Main = main;
        Index = index;
    }

    public MainViewModel Main { get; }
    public int Index { get; }
    public ObservableCollection<TabViewModel> Tabs { get; } = new();

    public TabViewModel Active
    {
        get => _active!;
        set
        {
            if (value == null || _active == value) return;
            _active = value;
            value.EnsureLoaded();
            Raise();
            Main.StatusChanged();
        }
    }

    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    // ---- hooks the PaneView fills in -----------------------------------------------------
    public Func<IReadOnlyList<FileItem>>? GetSelection { get; set; }
    public Func<FileItem?>? GetFocused { get; set; }
    public Action<IEnumerable<string>>? SelectNames { get; set; }
    public Action<Func<FileItem, bool>>? SelectWhere { get; set; }
    public Action? FocusList { get; set; }
    public Action? EditPath { get; set; }

    public IReadOnlyList<FileItem> Selection => GetSelection?.Invoke() ?? Array.Empty<FileItem>();
    public FileItem? Focused => GetFocused?.Invoke();

    /// <summary>Selected items, or the focused one when nothing is selected.</summary>
    public IReadOnlyList<FileItem> Targets
    {
        get
        {
            var s = Selection;
            if (s.Count > 0) return s;
            return Focused is { } f ? new[] { f } : Array.Empty<FileItem>();
        }
    }

    public string? Folder => Active?.FolderPath;

    public TabViewModel AddTab(string path, bool activate = true, int? at = null)
    {
        var tab = new TabViewModel(this);
        if (at is int i && i >= 0 && i <= Tabs.Count) Tabs.Insert(i, tab); else Tabs.Add(tab);
        if (activate || _active == null) Active = tab;
        _ = tab.NavigateAsync(path, pushHistory: false, deferIfHidden: !activate).ContinueWith(t =>
        {
            if (!t.Result) _ = tab.NavigateAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), pushHistory: false);
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return tab;
    }

    public void CloseTab(TabViewModel? tab = null)
    {
        tab ??= Active;
        if (Tabs.Count <= 1) return;
        int idx = Tabs.IndexOf(tab);
        if (tab.IsFileSystem || tab.IsArchive) _closed.Push(tab.Path);
        tab.Close();
        Tabs.Remove(tab);
        if (_active == tab) Active = Tabs[Math.Min(idx, Tabs.Count - 1)];
    }

    /// <summary>Moves a tab within this strip (drag to reorder).</summary>
    public void MoveTab(TabViewModel tab, int to)
    {
        int from = Tabs.IndexOf(tab);
        if (from < 0) return;
        to = Math.Clamp(to, 0, Tabs.Count - 1);
        if (from != to) Tabs.Move(from, to);
    }

    /// <summary>Opens the same location in a new tab right after this one, with the same view.</summary>
    public void DuplicateTab(TabViewModel? tab = null)
    {
        tab ??= Active;
        if (tab.IsSearch) { Main.Toast("Search results can't be duplicated. Run the search again in a new tab."); return; }
        AddTab(tab.Path, at: Tabs.IndexOf(tab) + 1);
    }

    /// <summary>Takes a tab from the other pane, keeping its history and listing. The last tab of a pane is copied instead.</summary>
    public void TakeTab(TabViewModel tab, int? at = null)
    {
        var from = tab.Pane;
        if (from == this) { if (at is int i) MoveTab(tab, i); return; }
        if (from.Tabs.Count <= 1)
        {
            if (tab.IsSearch) { Main.Toast("This is the pane's only tab, and search results can't be copied."); return; }
            AddTab(tab.Path, at: at);
            return;
        }
        int idx = from.Tabs.IndexOf(tab);
        from.Tabs.Remove(tab);
        if (from._active == tab) from.Active = from.Tabs[Math.Min(idx, from.Tabs.Count - 1)];
        tab.Pane = this;
        if (at is int a && a >= 0 && a <= Tabs.Count) Tabs.Insert(a, tab); else Tabs.Add(tab);
        Active = tab;
    }

    /// <summary>Replaces every tab with the given locations (opening a workspace). Old tabs go to "Reopen closed tab".</summary>
    public void ReplaceTabs(IReadOnlyList<string> paths, int active)
    {
        if (paths.Count == 0) return;
        var old = Tabs.ToList();
        foreach (var p in paths) AddTab(p, activate: false);
        foreach (var t in old)
        {
            if (t.IsFileSystem || t.IsArchive) _closed.Push(t.Path);
            t.Close();
            Tabs.Remove(t);
        }
        _active = null;
        Active = Tabs[Math.Clamp(active, 0, Tabs.Count - 1)];
    }

    public void CloseOthers(TabViewModel? keep = null)
    {
        keep ??= Active;
        Active = keep;
        foreach (var t in Tabs.Where(t => t != keep).ToList()) CloseTab(t);
    }

    public void ReopenClosed()
    {
        if (_closed.Count > 0) AddTab(_closed.Pop());
    }

    public void NextTab(int delta)
    {
        if (Tabs.Count < 2) return;
        int i = (Tabs.IndexOf(Active) + delta + Tabs.Count) % Tabs.Count;
        Active = Tabs[i];
    }

    public StateService.PaneState Snapshot() => new()
    {
        Tabs = Tabs.Where(t => t.IsFileSystem || t.IsArchive || t.Location?.Kind is LocationKind.ThisPC or LocationKind.RecycleBin)
                   .Select(t => t.Path).ToList(),
        Active = Math.Max(0, Tabs.Where(t => t.IsFileSystem || t.IsArchive || t.Location?.Kind is LocationKind.ThisPC or LocationKind.RecycleBin).ToList().IndexOf(Active)),
    };
}
