using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>One line in the "Opens" list.</summary>
public sealed record WorkspaceItemRow(WorkspaceItem Item, string Title, string Detail)
{
    public string RemoveTip => "Remove " + Title;
    public string ForgetTip => "Forget the window spot of " + Title;
    public bool HasSpot => Item.Window != null;
}

/// <summary>
/// Makes and edits workspaces. Every change is saved at once (there is no separate Save step), so
/// pins and search always see the current state.
/// </summary>
public partial class WorkspacesWindow : Window
{
    private Workspace? _current;

    public WorkspacesWindow(string? selectId)
    {
        InitializeComponent();
        Refresh(selectId ?? WorkspaceService.All.FirstOrDefault()?.Id);
    }

    /// <summary>Selects another workspace (or adds one captured elsewhere).</summary>
    public void Select(string id) => Refresh(id);

    private void Refresh(string? selectId)
    {
        _current = selectId == null ? null : WorkspaceService.Find(selectId);
        ListPanel.Children.Clear();
        foreach (var w in WorkspaceService.All)
        {
            var b = new RadioButton { Style = (Style)FindResource("Pill"), Content = w.Name, GroupName = "Ws", IsChecked = w == _current, Margin = new Thickness(0, 0, 0, 6) };
            b.Checked += (_, _) => { if (_current != w) Refresh(w.Id); };
            ListPanel.Children.Add(b);
        }
        Editor.Visibility = _current == null ? Visibility.Collapsed : Visibility.Visible;
        NoneText.Visibility = _current == null ? Visibility.Visible : Visibility.Collapsed;
        if (_current == null) return;
        NameBox.Text = _current.Name;
        FocusBox.IsChecked = _current.Focus;
        VolumeBox.IsChecked = _current.Volume != null;
        VolumeText.Text = (_current.Volume ?? 50).ToString();
        VolumeText.IsEnabled = _current.Volume != null;
        PinButton.IsEnabled = App.Current.Menu?.IsWorkspacePinned(_current.Id) == false;
        RefreshItems();
    }

    private void RefreshItems()
    {
        if (_current == null) return;
        ItemsList.ItemsSource = _current.Items.Select(Row).ToList();
        EmptyText.Visibility = _current.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static WorkspaceItemRow Row(WorkspaceItem i)
    {
        var row = i.Kind switch
        {
            WorkspaceService.KindApp => new WorkspaceItemRow(i, AppName(i), "App · " + (i.Exe ?? i.Target)),
            WorkspaceService.KindFolder => new(i, PinLayout.FolderName(i.Target), "Folder (Files tab) · " + i.Target),
            WorkspaceService.KindFile => new(i, Path.GetFileName(i.Target), "File · " + i.Target),
            _ => new(i, PinLayout.UrlName(i.Target), "Web address · " + i.Target),
        };
        return i.Window is { } s ? row with { Detail = SpotText(s) + " · " + row.Detail } : row;
    }

    /// <summary>"Maximised on DISPLAY2" or "50% × 100% on DISPLAY1".</summary>
    private static string SpotText(WindowSpot s)
    {
        string monitor = s.Monitor.TrimStart('\\', '.');
        return s.Maximized ? $"Maximised on {monitor}" : $"{s.W:P0} × {s.H:P0} on {monitor}";
    }

    private static string AppName(WorkspaceItem i)
    {
        if (AppIndexService.Find(i.Target) is { } app) return app.Name;
        if (i.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(i.Target);
        if (i.Exe != null && File.Exists(i.Exe))
        {
            try { if (System.Diagnostics.FileVersionInfo.GetVersionInfo(i.Exe).FileDescription?.Trim() is { Length: > 0 } d) return d; }
            catch { }
        }
        if (WorkspaceService.AppIdOfTarget(i.Target) is { } id) return id.Split('!')[^1];
        return Path.GetFileNameWithoutExtension(i.Exe ?? i.Target);
    }

    private void Changed()
    {
        WorkspaceService.SaveAndNotify();
        RefreshItems();
    }

    // ---- The list ----------------------------------------------------------------------------

    private void Add(Workspace w)
    {
        ConfigService.Current.Workspaces.Add(w);
        WorkspaceService.SaveAndNotify();
        Refresh(w.Id);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void New_Click(object sender, RoutedEventArgs e) =>
        Add(new Workspace { Id = WorkspaceService.NewId(), Name = WorkspaceService.UniqueName("New workspace") });

    private void Capture_Click(object sender, RoutedEventArgs e) => Add(WorkspaceService.CaptureCurrent(WorkspaceService.UniqueName("My workspace")));

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } w) return;
        if (!ConfirmDialog.Ask(this, "DELETE WORKSPACE", $"Delete the workspace \"{w.Name}\"? Its apps, folders and files are not touched. Its pin is removed.", "Delete", destructive: true)) return;
        var c = ConfigService.Current;
        c.Workspaces.Remove(w);
        c.Pins?.RemoveAll(p => p.Kind == PinLayout.Workspace && p.Target == w.Id);
        WorkspaceService.SaveAndNotify();
        Refresh(WorkspaceService.All.FirstOrDefault()?.Id);
    }

