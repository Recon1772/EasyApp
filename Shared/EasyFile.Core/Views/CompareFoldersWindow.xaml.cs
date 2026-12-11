using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EasyFile.Core.Compare;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

public sealed class CompareRow
{
    public required CompareEntry Entry { get; init; }
    public string Rel => Entry.RelativePath + (Entry.IsDirectory ? "\\" : "");
    public string StatusText => Entry.Status switch
    {
        CompareStatus.Same => "Same",
        CompareStatus.LeftOnly => "Left only",
        CompareStatus.RightOnly => "Right only",
        CompareStatus.LeftNewer => "Left newer",
        CompareStatus.RightNewer => "Right newer",
        CompareStatus.Different => "Different",
        _ => "File vs folder",
    };
    public string LeftText => Describe(Entry.Left);
    public string RightText => Describe(Entry.Right);
    public Brush Brush => Entry.Status switch
    {
        CompareStatus.Same => Brushes.Transparent,
        CompareStatus.LeftOnly or CompareStatus.RightOnly => ThemeService.Brush("OkBrush"),
        CompareStatus.LeftNewer or CompareStatus.RightNewer => ThemeService.Brush("WarnBrush"),
        _ => ThemeService.Brush("AccentTextBrush"),
    };
    private static string Describe(EntryInfo? e) => e == null ? "—" : e.IsDirectory ? "folder" : $"{Format.Size(e.Size)} · {Format.Date(e.ModifiedUtc.ToLocalTime())}";
}

public sealed class PlanRow : ObservableObject
{
    public required SyncAction Action { get; init; }
    public bool Enabled { get => Action.Enabled; set { Action.Enabled = value; Raise(); } }
    public bool CanToggle => Action.Kind != SyncActionKind.Conflict;
    public string Rel => Action.RelativePath + (Action.IsDirectory ? "\\" : "");
    public string Reason => Action.Reason;
    public string ActionText => Action.Kind switch
    {
        SyncActionKind.CopyLeftToRight => Action.Overwrites ? "Update →" : "Copy →",
        SyncActionKind.CopyRightToLeft => Action.Overwrites ? "← Update" : "← Copy",
        SyncActionKind.DeleteRight => "Delete on right",
        SyncActionKind.DeleteLeft => "Delete on left",
        _ => "Skip (conflict)",
    };
}

/// <summary>Folder comparison by name / size / date / hash, and a sync that previews every change first.</summary>
public partial class CompareFoldersWindow : Window
{
    private readonly MainViewModel _vm;
    private IReadOnlyList<CompareEntry> _entries = Array.Empty<CompareEntry>();
    private string _left = "", _right = "";
    private string? _leftVolume, _rightVolume;
    /// <summary>The warning text the user already accepted for this comparison (asked again only when it changes).</summary>
    private string? _acknowledged;
    private CompareOptions _options = new();
    private CancellationTokenSource? _cts;

