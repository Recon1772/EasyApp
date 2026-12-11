using System.Windows.Controls;
using EasyApp.Theme;

namespace EasyFile.Services;

/// <summary>Tray icon: Open, File Explorer (always reachable), "instead of File Explorer" toggle, Settings, Exit.</summary>
public sealed class TrayService : IDisposable
{
    private readonly TrayIcon _icon;
    private readonly MenuItem _winE;

    public TrayService(Action open, Action explorer, Action<bool> toggleWinE, Action settings, Action exit)
    {
        // Standalone EasyFile puts its styles app-wide, so this menu is themed like the app.
        var menu = new ContextMenu();
        _winE = TrayIcon.CheckItem("Open EasyFile instead of File Explorer", toggleWinE);
        menu.Items.Add(TrayIcon.Item("Open EasyFile", open, bold: true));
        menu.Items.Add(TrayIcon.Item("Open File Explorer", explorer));
        menu.Items.Add(_winE);
        menu.Items.Add(TrayIcon.Item("Settings", settings));
        menu.Items.Add(new Separator());
        menu.Items.Add(TrayIcon.Item("Exit", exit));
        _icon = new TrayIcon("EasyFile", new Uri("pack://application:,,,/EasyFile.Core;component/Assets/EasyFile.ico"), open, menu);
    }

    public void SetWinE(bool on) => _winE.IsChecked = on;

    /// <summary>A tray balloon (e.g. a shortcut that doesn't work).</summary>
    public void Notify(string title, string text) => _icon.ShowBalloon(title, text);

    public void Dispose() => _icon.Dispose();
}
