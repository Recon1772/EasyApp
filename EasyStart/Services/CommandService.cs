using System.Windows.Input;
using EasyApp.Common;
using EasyApp.Theme;

namespace EasyStart.Services;

/// <summary>
/// EasyStart's action registry: the command palette (Ctrl+Shift+P), the in-menu shortcuts and
/// Settings > Keyboard all read from it. New features add their actions with <see cref="Register"/>.
/// Custom shortcuts live in config.json ("keyBindings").
/// </summary>
public static class CommandService
{
    private static readonly CommandRegistry<Command> Registry = new()
    {
        OnError = (c, ex) => Log.Error($"Command {c.Id} failed", ex),
        Bindings = () => ConfigService.Current.KeyBindings,
    };

    public static IReadOnlyList<Command> All => Registry.All;

    public static void Register(Command c) => Registry.Register(c);

    public static Command? Get(string id) => Registry.Get(id);

    public static void RemoveWhere(Func<Command, bool> match) => Registry.RemoveWhere(match);

    public static void Run(string id) => Registry.Run(id);

    /// <summary>Runs a command picked in the palette and remembers it as recently used.</summary>
    public static void RunFromPalette(Command c)
    {
        RecentCommands.Touch(ConfigService.Current.RecentCommands, c.Id);
        ConfigService.Save();
        Registry.Run(c);
    }

    public static List<Command> Search(string query) => Registry.Search(query, ConfigService.Current.RecentCommands);

    public static void ReloadBindings() => Registry.ReloadBindings();

    /// <summary>
    /// The search box always has focus in the menu, so a shortcut must use Ctrl, Alt or Win, or be an
    /// F-key; a plain letter would stop you typing it.
    /// </summary>
    public static bool IsAllowed(string gesture) =>
        gesture.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(g =>
            KeyGestures.TryParse(g, out var key, out var mods) &&
            ((mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0 || key is >= Key.F1 and <= Key.F24));

    /// <summary>Commands whose keys also work while typing in a text box other than the search box (e.g. Notes).</summary>
    public static readonly IReadOnlySet<string> WorkWhileTyping = new HashSet<string> { "app.palette", "app.settings" };

    /// <summary>The commands as rows of the shortcut table (<see cref="HotkeyService.Manager"/>); Tag is the command.</summary>
    public static IEnumerable<Shortcut> AsShortcuts() => Registry.All.Where(c => c.Gesture.Length > 0).Select(c => new Shortcut
    {
        Id = c.Id, Name = c.Title, Gesture = c.Gesture, Kind = ShortcutKind.InApp, Run = () => Registry.Run(c), CanRun = () => c.CanRun, Tag = c,
    });

    /// <summary>
    /// Runs the command bound to this key press. Returns true only if one ran; a key whose command can't run now
    /// returns false, so the key goes on to the text box or Windows. <paramref name="inTextBox"/>: only
    /// <see cref="WorkWhileTyping"/> commands match.
    /// </summary>
    public static bool TryHandle(Key key, ModifierKeys mods, bool inTextBox = false)
    {
        if ((mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0 && key is not (>= Key.F1 and <= Key.F24)) return false;
        return HotkeyService.Manager.HandleKey(key, mods, s => !inTextBox || WorkWhileTyping.Contains(s.Id));
    }
}
