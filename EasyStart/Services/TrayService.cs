using System.Windows.Controls;
using EasyApp.Theme;

namespace EasyStart.Services;

/// <summary>Tray icon with Open / Settings / Pause hotkey / Exit.</summary>
public sealed class TrayService : IDisposable
{
    private readonly TrayIcon _icon;
    private readonly MenuItem _pause;

    public TrayService(Action open, Action settings, Action<bool> setPaused, Action exit)
    {
        // The menu picks up EasyStart's theme (light/dark, accent) from the app resources.
        var menu = new ContextMenu();
        _pause = TrayIcon.CheckItem("Pause hotkey", setPaused);
        menu.Items.Add(TrayIcon.Item("Open EasyStart", open, bold: true));
        menu.Items.Add(TrayIcon.Item("Settings", settings));
        menu.Items.Add(_pause);
        menu.Items.Add(new Separator());
        menu.Items.Add(TrayIcon.Item("Exit", exit));
        _icon = new TrayIcon("EasyStart", new Uri("pack://application:,,,/Assets/EasyStart.ico"), open, menu);
    }

    public void SetPaused(bool paused) => _pause.IsChecked = paused;

    public void Notify(string title, string text) => _icon.ShowBalloon(title, text);

    public void Dispose() => _icon.Dispose();
}
