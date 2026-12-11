using System.Diagnostics;
using System.Windows;
using EasyFile.Services;
using EasyApp.Plugins;

namespace EasyFile.Views;

/// <summary>
/// Outside plugins' Files actions in the palette (they get the selected paths). Plugins are turned on and off in
/// EasyStart's Settings > Plugins; here each one's actions can also be hidden in Files only (config pluginActionsOff).
/// </summary>
public partial class MainWindow
{
    private const string PluginPrefix = "plugin.", PluginTogglePrefix = "plugins.files.";

    private void OnPluginsChanged() => Dispatcher.BeginInvoke(RegisterPluginCommands);

    private void RegisterPluginCommands()
    {
        CommandService.Remove(c => c.Id.StartsWith(PluginPrefix, StringComparison.Ordinal) || c.Id.StartsWith(PluginTogglePrefix, StringComparison.Ordinal));
        var off = ConfigService.Current.PluginActionsOff;
        foreach (var p in PluginHost.EnabledFor(PluginApps.Files))
        {
            var actions = p.ActionsFor(PluginApps.Files).ToList();
            if (actions.Count == 0) continue;
            var plugin = p;
            bool hidden = off.Contains(p.Id);
            Reg(PluginTogglePrefix + p.Id, $"Plugins: {(hidden ? "show" : "hide")} {p.Name} actions in Files", "Plugins", "", CommandScope.Window, () =>
            {
                if (!ConfigService.Current.PluginActionsOff.Remove(plugin.Id)) ConfigService.Current.PluginActionsOff.Add(plugin.Id);
                ConfigService.Save();
                RegisterPluginCommands();
            });
            if (hidden) continue;
            foreach (var a in actions)
            {
                string id = a.Id;
                Reg($"{PluginPrefix}{p.Id}.{a.Id}", a.Title, "Plugins", "", CommandScope.Window, () => RunPluginAction(plugin, id));
            }
        }
    }

    /// <summary>Runs on a worker with the selected local paths; shows the message and does what the reply asks (copy or open only).</summary>
    private async void RunPluginAction(PluginInfo p, string actionId)
    {
        var paths = Vm.Active.Targets.Select(t => t.FullPath).Where(Path.IsPathFullyQualified).ToList();
        try
        {
            var reply = await Task.Run(() => PluginHost.ActionAsync(p, PluginApps.Files, actionId, paths, CancellationToken.None));
            if (reply == null)
            {
                Vm.Toast($"{p.Name}: the action didn't finish. Details are in the log.", error: true);
                return;
            }
            switch (reply.Verb)
            {
                case PluginVerb.Copy:
                    Clipboard.SetText(reply.Value);
                    break;
                case PluginVerb.Open when PluginProtocol.IsSafeOpenTarget(reply.Value):
                    if (reply.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        Process.Start(new ProcessStartInfo(reply.Value) { UseShellExecute = true });
                    else
                        Vm.OpenPathInNewTab(reply.Value); // a folder opens as a tab, a file is selected in its folder
                    break;
            }
            if (reply.Message != null) Vm.Toast($"{p.Name}: {reply.Message}");
        }
        catch (Exception ex)
        {
            Log.Error($"Plugin action {p.Id}.{actionId}", ex);
            Vm.Toast($"{p.Name}: {ex.Message}", error: true);
        }
    }
}
