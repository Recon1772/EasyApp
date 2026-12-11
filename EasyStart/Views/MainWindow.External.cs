using System.Windows.Threading;
using EasyApp.Common;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>
/// Requests from the command line and easystart:// links. Only registered actions and saved workspaces can be
/// started this way; actions that clear or reset data without asking are refused, and actions that delete
/// anything keep their own confirmation. A link asks every time before it acts (the command line doesn't).
/// </summary>
public partial class MainWindow
{
    /// <summary>Why this action can't be started from outside, or null.</summary>
    public static string? ExternalProblem(Command? c, Func<string, Command?> get)
    {
        if (c == null) return "There is no action with that id.";
        if (c.Destructive) return $"\"{c.Title}\" clears or resets data without asking, so it only runs from inside EasyStart.";
        if (c.Id.StartsWith(MacroService.CommandPrefix, StringComparison.Ordinal)
            && ConfigService.Current.Macros.FirstOrDefault(m => MacroService.CommandId(m) == c.Id) is { } macro
            && macro.Steps.Select(s => get(s.Command)).FirstOrDefault(s => s?.Destructive == true) is { } step)
            return $"The macro runs \"{step.Title}\", which clears or resets data without asking, so it only runs from inside EasyStart.";
        return null;
    }

    /// <summary>
    /// Why a link may not open the menu with this search, or null. A link must not type a query whose top result
    /// runs something on one Enter: a command-runner or workspace prefix, or the "kill"/"end" words.
    /// </summary>
    public static string? LinkSearchProblem(string value, IEnumerable<string?> runPrefixes)
    {
        value = value.Trim();
        if (runPrefixes.FirstOrDefault(p => !string.IsNullOrEmpty(p) && value.StartsWith(p, StringComparison.Ordinal)) is { } prefix)
            return $"it starts with \"{prefix}\", which runs a command or opens a workspace";
        if (Search.ProcessSearch.ParseQuery(value) != null)
            return "it starts with \"kill\" or \"end\", which ends running apps";
        return null;
    }

    /// <summary>The prefixes in use for the search plugins that start something on Enter.</summary>
    private static IEnumerable<string?> RunPrefixes() =>
        new[] { "commands", Search.WorkspacesPlugin.PluginId }
            .Select(Search.SearchPlugins.Get).Where(p => p != null).Select(p => Search.SearchPlugins.PrefixOf(p!));

    public void HandleExternal(ExternalRequest r)
    {
        Log.Info($"External request: {r.Kind} {r.Value}{(r.FromLink ? " (link)" : "")}");
        const string title = "EASYSTART";
        switch (r.Kind)
        {
            case ExternalKind.Search:
                if (r.FromLink && LinkSearchProblem(r.Value, RunPrefixes()) is { } why)
                {
                    ConfirmDialog.Info(null, title, $"A link can't open this search because {why}. Type it yourself if you meant it.");
                    return;
                }
                ShowMenu();
                Dispatcher.BeginInvoke(() => SetQuery(r.Value), DispatcherPriority.ApplicationIdle);
                break;

            case ExternalKind.Action:
                var c = CommandService.Get(r.Value);
                if (ExternalProblem(c, CommandService.Get) is { } problem)
                {
                    ConfirmDialog.Info(null, title, $"Can't run \"{r.Value}\": {problem}");
                    return;
                }
                if (!c!.CanRun) { ConfirmDialog.Info(null, title, $"\"{c.Title}\" can't run right now."); return; }
                if (r.FromLink && !ConfirmDialog.Ask(null, "OPEN LINK", $"A link wants to run the action \"{c.Title}\" ({c.Id}).\n\nRun it?", "Run", destructive: false)) return;
                // Like the palette: the menu is open while it runs, so the action's own dialogs and views have their window.
                ShowMenu();
                Dispatcher.BeginInvoke(() => CommandService.Run(c.Id), DispatcherPriority.ApplicationIdle);
                break;

            case ExternalKind.Workspace:
                var w = ConfigService.Current.Workspaces.FirstOrDefault(x => x.Name.Equals(r.Value, StringComparison.CurrentCultureIgnoreCase));
                if (w == null) { ConfirmDialog.Info(null, title, $"There is no workspace called \"{r.Value}\"."); return; }
                if (r.FromLink && !ConfirmDialog.Ask(null, "OPEN LINK", $"A link wants to open the workspace \"{w.Name}\" ({w.Items.Count} item{(w.Items.Count == 1 ? "" : "s")}).\n\nOpen it?", "Open", destructive: false)) return;
                LaunchWorkspace(w);
                break;
        }
    }
}
