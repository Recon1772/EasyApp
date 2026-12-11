using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using EasyStart.Services;
using PreviewHandlerHost = EasyFile.Interop.PreviewHandlerHost;
using Xunit;
using Box = EasyStart.Services.StartButtonHook.Box;
using Decision = EasyStart.Services.StartButtonHook.Decision;

namespace EasyApp.Tests;

/// <summary>v3.1.0: the six known issues listed for the public release.</summary>
public class PublicBugFixTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EasyApp.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }

    private static string FilesCommands() => RepoFile("Shared", "EasyFile.Core", "Views", "MainWindow.Commands.cs");

    /// <summary>The scope letter (G/W/L) a command is registered with, and its default gesture.</summary>
    private static (string Gesture, string Scope) Registration(string source, string id)
    {
        var m = Regex.Match(source, $"Reg\\(\"{Regex.Escape(id)}\", \"[^\"]*\", \"[^\"]*\", \"([^\"]*)\", ([GWL]),");
        Assert.True(m.Success, "not registered: " + id);
        return (m.Groups[1].Value, m.Groups[2].Value);
    }

    // ---- EasyFile keys -------------------------------------------------------------------------

    [Theory]
    [InlineData("view.properties", "Alt+Enter")]
    [InlineData("terminal.follow", "Ctrl+Shift+F")]
    public void Keys_that_must_not_fire_while_typing_are_window_scope(string id, string gesture) =>
        Assert.Equal((gesture, "W"), Registration(FilesCommands(), id));

    [Theory]
    [InlineData("select.pattern", "Ctrl+Alt+A|Add")]
    [InlineData("select.deselectPattern", "Ctrl+Alt+D|Subtract")]
    public void Numpad_pattern_keys_only_fire_in_a_file_list(string id, string gesture) =>
        Assert.Equal((gesture, "L"), Registration(FilesCommands(), id));

    [Fact]
    public void Tab_goes_to_the_right_pane_only_from_the_left_one()
    {
        string src = FilesCommands();
        Assert.Equal(("Tab", "L"), Registration(src, "pane.tabRight"));
        Assert.Contains("!Vm.SinglePane && Vm.Active == Vm.Left", src); // right list / one pane: Tab moves focus on
        Assert.Equal(("", "L"), Registration(src, "pane.switch"));     // still in the palette, no key
    }

    // ---- Start button hook --------------------------------------------------------------------------

    private static readonly Box[] Buttons = [new(0, 1704, 110, 1797), new(3000, 1340, 3060, 1400)];

    [Fact]
    public void Left_click_on_a_start_button_opens_and_its_up_is_swallowed()
    {
        bool up = false;
        Assert.Equal(Decision.Open, StartButtonHook.Decide(StartButtonHook.WM_LBUTTONDOWN, 50, 1750, false, Buttons, ref up));
        Assert.Equal(Decision.Swallow, StartButtonHook.Decide(StartButtonHook.WM_LBUTTONUP, 400, 900, false, Buttons, ref up));
        Assert.Equal(Decision.Pass, StartButtonHook.Decide(StartButtonHook.WM_LBUTTONUP, 50, 1750, false, Buttons, ref up));
        Assert.Equal(Decision.Open, StartButtonHook.Decide(StartButtonHook.WM_LBUTTONDOWN, 3001, 1399, false, Buttons, ref up)); // second taskbar
    }

    [Theory]
    [InlineData(0x0201, 200, 1750, false)] // left click beside the button
    [InlineData(0x0201, 110, 1750, false)] // right edge is outside
    [InlineData(0x0204, 50, 1750, false)]  // right button down (Win+X menu)
    [InlineData(0x0205, 50, 1750, false)]  // right button up
    [InlineData(0x0200, 50, 1750, false)]  // mouse move
    [InlineData(0x0201, 50, 1750, true)]   // synthetic click (automation tools)
    public void Everything_else_passes(int message, int x, int y, bool injected)
    {
        bool up = false;
        Assert.Equal(Decision.Pass, StartButtonHook.Decide(message, x, y, injected, Buttons, ref up));
        Assert.False(up);
    }

    [Fact]
    public void Start_button_setting_is_on_by_default_and_in_settings()
    {
        Assert.True(new AppConfig().StartButtonTakeover);
        string xaml = RepoFile("EasyStart", "Views", "SettingsWindow.xaml");
        Assert.Contains("{Binding StartButtonTakeover}", xaml);
        Assert.Contains("Over an admin window, Windows keeps the Win key.", xaml);
    }

    // ---- text expansion stays out of clipboard history (L5) -------------------------------------------

    [Fact]
    public void Expanded_snippet_is_marked_private()
    {
        var data = ClipboardService.PrivateText("long snippet\nline two");
        Assert.True(ClipboardService.IsPrivate(data));
        Assert.Equal("long snippet\nline two", data.GetText());
        var history = (MemoryStream)data.GetData("CanIncludeInClipboardHistory")!;
        Assert.Equal(0, BitConverter.ToInt32(history.ToArray(), 0));
        Assert.False(ClipboardService.IsPrivate(new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, "plain")));
        string src = RepoFile("EasyStart", "Services", "TextExpansionService.cs");
        Assert.Contains("keepOutOfHistory: true);", src);
        Assert.Contains("Copy(old, keepOutOfHistory: true)", src);
    }

    // ---- preview handlers out of process ------------------------------------------------------------

    [Fact]
    public void Preview_handler_runs_outside_this_process()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nf-tests", "preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string pdf = Path.Combine(dir, "a.pdf");
        File.WriteAllText(pdf, "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[]/Count 0>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");
        var clsid = PreviewHandlerHost.FindHandler(pdf);
        if (clsid == null) return; // no PDF previewer on this machine: nothing to check
        string? dll = Registry.ClassesRoot.OpenSubKey($@"CLSID\{{{clsid}}}\InprocServer32")?.GetValue(null) as string;

        bool loaded = false;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var host = new PreviewHandlerHost();
                loaded = host.Load(pdf);
                host.Unload();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(30_000), "Load did not return");
        Assert.Null(error);
        Assert.True(loaded, "the PDF handler did not start in prevhost.exe");
        if (dll != null)
        {
            string name = Path.GetFileName(Environment.ExpandEnvironmentVariables(dll));
            Assert.DoesNotContain(Process.GetCurrentProcess().Modules.Cast<ProcessModule>(),
                m => string.Equals(m.ModuleName, name, StringComparison.OrdinalIgnoreCase));
        }
        Directory.Delete(dir, true);
    }
}
