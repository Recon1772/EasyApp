using System.Windows.Input;
using EasyApp.Common;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>The shared action registry: bindings, conflicts, palette order and shortcut text.</summary>
public class CommandPaletteTests
{
    private static Command C(string id, string title, string gesture = "", Func<bool>? can = null) =>
        new() { Id = id, Title = title, Category = "Test", DefaultGesture = gesture, Execute = () => { }, CanExecute = can };

    [Fact]
    public void Register_UsesUserBindingOverDefault()
    {
        var bindings = new Dictionary<string, string> { ["a"] = "Ctrl+K" };
        var r = new CommandRegistry<Command> { Bindings = () => bindings };
        r.Register(C("a", "Alpha", "Ctrl+A"));
        r.Register(C("b", "Beta", "Ctrl+B"));
        Assert.Equal("Ctrl+K", r.Get("a")!.Gesture);
        Assert.Equal("Ctrl+B", r.Get("b")!.Gesture);

        bindings.Clear();
        r.ReloadBindings();
        Assert.Equal("Ctrl+A", r.Get("a")!.Gesture);
    }

    [Fact]
    public void FindConflict_MatchesAnyAlternative_IgnoringCaseAndOrder()
    {
        var r = new CommandRegistry<Command>();
        var a = C("a", "Alpha", "F2|Shift+Ctrl+P");
        r.Register(a);
        r.Register(C("b", "Beta", "Ctrl+B"));
        Assert.Same(a, r.FindConflict("ctrl+shift+p", null, KeyGestures.Normalize));
        Assert.Null(r.FindConflict("ctrl+shift+p", a, KeyGestures.Normalize)); // itself is not a conflict
        Assert.Null(r.FindConflict("Ctrl+Q", null, KeyGestures.Normalize));
        Assert.Null(r.FindConflict("", null, KeyGestures.Normalize));
    }

    [Fact]
    public void Search_EmptyQuery_PutsRecentFirst_AndHidesCommandsThatCannotRun()
    {
        var r = new CommandRegistry<Command>();
        r.Register(C("a", "Alpha"));
        r.Register(C("b", "Beta"));
        r.Register(C("c", "Gamma"));
        r.Register(C("off", "Hidden", can: () => false));

        var list = r.Search("", new[] { "c", "b" }).Select(x => x.Id).ToList();
        Assert.Equal(new[] { "c", "b", "a" }, list);
    }

    [Fact]
    public void Search_Query_IsFuzzy()
    {
        var r = new CommandRegistry<Command>();
        r.Register(C("s", "EasyStart settings"));
        r.Register(C("p", "Command palette"));
        var list = r.Search("cmdpal", Array.Empty<string>());
        Assert.Equal("p", Assert.Single(list).Id);
    }

    [Fact]
    public void RecentCommands_MovesToFront_AndCapsLength()
    {
        var recent = new List<string>();
        for (int i = 0; i < 12; i++) RecentCommands.Touch(recent, "id" + i);
        RecentCommands.Touch(recent, "id5");
        Assert.Equal(RecentCommands.Max, recent.Count);
        Assert.Equal("id5", recent[0]);
        Assert.Equal("id11", recent[1]);
    }

    [Fact]
    public void KeyGestures_ParseFormatAndMatch()
    {
        Assert.Equal("Ctrl+Shift+P", KeyGestures.Normalize("shift+ctrl+p"));
        Assert.Equal("Ctrl+,", KeyGestures.Normalize("Ctrl+,"));
        Assert.Equal("Ctrl+=", KeyGestures.Normalize("Ctrl++"));
        Assert.True(KeyGestures.IsValid("Ctrl+K|F11"));
        Assert.True(KeyGestures.IsValid(""));
        Assert.False(KeyGestures.IsValid("Hyper+K"));
        Assert.True(KeyGestures.Matches("F2|Ctrl+Shift+P", Key.P, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.False(KeyGestures.Matches("Ctrl+Shift+P", Key.P, ModifierKeys.Control));
    }
}
