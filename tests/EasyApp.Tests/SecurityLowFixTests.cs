using System.Text;
using EasyApp.Common;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyApp.Plugins;
using EasyStart.Search;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>POLISH_Security.md Low #7-#18 (plugins, link switches, search paths, junctions, extraction, history, logs).</summary>
[Collection("Plugins")]
public class SecurityLowPluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EasyAppPluginTests", Guid.NewGuid().ToString("N"));

    public SecurityLowPluginTests()
    {
        Directory.CreateDirectory(_root);
        PluginHost.DataRoot = Path.Combine(_root, "data");
        PluginHost.BundledFolder = Path.Combine(_root, "bundled");
        PluginHost.TrustBundled = _ => true;
        PluginHost.ExtraBlock = null;
        PluginHost.IsElevated = false;
        PluginHost.ResetForTests();
    }

    public void Dispose()
    {
        PluginHost.TrustBundled = PluginHost.IsProtectedFolder;
        PluginHost.RecheckAfter = TimeSpan.FromMinutes(5);
        PluginHost.ResetForTests();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static string Manifest(string id) => $$"""
        { "id": "{{id}}", "name": "{{id}}", "version": "1", "author": "T", "apiVersion": 1,
          "run": { "type": "exe", "entry": "p.exe" }, "provides": { "search": { "prefix": "~" } } }
        """;

    private string MakePlugin(string root, string id)
    {
        string dir = Path.Combine(root, id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), Manifest(id));
        File.WriteAllText(Path.Combine(dir, "p.exe"), "not really an exe");
        return dir;
    }

    [Fact]
    public void Bundled_folder_outside_Program_Files_is_not_trusted() // #7
    {
        Assert.False(PluginHost.IsProtectedFolder(_root));
        Assert.True(PluginHost.IsProtectedFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EasyStart", "plugins")));
        PluginHost.TrustBundled = PluginHost.IsProtectedFolder;
        MakePlugin(PluginHost.BundledFolder, "shipped");
        PluginHost.Reload();
        var p = PluginHost.Get("shipped")!;
        Assert.False(p.Bundled);
        Assert.False(PluginHost.IsSwitchedOn(p)); // off until approved, like any plugin the user added
    }

    [Fact]
    public void A_new_pycache_file_turns_an_approved_plugin_off() // #8
    {
        string dir = MakePlugin(PluginHost.UserFolder, "mine");
        PluginHost.Reload();
        Assert.Null(PluginHost.SetEnabled(PluginHost.Get("mine")!, true));
        Directory.CreateDirectory(Path.Combine(dir, "__pycache__"));
        File.WriteAllText(Path.Combine(dir, "__pycache__", "main.cpython-313.pyc"), "planted");
        PluginHost.Reload();
        Assert.False(PluginHost.IsSwitchedOn(PluginHost.Get("mine")!));
    }

    [Fact]
    public async Task A_change_that_keeps_size_and_time_is_still_found() // #8
    {
        string dir = MakePlugin(PluginHost.UserFolder, "mine");
        PluginHost.Reload();
        var p = PluginHost.Get("mine")!;
        Assert.Null(PluginHost.SetEnabled(p, true));
        PluginHost.Reload(); // records the size/time fingerprint
        string entry = Path.Combine(dir, "p.exe");
        var time = File.GetLastWriteTimeUtc(entry);
        File.WriteAllText(entry, "NOT really an exe"); // same length
        File.SetLastWriteTimeUtc(entry, time);
        PluginHost.RecheckAfter = TimeSpan.Zero;
        Assert.Null(await PluginHost.SearchAsync(p, "x", true, CancellationToken.None));
        Assert.False(PluginHost.IsSwitchedOn(p));
    }

    [Fact]
    public void Plugin_state_is_stored_encrypted_and_a_plain_file_loses_its_approvals() // #9
    {
        MakePlugin(PluginHost.UserFolder, "mine");
        PluginHost.Reload();
        var p = PluginHost.Get("mine")!;
        Assert.Null(PluginHost.SetEnabled(p, true));
        string text = File.ReadAllText(PluginHost.StatePath);
        Assert.Contains("\"protected\"", text);
        Assert.DoesNotContain("approvedHash", text, StringComparison.OrdinalIgnoreCase);
        var read = PluginHost.ReadStateFile(text, out bool plain);
        Assert.False(plain);
        Assert.True(read.Plugins["mine"].Enabled);

        // What another program would write: approved, with the right hash.
        string hash = PluginHost.StateOf(p).ApprovedHash;
        File.WriteAllText(PluginHost.StatePath, $$"""{ "plugins": { "mine": { "enabled": true, "approvedHash": "{{hash}}" } } }""");
        PluginHost.ResetForTests();
        PluginHost.Reload();
        Assert.False(PluginHost.IsSwitchedOn(PluginHost.Get("mine")!));
        Assert.Contains("\"protected\"", File.ReadAllText(PluginHost.StatePath)); // rewritten protected at once
    }

    [Fact]
    public void Plugins_get_a_minimal_environment() // #10
    {
        Environment.SetEnvironmentVariable("NOTHING_TEST_SECRET_TOKEN", "s3cret");
        try
        {
            var p = PluginManifestLoader.Load(MakePlugin(PluginHost.UserFolder, "mine"), false);
            var env = PluginRunner.StartInfo(p).Environment;
            Assert.False(env.ContainsKey("NOTHING_TEST_SECRET_TOKEN"));
            Assert.True(env.ContainsKey("SystemRoot"));
            Assert.True(env.ContainsKey("PATH"));
            Assert.Equal("mine", env["NOTHING_PLUGIN_ID"]);
        }
        finally { Environment.SetEnvironmentVariable("NOTHING_TEST_SECRET_TOKEN", null); }
    }
}

