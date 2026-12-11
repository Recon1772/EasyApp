using System.Windows.Input;
using EasyFile.Services;
using EasyFile.ViewModels;
using Xunit;

namespace EasyApp.Tests;

/// <summary>Ctrl+wheel view steps, Paste shortcut, Ctrl+N, and which keys fire where (focus traps).</summary>
public class NewWindowAndShortcutTests
{
    [Theory]
    [InlineData("details", 1, "list")]
    [InlineData("list", 1, "grid")]
    [InlineData("grid", 1, "grid")]      // stops at the end
    [InlineData("grid", -1, "list")]
    [InlineData("details", -1, "details")]
    [InlineData("nonsense", 1, "details")] // unknown view: start of the order
    public void StepView_moves_one_view_and_stops_at_the_ends(string from, int step, string expected) =>
        Assert.Equal(expected, TabViewModel.StepView(from, step));

    [Fact]
    public void ShortcutPathFor_never_reuses_a_name()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nf-tests", "shortcut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "report.txt");
            string first = MainViewModel.ShortcutPathFor(dir, target);
            Assert.Equal("report.txt - Shortcut.lnk", Path.GetFileName(first));
            File.WriteAllText(first, "");
            Assert.Equal("report.txt - Shortcut (2).lnk", Path.GetFileName(MainViewModel.ShortcutPathFor(dir, target)));
            Assert.Equal("C - Shortcut.lnk", Path.GetFileName(MainViewModel.ShortcutPathFor(dir, @"C:\")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WriteShortcut_makes_a_link_that_points_at_the_target()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nf-tests", "shortcut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "a.txt");
            File.WriteAllText(target, "x");
            string lnk = Path.Combine(dir, "a.txt - Shortcut.lnk");
            MainViewModel.WriteShortcut(lnk, target);
            Assert.True(File.Exists(lnk));
            dynamic wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = wsh.CreateShortcut(lnk);
            Assert.Equal(target, (string)link.TargetPath);
            Assert.True(File.Exists(target)); // the original is untouched
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void New_window_switch_is_not_taken_for_a_path()
    {
        var paths = FilesCommandLine.Paths(new[] { FilesCommandLine.NewWindowSwitch, @"C:\Users" }, out _);
        Assert.Equal(new[] { @"C:\Users" }, paths);
    }

    [Fact]
    public void Scopes_decide_where_a_key_fires()
    {
        int global = 0, window = 0, list = 0;
        CommandService.Register(new AppCommand { Id = "test.scope.global", Title = "G", Category = "Test", DefaultGesture = "Ctrl+Alt+F20", Scope = CommandScope.Global, Execute = () => global++ });
        CommandService.Register(new AppCommand { Id = "test.scope.window", Title = "W", Category = "Test", DefaultGesture = "Ctrl+Alt+F21", Scope = CommandScope.Window, Execute = () => window++ });
        CommandService.Register(new AppCommand { Id = "test.scope.list", Title = "L", Category = "Test", DefaultGesture = "Ctrl+Alt+F22", Scope = CommandScope.List, Execute = () => list++ });
        var ca = ModifierKeys.Control | ModifierKeys.Alt;
        // Typing in the filter or path box: Global keys (Ctrl+T, Ctrl+W) still fire, Window and List keys leave the key to the box.
        Assert.True(CommandService.TryHandle(Key.F20, ca, inText: true, inList: false));
        Assert.False(CommandService.TryHandle(Key.F21, ca, inText: true, inList: false));
        Assert.False(CommandService.TryHandle(Key.F22, ca, inText: false, inList: false));
        Assert.True(CommandService.TryHandle(Key.F21, ca, inText: false, inList: false));
        Assert.True(CommandService.TryHandle(Key.F22, ca, inText: false, inList: true));
        Assert.Equal((1, 1, 1), (global, window, list));
    }
}
