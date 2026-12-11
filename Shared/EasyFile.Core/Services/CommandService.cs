using System.Windows.Input;
using EasyApp.Common;
using EasyApp.Theme;

namespace EasyFile.Services;

/// <summary>Where a shortcut may fire.</summary>
public enum CommandScope
{
    /// <summary>Anywhere in the main window, even while typing in a text box.</summary>
    Global,
    /// <summary>Anywhere except text inputs.</summary>
    Window,
    /// <summary>Only while a file list has keyboard focus.</summary>
    List,
}

/// <summary>A file-manager command: the shared <see cref="Command"/> plus where its shortcut may fire.</summary>
public sealed class AppCommand : Command
{
    public CommandScope Scope { get; init; } = CommandScope.Window;
    public string Search => $"{Category}: {Title}";
}

public static class CommandService
{
    private static readonly CommandRegistry<AppCommand> Registry = new()
    {
        OnError = (c, ex) =>
        {
            Log.Error($"Command {c.Id} failed", ex);
            FilesHost.MainWin?.Vm.Toast(Core.ErrorText.Friendly(ex), error: true);
        },
        Bindings = () => ConfigService.Current.KeyBindings,
    };

    public static IReadOnlyList<AppCommand> All => Registry.All;

    public static void Register(AppCommand c) => Registry.Register(c);

    public static AppCommand? Get(string id) => Registry.Get(id);

    /// <summary>Removes the commands that match (plugin actions, rebuilt when plugins change).</summary>
    public static void Remove(Func<AppCommand, bool> match) => Registry.RemoveWhere(match);

    /// <summary>Drops all commands (they reference the main window) when a hosted file manager closes.</summary>
    public static void Clear() => Registry.Clear();

    public static void Run(string id) => Registry.Run(id);

    public static void Safe(AppCommand c) => Registry.Run(c);

    /// <summary>Runs a command picked in the palette and remembers it as recently used.</summary>
    public static void RunFromPalette(AppCommand c)
    {
        RecentCommands.Touch(ConfigService.Current.RecentCommands, c.Id);
        ConfigService.Save();
        Safe(c);
    }

    public static List<AppCommand> Search(string query) => Registry.Search(query, ConfigService.Current.RecentCommands);

    public static AppCommand? FindConflict(string gesture, AppCommand? except) => Registry.FindConflict(gesture, except, Normalize);

    public static void ReloadBindings() => Registry.ReloadBindings();

    /// <summary>The commands as rows of the shortcut table (<see cref="HotkeyService.Manager"/>); Tag is the command.</summary>
    public static IEnumerable<Shortcut> AsShortcuts() => Registry.All.Where(c => c.Gesture.Length > 0).Select(c => new Shortcut
    {
        Id = c.Id, Name = c.Title, Gesture = c.Gesture, Kind = ShortcutKind.InApp, Run = () => Safe(c), CanRun = () => c.CanRun, Tag = c,
    });

    /// <summary>
    /// Runs the first command bound to this key that may fire where focus is (its scope) and can run now.
    /// False = no such command: the key goes on to the focused control.
    /// </summary>
    public static bool TryHandle(Key key, ModifierKeys mods, bool inText, bool inList) =>
        HotkeyService.Manager.HandleKey(key, mods, s => s.Tag is AppCommand c &&
            !(c.Scope == CommandScope.Window && inText) && !(c.Scope == CommandScope.List && !inList));

    public static bool TryParse(string text, out Key key, out ModifierKeys mods) => KeyGestures.TryParse(text, out key, out mods);

    public static string Format(Key key, ModifierKeys mods) => KeyGestures.Format(key, mods);

    public static string Normalize(string gesture) => KeyGestures.Normalize(gesture);
}
