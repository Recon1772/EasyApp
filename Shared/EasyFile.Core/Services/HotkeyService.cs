using EasyApp.Theme;

namespace EasyFile.Services;

/// <summary>
/// EasyFile's shortcuts, all in one <see cref="ShortcutManager"/> table (<see cref="Manager"/>): the in-app keys
/// (<see cref="CommandService"/>) and Win+E for "Open EasyFile instead of File Explorer" (standalone app only).
/// Win+E goes through the shared keyboard hook (<see cref="KeyboardHook"/>): it swallows that E and opens EasyFile.
/// Explorer itself is never touched: turning this off (Settings or the tray menu) gives Win+E straight back, and File
/// Explorer stays reachable from the tray menu at all times. The hook is retried if Windows refuses it, reinstalled
/// if Windows drops it and after sleep or unlock; when it can't be installed the app shows a notice (<see cref="ShortcutManager.Problem"/>).
/// </summary>
public static class HotkeyService
{
    public static readonly ShortcutManager Manager = new("EasyFile", Log.Info, Log.Warn)
    {
        InApp = () => CommandService.AsShortcuts(),
    };

    public static event Action? Triggered;

    /// <param name="winE">True while the switch is on and this process owns the takeover (see EasyApp.Theme.ExplorerTakeover).</param>
    public static void Apply(bool winE)
    {
        var list = new List<Shortcut>();
        if (winE)
            list.Add(new Shortcut { Id = "files.wine", Name = "Win+E opens EasyFile", Gesture = "Win+E", Kind = ShortcutKind.Hook, Run = () => Triggered?.Invoke() });
        Manager.Set("wine", list);
    }

    public static void Shutdown() => Manager.Dispose();
}
