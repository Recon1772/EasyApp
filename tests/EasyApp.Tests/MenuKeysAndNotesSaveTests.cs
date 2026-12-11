using System.Windows.Input;
using EasyApp.Common;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>POLISH_EasyStart M1 (notes saved in one step, with a backup) and M3/M4 (which keys the menu's commands take).</summary>
public class MenuKeysAndNotesSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ns-atomic-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        CommandService.RemoveWhere(c => c.Id.StartsWith("test.keys.", StringComparison.Ordinal));
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void AtomicWrite_CreatesFile_ThenKeepsPreviousVersionAsBackup()
    {
        string file = Path.Combine(_dir, "notes.txt"), bak = file + ".bak";
        AtomicFile.WriteAllText(file, "first", bak);
        Assert.Equal("first", File.ReadAllText(file));
        Assert.False(File.Exists(bak)); // nothing to back up yet

        AtomicFile.WriteAllText(file, "second ✓", bak);
        Assert.Equal("second ✓", File.ReadAllText(file));
        Assert.Equal("first", File.ReadAllText(bak));
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public void AtomicWrite_Failing_LeavesOldFileWhole()
    {
        string file = Path.Combine(_dir, "notes.txt");
        AtomicFile.WriteAllText(file, "keep me");
        // The temp file can't be created (a folder is in its way): the save throws and the old notes are untouched.
        Directory.CreateDirectory(file + ".tmp");
        Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllText(file, "lost"));
        Assert.Equal("keep me", File.ReadAllText(file));
    }

    [Fact]
    public void TryHandle_KeyWhoseCommandCannotRun_IsNotSwallowed()
    {
        int runs = 0;
        CommandService.Register(new Command { Id = "test.keys.off", Title = "Off", Category = "Test", DefaultGesture = "Ctrl+Alt+F23", Execute = () => runs++, CanExecute = () => false });
        Assert.False(CommandService.TryHandle(Key.F23, ModifierKeys.Control | ModifierKeys.Alt));
        Assert.Equal(0, runs);

        CommandService.Register(new Command { Id = "test.keys.on", Title = "On", Category = "Test", DefaultGesture = "Ctrl+Alt+F23", Execute = () => runs++ });
        Assert.True(CommandService.TryHandle(Key.F23, ModifierKeys.Control | ModifierKeys.Alt)); // the one that can run gets the key
        Assert.Equal(1, runs);
    }

    [Fact]
    public void TryHandle_InTextBox_OnlyCommandsThatWorkEverywhere()
    {
        int runs = 0;
        CommandService.Register(new Command { Id = "test.keys.list", Title = "List", Category = "Test", DefaultGesture = "Ctrl+Alt+F24", Execute = () => runs++ });
        Assert.False(CommandService.TryHandle(Key.F24, ModifierKeys.Control | ModifierKeys.Alt, inTextBox: true));
        Assert.Equal(0, runs);
        Assert.True(CommandService.TryHandle(Key.F24, ModifierKeys.Control | ModifierKeys.Alt, inTextBox: false));
        Assert.Equal(1, runs);
        Assert.Contains("app.palette", CommandService.WorkWhileTyping);
        Assert.Contains("app.settings", CommandService.WorkWhileTyping);
    }
}