public class SecurityLowFixTests : IDisposable
{
    private readonly TempDir _t = new();

    public void Dispose()
    {
        foreach (var d in Directory.EnumerateDirectories(_t.Path, "*", SearchOption.AllDirectories).Where(d => new DirectoryInfo(d).LinkTarget != null).ToList())
            Directory.Delete(d);
        _t.Dispose();
    }

    [Theory] // #11
    [InlineData(new[] { "--link", "easystart://action/x" }, new[] { "easystart://action/x" })]
    [InlineData(new[] { "--link", "easystart://action/x", "--exit", "--safe-mode" }, new[] { "easystart://action/x" })]
    [InlineData(new[] { "easystart://action/x", "--iconstudio-restore-all" }, new[] { "easystart://action/x" })]
    [InlineData(new[] { "--link", "--exit" }, new string[0])]
    [InlineData(new[] { "--show" }, new[] { "--show" })]
    [InlineData(new[] { "action", "theme.dark" }, new[] { "action", "theme.dark" })]
    public void A_link_start_keeps_only_the_link(string[] args, string[] expected) =>
        Assert.Equal(expected, LinkArgs.Clean(args, "easystart"));

    [Fact]
    public void Shells_are_started_by_full_path() // #13
    {
        foreach (var shell in new[] { "powershell", "pwsh", "cmd", "wsl" })
            Assert.True(Path.IsPathFullyQualified(EasyFile.Services.ShellService.ExeFor(shell)), shell);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), EasyFile.Services.ShellService.ExeFor("cmd"));
    }

    [Fact]
    public void Junction_is_made_without_cmd_and_percent_names_stay_literal() // #14
    {
        string target = Directory.CreateDirectory(Path.Combine(_t.Path, "target %USERNAME%")).FullName;
        File.WriteAllText(Path.Combine(target, "a.txt"), "hi");
        string link = Path.Combine(_t.Path, "link %USERNAME%");
        Junction.Create(link, target);
        Assert.Equal(target, new DirectoryInfo(link).LinkTarget);
        Assert.Equal("hi", File.ReadAllText(Path.Combine(link, "a.txt")));
        Assert.Throws<IOException>(() => Junction.Create(link, target)); // exists already
    }

    [Fact]
    public void Extraction_refuses_streams_and_junction_parents() // #15
    {
        string dest = Directory.CreateDirectory(Path.Combine(_t.Path, "dest")).FullName;
        Assert.Throws<InvalidDataException>(() => ArchiveService.SafeTarget(dest, "a.txt:hidden"));
        string outside = Directory.CreateDirectory(Path.Combine(_t.Path, "outside")).FullName;
        Junction.Create(Path.Combine(dest, "j"), outside);
        Assert.Throws<InvalidDataException>(() => ArchiveService.SafeTarget(dest, "j/evil.txt"));
        Assert.Equal(Path.Combine(dest, "ok", "a.txt"), ArchiveService.SafeTarget(dest, "ok/a.txt"));
    }

    [Fact]
    public void Command_history_is_not_plain_text_and_old_files_still_load() // #17
    {
        var list = new List<string> { "ssh admin@server", "Get-Secret token" };
        string text = CommandRunner.WriteHistory(list);
        Assert.DoesNotContain("admin@server", text);
        Assert.DoesNotContain("admin@server", Encoding.UTF8.GetString(Convert.FromBase64String(
            System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("protected").GetString()!)));
        Assert.Equal(list, CommandRunner.ReadHistory(text));
        Assert.Equal(list, CommandRunner.ReadHistory("""["ssh admin@server", "Get-Secret token"]"""));
    }

    [Fact]
    public void Diagnostic_info_hides_the_user_name() // #18
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string text = DiagnosticInfo.HideUserName($"Data folder: {profile}\\AppData\\Roaming\\EasyStart");
        Assert.Equal(@"Data folder: %USERPROFILE%\AppData\Roaming\EasyStart", text);
        Assert.DoesNotContain(Path.GetFileName(profile), text);
    }
}
