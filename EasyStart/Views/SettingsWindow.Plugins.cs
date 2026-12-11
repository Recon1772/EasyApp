using System.Windows;
using EasyApp.Plugins;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>Settings > Plugins: the plugin manager. Its changes apply at once and live in plugins.json, not config.json.</summary>
public partial class SettingsWindow
{
    private void OnPluginsChanged() => Dispatcher.BeginInvoke(ShowPlugins);

    private void ShowPlugins()
    {
        var rows = PluginHost.All.Select(p => new PluginRow(p)).ToList();
        PluginList.ItemsSource = rows;
        PluginsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PluginsBlocked.Text = PluginHost.BlockedReason ?? "";
        PluginsBlocked.Visibility = PluginHost.BlockedReason != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PluginToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PluginRow row) return;
        var p = row.Plugin;
        if (row.On)
        {
            PluginHost.SetEnabled(p, false);
            return;
        }
        // Every plugin from outside is confirmed the first time (and again after its files changed).
        if (!p.Bundled && PluginHost.StateOf(p).ApprovedHash.Length == 0)
            if (!ConfirmDialog.Ask(this, "TURN ON PLUGIN", WarningText(p), "Turn on", destructive: true, width: 480)) return;
        if (PluginHost.SetEnabled(p, true) is { } problem)
            ConfirmDialog.Info(this, "PLUGIN", problem);
    }

    /// <summary>What turning on an outside plugin means, in plain words.</summary>
    internal static string WarningText(PluginInfo p) =>
        $"{p.Name} {p.Manifest?.Version} by {p.Manifest?.Author} is a {(p.IsScript ? p.KindText.ToLowerInvariant() : "program")} from outside EasyStart. " +
        "It runs on this PC with your rights each time EasyStart asks it something, so it can read, change and send your files like any program you start yourself.\n\n" +
        (p.IsScript
            ? "Scripts are not checked by Windows: EasyStart runs it even though it isn't signed (PowerShell's execution policy is bypassed for it). " +
              "Open the script and read it before you turn it on. If you change the script later, EasyStart turns it off and asks again.\n\n"
            : "") +
        "EasyStart limits how long it may run and turns it off if it misbehaves, but it can't stop what the plugin does while it runs. " +
        "Only turn it on if you trust where it came from.\n\n" +
        $"{(p.IsScript ? "Script" : "Folder")}: {(p.IsScript ? p.EntryPath : p.Folder)}";

    private void PluginRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PluginRow row) return;
        if (!ConfirmDialog.Ask(this, "REMOVE PLUGIN", $"Move {row.Plugin.Name}'s folder to the Recycle Bin?\n\n{row.Plugin.Folder}", "Remove", destructive: true)) return;
        if (PluginHost.Remove(row.Plugin) is { } problem) ConfirmDialog.Info(this, "PLUGIN", problem);
    }

    private void OpenPluginsFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(PluginHost.UserFolder); } catch (Exception ex) { Log.Warn("Plugins folder: " + ex.Message); }
        ShellService.Open(PluginHost.UserFolder);
    }

    private void ReloadPlugins_Click(object sender, RoutedEventArgs e) => Task.Run(PluginHost.Reload);
}