    public CompareFoldersWindow(MainViewModel vm, string left, string right)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        ThemeService.ApplyTitleBar(this);
        _vm = vm;
        LeftBox.Text = left;
        RightBox.Text = right;
        Loaded += (_, _) => CompareBtn.Focus(); // keyboard users can press Enter/Space to compare straight away
        Results.MouseDoubleClick += Results_DoubleClick;
        Closed += (_, _) => _cts?.Cancel();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) _cts?.Cancel(); };
    }

    private async void Compare_Click(object sender, RoutedEventArgs e) => await RunCompare();

    /// <summary>Compares the two folders; true when the result is ready for a sync preview.</summary>
    private async Task<bool> RunCompare()
    {
        var l = PathParser.Parse(LeftBox.Text);
        var r = PathParser.Parse(RightBox.Text);
        if (!Directory.Exists(l.Path) || !Directory.Exists(r.Path)) { Summary.Text = "Both folders must exist."; return false; }
        // Identity checks can touch the network (UNC, mapped drives): off the UI thread.
        var (overlap, lv, rv) = await Task.Run(() => (SyncSafety.Overlap(l.Path, r.Path), FileIdentity.VolumeId(l.Path), FileIdentity.VolumeId(r.Path)));
        if (overlap != null) { Summary.Text = overlap; SyncBtn.IsEnabled = false; return false; }
        _left = l.Path;
        _right = r.Path;
        _leftVolume = lv;
        _rightVolume = rv;
        _acknowledged = null;
        var o = new CompareOptions
        {
            By = (BySize.IsChecked == true ? CompareBy.Size : 0) | (ByDate.IsChecked == true ? CompareBy.Date : 0) | (ByHash.IsChecked == true ? CompareBy.Hash : 0),
            Recursive = Recursive.IsChecked == true,
        };
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Busy.Visibility = Visibility.Visible;
        CompareBtn.IsEnabled = SyncBtn.IsEnabled = false;
        var progress = new Progress<string>(p => Summary.Text = "Comparing " + p + "… (Esc cancels)");
        try
        {
            _entries = await Task.Run(() => FolderCompare.Compare(_left, _right, o, progress, cts.Token));
            _options = o;
            ShowResults();
            SyncBtn.IsEnabled = true;
            return true;
        }
        catch (OperationCanceledException) { Summary.Text = "Cancelled."; }
        catch (Exception ex) { Log.Error("Folder compare failed", ex); Summary.Text = Core.ErrorText.Friendly(ex); }
        finally { Busy.Visibility = Visibility.Collapsed; CompareBtn.IsEnabled = true; }
        return false;
    }

    private void ShowResults()
    {
        var rows = _entries.Where(x => OnlyDiff.IsChecked != true || x.IsDifferent).Select(x => new CompareRow { Entry = x }).ToList();
        Results.ItemsSource = rows;
        int diff = _entries.Count(x => x.IsDifferent && !x.IsDirectory);
        Summary.Text = diff == 0 ? $"Identical · {_entries.Count:N0} entries compared" : $"{diff:N0} file difference(s) · {_entries.Count:N0} entries compared";
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) { if (IsLoaded && _entries.Count > 0) ShowResults(); }

    private void Results_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Results.SelectedItem is CompareRow { Entry: { IsDirectory: false, Left: { } a, Right: { } b } })
            new CompareFilesWindow(a.FullPath, b.FullPath) { Owner = this }.Show();
    }

    // ---- sync ---------------------------------------------------------------------------------

    private void Sync_Click(object sender, RoutedEventArgs e)
    {
        Heading.Text = "SYNC PREVIEW";
        Results.Visibility = Visibility.Collapsed;
        Plan.Visibility = Visibility.Visible;
        SyncBar.Visibility = Visibility.Visible;
        BuildPlan();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        Heading.Text = "COMPARE FOLDERS";
        Results.Visibility = Visibility.Visible;
        Plan.Visibility = Visibility.Collapsed;
        SyncBar.Visibility = Visibility.Collapsed;
        ShowResults();
    }

    private void Plan_Changed(object sender, RoutedEventArgs e) { if (IsLoaded && Plan.Visibility == Visibility.Visible) BuildPlan(); }

    private SyncDirection Direction => DirRL.IsChecked == true ? SyncDirection.RightToLeft : DirTwo.IsChecked == true ? SyncDirection.TwoWay : SyncDirection.LeftToRight;
    private string ModeId => Direction switch { SyncDirection.RightToLeft => "mirror-rl", SyncDirection.TwoWay => "two-way", _ => "mirror-lr" };
    private string ModeText => Direction switch
    {
        SyncDirection.TwoWay => "Two-way sync" + (Mirror.IsChecked == true ? ", carry over deletions" : " (no deletes)"),
        SyncDirection.RightToLeft => "Mirror right → left" + (Mirror.IsChecked == true ? ", delete extras" : ", keep extras"),
        _ => "Mirror left → right" + (Mirror.IsChecked == true ? ", delete extras" : ", keep extras"),
    };

    private void BuildPlan()
    {
        var dir = Direction;
        bool deletes = Mirror.IsChecked == true;
        // Two-way sync can only tell "deleted there" from "new here" with a snapshot of the last sync of this pair.
        var snapshot = dir == SyncDirection.TwoWay && deletes ? SyncSnapshot.Load(ConfigService.SyncStateDir, _left, _right) : null;
        var actions = FolderCompare.PlanSync(_entries, _left, _right, dir, deletes, snapshot);
        string note = dir == SyncDirection.TwoWay && deletes && snapshot == null
            ? " First sync of this pair: no deletes until next time." : "";
        var warnings = SyncSafety.Warnings(_entries, actions, SyncSafety.FindPair(ConfigService.Current.SyncPairs, _left, _right), _leftVolume, _rightVolume);
        string warnText = string.Join("\n\n", warnings);
        if (warnings.Count > 0 && warnText != _acknowledged)
        {
            if (!Dialogs.Confirm(this, "CHECK THIS SYNC", warnText + "\n\nReview every line of the plan before you apply it.", "Review plan",
                    destructive: true, detail: $"{_left}\n{_right}"))
            {
                Back_Click(this, new RoutedEventArgs());
                return;
            }
            _acknowledged = warnText;
        }
        Plan.ItemsSource = actions.Select(a => new PlanRow { Action = a }).ToList();
        int copies = actions.Count(a => a.IsCopy && !a.Overwrites);
        int updates = actions.Count(a => a.IsCopy && a.Overwrites);
        int deleteCount = actions.Count(a => a.IsDelete);
        int conflicts = actions.Count(a => a.Kind == SyncActionKind.Conflict);
        Summary.Text = (warnings.Count > 0 ? "⚠ " + string.Join(" ", warnings) + " " : "") + (actions.Count == 0 ? "Nothing to do: already in sync." :
            $"{copies} copy · {updates} update · {deleteCount} delete · {conflicts} conflict(s) skipped. Untick anything you don't want." + RecycleWarning(actions)) + note;
        ApplyBtn.IsEnabled = actions.Any(a => a.Enabled);
        DryRun_Changed(this, new RoutedEventArgs());
    }

    /// <summary>Updates and deletes need the target drive's Recycle Bin; say so before anything runs.</summary>
    private string RecycleWarning(IReadOnlyList<SyncAction> actions)
    {
        var risky = actions.Where(a => a.IsDelete || a.Overwrites).ToList();
        string msg = "";
        foreach (var (root, name) in new[] { (_left, "left"), (_right, "right") })
            if (risky.Any(a => a.Target!.StartsWith(root, StringComparison.OrdinalIgnoreCase)) && !WindowsRecycleBin.DriveHasRecycleBin(root, out _))
                msg += $" ⚠ The {name} folder's drive has no Recycle Bin, so updates and deletes there will fail and be skipped (nothing is deleted permanently).";
        return msg;
    }

    private void DryRun_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyBtn.Content = DryRun.IsChecked == true ? "Dry run" : "Apply";
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Plan.ItemsSource is not List<PlanRow> rows) return;
        var all = rows.Select(r => r.Action).ToList();
        var actions = all.Where(a => a.Enabled).ToList();
        if (actions.Count == 0) return;
        var when = DateTime.Now;
        string left = _left, right = _right, mode = ModeText;
        if (DryRun.IsChecked == true)
        {
            try
            {
                string log = SyncLog.Save(ConfigService.SyncLogDir, when, SyncLog.Format(left, right, mode, when, all, errors: null));
                Summary.Text = "Dry run: nothing was changed. The log opened in the editor; untick Dry run to apply.";
                FilesHost.OpenEditor(log);
            }
            catch (Exception ex) { Summary.Text = "Could not write the log: " + Core.ErrorText.Friendly(ex); }
            return;
        }
        int copies = actions.Count(a => a.IsCopy && !a.Overwrites), updates = actions.Count(a => a.IsCopy && a.Overwrites), deletes = actions.Count(a => a.IsDelete);
        if (!Dialogs.Confirm(this, "APPLY SYNC", $"Really apply {actions.Count} action(s): {copies} copy, {updates} update, {deletes} delete? Old versions of updated files and deleted items go to the Recycle Bin.",
                "Apply", destructive: deletes > 0 || updates > 0, detail: $"{left}\n{right}"))
            return;
        var job = SyncJob.Create(actions, left, right);
        var vm = _vm;
        var options = _options;
        string? leftVolume = _leftVolume, rightVolume = _rightVolume;
        job.Finished += j =>
        {
            // Remember which drives a saved pair was synced with, to warn about a different drive on the same letter next time.
            if (j.Status != JobStatus.Cancelled)
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (SyncSafety.FindPair(ConfigService.Current.SyncPairs, left, right) is not { } pair) return;
                    pair.LeftVolume = leftVolume ?? pair.LeftVolume;
                    pair.RightVolume = rightVolume ?? pair.RightVolume;
                    ConfigService.Save();
                });
            try
            {
                string log = SyncLog.Save(ConfigService.SyncLogDir, when, SyncLog.Format(left, right, mode, when, all, j.Errors, j.Status == JobStatus.Cancelled));
                Application.Current?.Dispatcher.BeginInvoke(() => vm.Toast($"Sync log saved: {Path.GetFileName(log)}"));
            }
            catch (Exception ex) { Log.Error("Could not write the sync log", ex); }
            // Remember what is now the same on both sides (compared afresh, so failed or skipped items are not
            // counted), so the next two-way sync can tell deletions from new files.
            _ = Task.Run(() =>
            {
                try { SyncSnapshot.From(left, right, FolderCompare.Compare(left, right, options)).Save(ConfigService.SyncStateDir); }
                catch (Exception ex) { Log.Error("Could not save the sync snapshot", ex); }
            });
        };
        _vm.Enqueue(job);
        Close();
    }

    private void Logs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigService.SyncLogDir);
        _ = _vm.Active.AddTab(ConfigService.SyncLogDir);
        _vm.Window?.Activate();
    }

    // ---- saved pairs --------------------------------------------------------------------------

    private void Pairs_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = PairsBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string text, Action run) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => run(); m.Items.Add(mi); }
        var pairs = ConfigService.Current.SyncPairs;
        foreach (var p in pairs.ToList()) Add($"Run {p.Name}", () => _ = Run(p));
        if (pairs.Count > 0) m.Items.Add(new Separator());
        Add("Save this pair…", SavePair);
        foreach (var p in pairs.ToList()) Add($"Remove {p.Name}", () => { pairs.Remove(p); ConfigService.Save(); });
        m.IsOpen = true;
    }

    private void SavePair()
    {
        string l = PathParser.Parse(LeftBox.Text).Path, r = PathParser.Parse(RightBox.Text).Path;
        if (!Directory.Exists(l) || !Directory.Exists(r)) { Summary.Text = "Both folders must exist to save the pair."; return; }
        string? name = Dialogs.Input(this, "SAVE PAIR", "Name for this pair of folders:", $"{Path.GetFileName(l.TrimEnd('\\'))} ↔ {Path.GetFileName(r.TrimEnd('\\'))}", ok: "Save");
        if (string.IsNullOrWhiteSpace(name)) return;
        var pairs = ConfigService.Current.SyncPairs;
        pairs.RemoveAll(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        pairs.Add(new SyncPair
        {
            Name = name.Trim(), Left = l, Right = r, Mode = ModeId, DeleteExtras = Mirror.IsChecked == true,
            BySize = BySize.IsChecked == true, ByDate = ByDate.IsChecked == true, ByHash = ByHash.IsChecked == true,
            // Volume IDs read by the last comparison of these same folders (none read here: this runs on the UI thread).
            LeftVolume = PathParser.PathEquals(l, _left) && PathParser.PathEquals(r, _right) ? _leftVolume : null,
            RightVolume = PathParser.PathEquals(l, _left) && PathParser.PathEquals(r, _right) ? _rightVolume : null,
        });
        ConfigService.Save();
        Summary.Text = $"Saved pair {name.Trim()}.";
    }

    /// <summary>Loads a saved pair, compares, and opens the sync preview (dry run on). Nothing runs without Apply.</summary>
    public async Task Run(SyncPair p)
    {
        LeftBox.Text = p.Left;
        RightBox.Text = p.Right;
        BySize.IsChecked = p.BySize;
        ByDate.IsChecked = p.ByDate;
        ByHash.IsChecked = p.ByHash;
        (p.Mode switch { "mirror-rl" => DirRL, "two-way" => DirTwo, _ => DirLR }).IsChecked = true;
        Mirror.IsChecked = p.DeleteExtras;
        DryRun.IsChecked = true;
        Title = "Compare folders · " + p.Name;
        if (await RunCompare()) Sync_Click(this, new RoutedEventArgs());
    }
}
