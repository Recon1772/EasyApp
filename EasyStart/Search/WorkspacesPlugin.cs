using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>Finds saved workspaces by name; picking one launches it.</summary>
public sealed class WorkspacesPlugin : ISearchPlugin
{
    public const string PluginId = "workspaces";

    /// <summary>Set by the main window: launches a workspace and closes the menu.</summary>
    public static Action<Workspace>? Launcher { get; set; }

    public string Id => PluginId;
    public string Name => "Workspaces";
    public string Description => "Launches a saved set of apps, folders, files and web addresses.";
    public string? DefaultPrefix => "%";
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => false;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        var all = WorkspaceService.All;
        if (prefixed && all.Count == 0)
        {
            yield return new SearchHit(PluginResult.MakeNotice("No workspaces yet: use \"Save current windows as workspace\" in the palette"), 1);
            yield break;
        }
        for (int i = 0; i < all.Count; i++)
        {
            var w = all[i];
            int score = text.Length == 0 ? (prefixed ? 900 - i : 0) : SearchRanker.Score(w.Name, "workspace", text);
            if (score <= 0) continue;
            yield return new SearchHit(new PluginResult
            {
                Name = w.Name,
                Keywords = "workspace",
                KindText = $"Workspace · {w.Items.Count} item{(w.Items.Count == 1 ? "" : "s")}",
                GlyphCode = "", // view all
                ResultGroup = SearchGroup.Workspaces,
                Execute = () => { Launcher?.Invoke(w); return false; }, // the launcher closes the menu itself
            }, score);
        }
    }
}
