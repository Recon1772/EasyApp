using EasyApp.Plugins;
using EasyStart.Search;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>Outside plugins in the menu: their search parts, palette actions and widgets (see PLUGINS.md).</summary>
public partial class MainWindow
{
    private const string PluginCommandPrefix = "plugin.";

    /// <summary>Re-reads which plugins are on. Called at startup (after the plugin folders are read) and whenever one is turned on or off.</summary>
    public void ApplyPlugins()
    {
        var enabled = PluginHost.EnabledFor(PluginApps.Start);
        SearchPlugins.SetExternal(enabled.Where(p => p.Search != null).Select(p => new ExternalSearchPlugin(p)));

        CommandService.RemoveWhere(c => c.Id.StartsWith(PluginCommandPrefix, StringComparison.Ordinal));
        foreach (var p in enabled)
            foreach (var a in p.ActionsFor(PluginApps.Start))
            {
                var (plugin, id) = (p, a.Id);
                Reg($"{PluginCommandPrefix}{p.Id}.{a.Id}", a.Title, "Plugins", "", () => RunPluginAction(plugin, id), keywords: "plugin " + p.Name);
            }

        _vm.Widgets.Apply();
        if (_vm.IsSearch) _vm.RefreshSearch();
    }

    /// <summary>Runs a plugin action on a worker; shows its message and does what the reply asks (copy or open only).</summary>
    private async void RunPluginAction(PluginInfo p, string actionId)
    {
        try
        {
            var reply = await Task.Run(() => PluginHost.ActionAsync(p, PluginApps.Start, actionId, null, CancellationToken.None));
            if (reply == null)
            {
                App.Current.Notify(p.Name.ToUpperInvariant(), PluginHost.IsEnabled(p)
                    ? "The plugin action didn't finish. Details are in the log."
                    : "The plugin is off. Turn it on in Settings > Plugins.");
                return;
            }
            if (reply.Verb != PluginVerb.None) PluginVerbs.Run(p, reply.Verb, reply.Value);
            if (reply.Message != null) App.Current.Notify(p.Name.ToUpperInvariant(), reply.Message);
        }
        catch (Exception ex) { Log.Error($"Plugin action {p.Id}.{actionId}", ex); }
    }
}