    // ---- Name and settings -------------------------------------------------------------------

    private void SaveName()
    {
        if (_current == null) return;
        string name = NameBox.Text.Trim();
        if (name.Length == 0) { NameBox.Text = _current.Name; return; }
        if (name == _current.Name) return;
        _current.Name = name;
        WorkspaceService.SaveAndNotify();
        Refresh(_current.Id);
    }

    private void NameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveName();

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SaveName(); e.Handled = true; }
    }

    private void Focus_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _current.Focus = FocusBox.IsChecked == true;
        Changed();
    }

    private void Volume_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        VolumeText.IsEnabled = VolumeBox.IsChecked == true;
        _current.Volume = VolumeBox.IsChecked == true ? ParseVolume() : null;
        Changed();
    }

    private void VolumeText_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_current == null || VolumeBox.IsChecked != true) return;
        _current.Volume = ParseVolume();
        VolumeText.Text = _current.Volume.ToString();
        Changed();
    }

    private int ParseVolume() => int.TryParse(VolumeText.Text.Trim().TrimEnd('%'), out int v) ? Math.Clamp(v, 0, 100) : 50;

    // ---- Items -------------------------------------------------------------------------------

    private void AddItem(WorkspaceItem item)
    {
        if (_current == null) return;
        _current.Items.Add(item);
        Changed();
    }

    private void RemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || (sender as FrameworkElement)?.DataContext is not WorkspaceItemRow row) return;
        _current.Items.Remove(row.Item);
        Changed();
    }

    private void ForgetSpot_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WorkspaceItemRow row) return;
        row.Item.Window = null;
        Changed();
    }

    private void RememberSpots_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        int n = WorkspaceService.RememberSpots(_current);
        Changed();
        EasyApp.Theme.Announcer.Say(SpotsResult, n == 0
            ? "None of this workspace's windows are open (minimised ones are skipped)."
            : $"Saved {n} window spot{(n == 1 ? "" : "s")}.");
    }

    private void AddApp_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add an app",
            Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk",
            DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + @"\Programs",
        };
        if (dlg.ShowDialog(this) == true) AddItem(WorkspaceService.AppItemForPath(dlg.FileName));
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Add a folder (opens as a Files tab)" };
        if (dlg.ShowDialog(this) == true) AddItem(new WorkspaceItem { Kind = WorkspaceService.KindFolder, Target = dlg.FolderName });
    }

    private void AddFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Add a file (opens in its usual app)", DereferenceLinks = false };
        if (dlg.ShowDialog(this) == true) AddItem(new WorkspaceItem { Kind = WorkspaceService.KindFile, Target = dlg.FileName });
    }

    private void AddUrl_Click(object sender, RoutedEventArgs e)
    {
        var answer = InputDialog.Ask(this, "ADD A WEB ADDRESS", "Address (http or https)", "", "Add",
            validate: (url, _) => PinLayout.NormalizeUrl(url) == null ? "Type a web address such as github.com or https://example.org." : null);
        if (answer is { } a && PinLayout.NormalizeUrl(a.First) is { } url) AddItem(new WorkspaceItem { Kind = WorkspaceService.KindUrl, Target = url });
    }

    // ---- Actions -----------------------------------------------------------------------------

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || App.Current.Menu is not { } menu) return;
        menu.PinWorkspace(_current);
        PinButton.IsEnabled = false;
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        SaveName();
        if (_current != null) WorkspaceService.Launch(_current);
    }
}
