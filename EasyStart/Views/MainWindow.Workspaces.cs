using EasyStart.Search;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>Workspaces: palette commands, launching and the editor window.</summary>
public partial class MainWindow
{
    private WorkspacesWindow? _workspaces;

    private void RegisterWorkspaceCommands()
    {
        WorkspacesPlugin.Launcher = LaunchWorkspace;
        WorkspaceService.Changed += () => { _vm.RebuildPins(); RegisterWorkspaceOpenCommands(); };
        RegisterWorkspaceOpenCommands();

        Reg("workspace.launch", "Launch workspace…", "Workspaces", "", ShowWorkspaceSearch,
            () => SearchPlugins.Get(WorkspacesPlugin.PluginId) is { } p && SearchPlugins.IsEnabled(p), "open apps set project");
        Reg("workspace.saveCurrent", "Save current windows as workspace", "Workspaces", "", SaveCurrentAsWorkspace,
            keywords: "capture snapshot open apps windows");
        Reg("workspace.edit", "Edit workspaces", "Workspaces", "", () => OpenWorkspaces(null), keywords: "manage new delete rename");

        // Snap layouts. The global Win+Ctrl+Alt+1…9 keys are separate (RegisterHotKey); these palette
        // commands act on the window behind the menu once it has closed.
        WindowLayoutService.IsExcluded = h => h == _hwnd;
        WindowLayoutService.ApplyHotkeys();
        Reg("layout.editor", "Edit snap layouts", "Layouts", "", OpenLayouts, keywords: "zones windows tile split columns fancy");
        for (int i = 0; i < 9; i++)
        {
            int zone = i;
            Reg("layout.snap" + (i + 1), $"Snap window to zone {i + 1}", "Layouts", "", () => SnapAfterHide(zone),
                () => WindowLayoutService.Active is { } l && zone < WindowLayoutService.Zones(l).Count, "layout tile move window");
        }
    }

    /// <summary>One "Open workspace: name" command per workspace, so macros and shortcuts can open a given one.</summary>
    private void RegisterWorkspaceOpenCommands()
    {
        const string prefix = "workspace.open.";
        CommandService.RemoveWhere(c => c.Id.StartsWith(prefix, StringComparison.Ordinal));
        foreach (var w in ConfigService.Current.Workspaces)
        {
            string id = w.Id;
            Reg(prefix + id, "Open workspace: " + w.Name, "Workspaces", "", () =>
            {
                if (ConfigService.Current.Workspaces.FirstOrDefault(x => x.Id == id) is { } ws) LaunchWorkspace(ws);
            }, keywords: "launch apps set project");
        }
    }

    private LayoutsWindow? _layouts;

    private void OpenLayouts()
    {
        if (_layouts == null)
        {
            _layouts = new LayoutsWindow();
            _layouts.Closed += (_, _) => _layouts = null;
            _layouts.Show();
        }
        _layouts.Activate();
        HideMenu(animate: false);
    }

    /// <summary>Closes the menu, then snaps the window that comes back to the front.</summary>
    private void SnapAfterHide(int zone)
    {
        HideMenu(animate: false);
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) => { t.Stop(); WindowLayoutService.SnapForeground(zone); };
        t.Start();
    }

    public bool IsWorkspacePinned(string id) => _vm.IsWorkspacePinned(id);

    public void PinWorkspace(Workspace w) => _vm.PinWorkspace(w);

    /// <summary>Starts everything in the workspace (while the menu still owns the foreground), then closes the menu.</summary>
    private void LaunchWorkspace(Workspace w)
    {
        WorkspaceService.Launch(w);
        HideMenu();
    }

    /// <summary>Lists the workspaces by typing the workspaces prefix into the search box.</summary>
    private void ShowWorkspaceSearch()
    {
        if (SearchPlugins.Get(WorkspacesPlugin.PluginId) is not { } p || SearchPlugins.PrefixOf(p) is not { Length: > 0 } prefix) return;
        _vm.Mode = ViewMode.Home;
        SetQuery(prefix);
        SearchBox.Focus();
    }

    /// <summary>Opens the workspace editor (showing <paramref name="selectId"/> if given) and closes the menu.</summary>
    private void OpenWorkspaces(string? selectId)
    {
        if (_workspaces == null)
        {
            _workspaces = new WorkspacesWindow(selectId);
            _workspaces.Closed += (_, _) => _workspaces = null;
            _workspaces.Show();
        }
        else if (selectId != null) _workspaces.Select(selectId);
        _workspaces.Activate();
        HideMenu(animate: false);
    }

    /// <summary>Captures what is open now (before the editor itself opens) as a new workspace, then shows it for editing.</summary>
    private void SaveCurrentAsWorkspace()
    {
        var ws = WorkspaceService.CaptureCurrent(WorkspaceService.UniqueName("My workspace"));
        ConfigService.Current.Workspaces.Add(ws);
        WorkspaceService.SaveAndNotify();
        OpenWorkspaces(ws.Id);
    }
}
