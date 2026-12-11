using System.Diagnostics;
using EasyApp.Plugins;

namespace EasyApp.Tests;

/// <summary>
/// Plugin tests start real processes (PowerShell, Python, cmd) with time limits, so they run on their own:
/// in parallel with the rest they slowed other timing tests on CI and were slowed by them.
/// </summary>
[CollectionDefinition("Plugins", DisableParallelization = true)]
public class PluginCollection;

/// <summary>Outside plugins: manifest checks, reply parsing, time limits, auto-off and the file check.</summary>
[Collection("Plugins")]
public class PluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EasyAppPluginTests", Guid.NewGuid().ToString("N"));

    public PluginTests()
    {
        Directory.CreateDirectory(_root);
        PluginHost.DataRoot = Path.Combine(_root, "data");
        PluginHost.BundledFolder = Path.Combine(_root, "bundled");
        PluginHost.TrustBundled = _ => true; // a temp folder stands in for Program Files
        PluginHost.ExtraBlock = null;
        PluginHost.IsElevated = false; // GitHub's runners are elevated, where plugins are blocked on purpose
        PluginHost.ResetForTests();
    }

    public void Dispose()
    {
        PluginHost.ResetForTests();
        try { Directory.Delete(_root, true); } catch { }
    }

    private const string ValidJson = """
        {
          "id": "demo", "name": "Demo", "version": "1.0.0", "author": "Tester", "apiVersion": 1,
          // comments and trailing commas are allowed
          "run": { "type": "exe", "entry": "demo.exe" },
          "provides": { "search": { "prefix": "~", "withoutPrefix": false, "timeoutMs": 800 }, "actions": [ { "id": "go", "title": "Go" } ], },
        }
        """;

    private string MakePlugin(string json, string name = "demo", string entry = "demo.exe", string? root = null)
    {
        string dir = Path.Combine(root ?? Path.Combine(_root, "folders"), name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), json);
        if (entry.Length > 0) File.WriteAllText(Path.Combine(dir, entry), "not really an exe");
        return dir;
    }

    // ---- manifest loading ---------------------------------------------------------------------------

    [Fact]
    public void Valid_manifest_loads_with_defaults()
    {
        var p = PluginManifestLoader.Load(MakePlugin(ValidJson), bundled: false);
        Assert.Null(p.Problem);
        Assert.Equal("demo", p.Id);
        Assert.Equal(PluginKind.Exe, p.Kind);
        Assert.Equal(new[] { "start" }, p.Manifest!.Apps);
        Assert.Equal(800, p.SearchTimeoutMs);
        Assert.EndsWith("demo.exe", p.EntryPath);
        Assert.Equal("go", Assert.Single(p.ActionsFor(PluginApps.Start)).Id);
        Assert.Contains("Search results (prefix ~)", p.ProvidesText);
    }

    [Fact]
    public void Missing_or_unreadable_manifest_is_a_problem_not_an_exception()
    {
        string dir = Path.Combine(_root, "empty");
        Directory.CreateDirectory(dir);
        Assert.Contains("No plugin.json", PluginManifestLoader.Load(dir, false).Problem);
        Assert.Contains("not valid JSON", PluginManifestLoader.Load(MakePlugin("{ not json", "bad"), false).Problem);
    }

    [Theory]
    [InlineData("\"apiVersion\": 1", "\"apiVersion\": 2", "apiVersion")]
    [InlineData("\"id\": \"demo\"", "\"id\": \"Demo Plugin\"", "id must")]
    [InlineData("\"author\": \"Tester\"", "\"author\": \"\"", "author")]
    [InlineData("\"entry\": \"demo.exe\"", "\"entry\": \"..\\\\other\\\\demo.exe\"", "inside the plugin's folder")]
    [InlineData("\"entry\": \"demo.exe\"", "\"entry\": \"C:\\\\Windows\\\\notepad.exe\"", "inside the plugin's folder")]
    [InlineData("\"entry\": \"demo.exe\"", "\"entry\": \"missing.exe\"", "doesn't exist")]
    [InlineData("\"entry\": \"demo.exe\"", "\"entry\": \"demo.bat\"", ".exe file")]
    [InlineData("\"type\": \"exe\"", "\"type\": \"cmd\"", "run.type")]
    [InlineData("\"prefix\": \"~\"", "\"prefix\": \"ab\"", "search.prefix")]
    [InlineData("\"prefix\": \"~\"", "\"prefix\": null", "needs a prefix")]
    [InlineData("\"timeoutMs\": 800", "\"timeoutMs\": 60000", "timeoutMs")]
    [InlineData("\"withoutPrefix\": false", "\"withoutPrefix\": false, \"match\": \"([\"", "regular expression")]
    [InlineData("{ \"id\": \"go\", \"title\": \"Go\" }", "{ \"id\": \"go\", \"title\": \"Go\" }, { \"id\": \"go\", \"title\": \"Again\" }", "twice")]
    [InlineData("{ \"id\": \"go\", \"title\": \"Go\" }", "{ \"id\": \"go\", \"title\": \"Go\", \"app\": \"files\" }", "not in apps")]
    public void Invalid_manifests_say_what_is_wrong(string from, string to, string expected)
    {
        string json = ValidJson.Replace(from, to);
        Assert.NotEqual(ValidJson, json);
        var p = PluginManifestLoader.Load(MakePlugin(json), false);
        Assert.True(p.IsBroken);
        Assert.Contains(expected, p.Problem);
    }

    [Fact]
    public void Manifest_must_provide_something()
    {
        string json = """{ "id": "x1", "name": "X", "version": "1", "author": "A", "apiVersion": 1, "run": { "type": "exe", "entry": "demo.exe" }, "provides": {} }""";
        Assert.Contains("provides", PluginManifestLoader.Load(MakePlugin(json), false).Problem);
    }

    [Fact]
    public void Same_id_twice_marks_the_second_folder_broken()
    {
        string user = PluginHost.UserFolder;
        MakePlugin(ValidJson, "a", root: user);
        MakePlugin(ValidJson, "b", root: user);
        PluginHost.Reload();
        var all = PluginHost.All;
        Assert.Equal(2, all.Count);
        Assert.Null(all[0].Problem);
        Assert.Contains("already uses the id", all[1].Problem);
    }

    // ---- replies -------------------------------------------------------------------------------------

    private PluginInfo Demo() => PluginManifestLoader.Load(MakePlugin(ValidJson), false);

    [Fact]
    public void Search_reply_keeps_valid_results_and_drops_bad_ones()
    {
        string reply = """
            { "results": [
              { "title": "Copy me", "subtitle": "s", "copy": "text", "score": 5000 },
              { "title": "Two verbs", "copy": "a", "open": "https://example.com" },
              { "title": "Relative path", "open": "notes.txt" },
              { "title": "Other scheme", "open": "file:///C:/x" },
              { "title": "Unknown action", "action": "nope" },
              { "title": "Known action", "action": "go", "swatch": "#ff8800" },
              { "copy": "no title" },
              { "title": "Web", "open": "https://example.com/a?b=c" },
              { "title": "Path", "open": "C:\\Users\\Public" }
            ] }
            """;
        var items = PluginProtocol.ParseSearch(reply, Demo());
        Assert.Equal(new[] { "Copy me", "Known action", "Web", "Path" }, items.Select(i => i.Title));
        Assert.Equal(999, items[0].Score);
        Assert.Equal("#ff8800", items[1].Swatch);
        Assert.Equal(PluginVerb.Action, items[1].Verb);
    }

    [Fact]
    public void Search_reply_is_capped()
    {
        string many = "{\"results\":[" + string.Join(",", Enumerable.Range(0, 80).Select(i => $"{{\"title\":\"r{i}\",\"copy\":\"x\"}}")) + "]}";
        Assert.Equal(PluginProtocol.MaxResults, PluginProtocol.ParseSearch(many, Demo()).Count);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"results\": 5}")]
    public void Broken_replies_throw(string reply) =>
        Assert.Throws<PluginReplyException>(() => PluginProtocol.ParseSearch(reply, Demo()));

    [Fact]
    public void Action_reply_never_pastes_and_widget_has_at_most_four_lines()
    {
        var a = PluginProtocol.ParseAction("""{ "message": "Done", "paste": "x" }""");
        Assert.Equal(("Done", PluginVerb.Copy), (a.Message, a.Verb));
        var w = PluginProtocol.ParseWidget("""{ "value": "42", "lines": ["1","2","3","4","5"] }""", Demo());
        Assert.Equal(4, w.Lines.Count);
        Assert.Equal("42", w.Value);
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://example.com/x", true)]
    [InlineData("C:\\Users\\Public\\a.txt", true)]
    [InlineData("\\\\server\\share\\a.txt", false)]
    [InlineData("calc.exe", false)]
    [InlineData("ms-settings:display", false)]
    [InlineData("C:\\a.exe\" --evil", false)]
    [InlineData("javascript:alert(1)", false)]
    public void Only_web_addresses_and_full_local_paths_can_be_opened(string target, bool ok) =>
        Assert.Equal(ok, PluginProtocol.IsSafeOpenTarget(target));

    // ---- time limits and failures ------------------------------------------------------------------

    private static ProcessStartInfo Cmd(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static string PowerShell => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    [Fact]
    public async Task A_plugin_that_never_returns_is_killed_at_the_time_limit()
    {
        var sw = Stopwatch.StartNew();
        // Starts a child that would also outlive it; the Job object ends both.
        var r = await PluginRunner.RunAsync(Cmd(PowerShell, "-NoProfile", "-Command", "Start-Process -NoNewWindow ping -ArgumentList '-n','60','127.0.0.1'; Start-Sleep 60"), "{}", 1500, CancellationToken.None);
        Assert.Equal(RunOutcome.TimedOut, r.Outcome);
        Assert.True(sw.ElapsedMilliseconds < 8000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Cancelling_is_not_a_failure()
    {
        using var cts = new CancellationTokenSource(300);
        var r = await PluginRunner.RunAsync(Cmd(PowerShell, "-NoProfile", "-Command", "Start-Sleep 60"), "{}", 10_000, cts.Token);
        Assert.Equal(RunOutcome.Cancelled, r.Outcome);
        Assert.False(r.IsFailure);
    }

    [Fact]
    public async Task Exit_codes_empty_and_huge_replies_are_failures()
    {
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.Equal(RunOutcome.Crashed, (await PluginRunner.RunAsync(Cmd(cmd, "/c", "exit 3"), "{}", 5000, CancellationToken.None)).Outcome);
        Assert.Equal(RunOutcome.BadReply, (await PluginRunner.RunAsync(Cmd(cmd, "/c", "rem"), "{}", 5000, CancellationToken.None)).Outcome);
        var big = await PluginRunner.RunAsync(Cmd(PowerShell, "-NoProfile", "-Command", "[Console]::Out.Write('x' * 3000000)"), "{}", 10_000, CancellationToken.None);
        Assert.Equal(RunOutcome.BadReply, big.Outcome);
        // No quotes in the reply: cmd.exe would echo the escaping back.
        var ok = await PluginRunner.RunAsync(Cmd(cmd, "/c", "echo {}"), "{}", 5000, CancellationToken.None);
        Assert.Equal(RunOutcome.Ok, ok.Outcome);
        Assert.Equal("{}", ok.Output);
    }

    [Fact]
    public void Three_failures_in_a_row_turn_a_plugin_off_with_a_message()
    {
        var p = Demo();
        Assert.Null(PluginHost.SetEnabled(p, true));
        string? message = null;
        void OnOff(PluginInfo _, string m) => message = m;
        PluginHost.TurnedOff += OnOff;
        try
        {
            var fail = new RunResult(RunOutcome.TimedOut, "", "No reply within 800 ms.");
            PluginHost.Record(p, fail);
            PluginHost.Record(p, new RunResult(RunOutcome.Ok, "{}", ""));  // a success resets the count
            PluginHost.Record(p, fail);
            PluginHost.Record(p, new RunResult(RunOutcome.Cancelled, "", "")); // not counted
            PluginHost.Record(p, fail);
            Assert.True(PluginHost.IsSwitchedOn(p));
            PluginHost.Record(p, fail);
            Assert.False(PluginHost.IsSwitchedOn(p));
            Assert.Contains("didn't answer in time 3 times", message);
            Assert.Equal(message, PluginHost.StateOf(p).OffReason);
        }
        finally { PluginHost.TurnedOff -= OnOff; }
    }

    [Fact]
    public async Task A_plugin_whose_files_change_is_turned_off_before_it_runs()
    {
        var p = Demo();
        Assert.Null(PluginHost.SetEnabled(p, true));
        Assert.NotEmpty(PluginHost.StateOf(p).ApprovedHash);
        File.AppendAllText(p.EntryPath, "changed");
        Assert.Null(await PluginHost.SearchAsync(p, "x", true, CancellationToken.None));
        Assert.False(PluginHost.IsSwitchedOn(p));
        Assert.Empty(PluginHost.StateOf(p).ApprovedHash); // turning it on asks again
    }

    [Fact]
    public void User_plugins_start_off_bundled_ones_on_and_safe_mode_blocks_all()
    {
        MakePlugin(ValidJson.Replace("\"demo\"", "\"shipped\""), "shipped", root: PluginHost.BundledFolder);
        MakePlugin(ValidJson, "mine", root: PluginHost.UserFolder);
        PluginHost.Reload();
        Assert.True(PluginHost.IsSwitchedOn(PluginHost.Get("shipped")!));
        Assert.False(PluginHost.IsSwitchedOn(PluginHost.Get("demo")!));
        Assert.Single(PluginHost.EnabledFor(PluginApps.Start));
        PluginHost.ExtraBlock = () => "safe mode";
        try { Assert.Empty(PluginHost.EnabledFor(PluginApps.Start)); }
        finally { PluginHost.ExtraBlock = null; }
    }

    [Fact]
    public void Running_as_administrator_blocks_only_the_users_own_plugins()
    {
        MakePlugin(ValidJson.Replace("\"demo\"", "\"shipped\""), "shipped", root: PluginHost.BundledFolder);
        MakePlugin(ValidJson, "mine", root: PluginHost.UserFolder);
        PluginHost.Reload();
        var shipped = PluginHost.Get("shipped")!;
        var mine = PluginHost.Get("demo")!;
        Assert.Null(PluginHost.SetEnabled(mine, true));
        Assert.Equal(2, PluginHost.EnabledFor(PluginApps.Start).Count);
        PluginHost.IsElevated = true;
        try
        {
            Assert.Contains("administrator", PluginHost.BlockedReason);
            Assert.Null(PluginHost.BlockedReasonFor(shipped));
            Assert.NotNull(PluginHost.BlockedReasonFor(mine));
            Assert.True(PluginHost.IsEnabled(shipped));
            Assert.False(PluginHost.IsEnabled(mine));
            Assert.Equal("shipped", Assert.Single(PluginHost.EnabledFor(PluginApps.Start)).Id);
        }
        finally { PluginHost.IsElevated = false; }
    }

    /// <summary>
    /// Searches once more if the first try fails: the first start of a just-written script or exe can pass its
    /// 1.5–3 s limit while Windows scans it (in the app that is one failure of the three allowed).
    /// </summary>
    private static async Task<List<PluginItem>?> SearchWarm(PluginInfo p, string query, bool prefixed = true) =>
        await PluginHost.SearchAsync(p, query, prefixed, CancellationToken.None)
        ?? await PluginHost.SearchAsync(p, query, prefixed, CancellationToken.None);

    // ---- script plugins -----------------------------------------------------------------------------

    private static string ScriptManifest(string type, string entry, int timeoutMs = 3000) => $$"""
        { "id": "script", "name": "Script", "version": "1", "author": "Tester", "apiVersion": 1,
          "run": { "type": "{{type}}", "entry": "{{entry}}" },
          "provides": { "search": { "prefix": "!", "timeoutMs": {{timeoutMs}} } } }
        """;

    private static bool _powerShellWarm;

    /// <summary>
    /// Starts Windows PowerShell once without a time limit: its first start on a fresh machine (CI) can take longer
    /// than a plugin's 3 s, which in the app counts as one failure but would make these tests flaky.
    /// </summary>
    private static void WarmPowerShell()
    {
        if (_powerShellWarm) return;
        using var p = Process.Start(new ProcessStartInfo(PowerShell, "-NoProfile -NonInteractive -Command \"'' | ConvertFrom-Json -ErrorAction SilentlyContinue; exit 0\"")
            { UseShellExecute = false, CreateNoWindow = true });
        p?.WaitForExit(60_000);
        _powerShellWarm = true;
    }

    private PluginInfo ScriptPlugin(string type, string entry, string code, int timeoutMs = 3000)
    {
        if (type == "powershell") WarmPowerShell();
        string dir = MakePlugin(ScriptManifest(type, entry, timeoutMs), "script", entry: "");
        File.WriteAllText(Path.Combine(dir, entry), code);
        var p = PluginManifestLoader.Load(dir, false);
        Assert.Null(p.Problem);
        Assert.True(p.IsScript);
        Assert.Null(PluginHost.SetEnabled(p, true));
        return p;
    }

    [Theory]
    [InlineData("powershell", "main.py", ".ps1 file")]
    [InlineData("python", "main.ps1", ".py file")]
    public void Script_entry_must_match_its_type(string type, string entry, string expected)
    {
        string dir = MakePlugin(ScriptManifest(type, entry), "script", entry: entry);
        Assert.Contains(expected, PluginManifestLoader.Load(dir, false).Problem);
    }

    [Fact]
    public async Task A_powershell_script_gets_the_query_and_returns_results_in_utf8()
    {
        var p = ScriptPlugin("powershell", "main.ps1", """
            $req = [Console]::In.ReadToEnd() | ConvertFrom-Json
            @{ results = @(@{ title = "You typed: " + $req.query; copy = $req.query }) } | ConvertTo-Json -Depth 4 -Compress
            """);
        var items = await SearchWarm(p, "Grüße ünïcode ✓");
        Assert.NotNull(items);
        Assert.Equal("You typed: Grüße ünïcode ✓", Assert.Single(items!).Title);
    }

    [Fact]
    public async Task A_script_that_never_returns_is_killed_and_turned_off_after_three_tries()
    {
        var p = ScriptPlugin("powershell", "main.ps1", "while ($true) { Start-Sleep -Milliseconds 200 }", timeoutMs: 700);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 3; i++)
            Assert.Null(await PluginHost.SearchAsync(p, "x", true, CancellationToken.None));
        Assert.True(sw.ElapsedMilliseconds < 15000, $"took {sw.ElapsedMilliseconds} ms");
        Assert.False(PluginHost.IsSwitchedOn(p));
        Assert.Contains("didn't answer in time", PluginHost.StateOf(p).OffReason);
        Assert.Null(await PluginHost.SearchAsync(p, "x", true, CancellationToken.None)); // off: doesn't start again
    }

    [Fact]
    public async Task A_python_script_runs_when_python_is_installed()
    {
        string dir = MakePlugin(ScriptManifest("python", "main.py"), "script", entry: "");
        File.WriteAllText(Path.Combine(dir, "main.py"), """
            import json, sys
            req = json.load(sys.stdin)
            print(json.dumps({"results": [{"title": "py " + req["query"], "copy": req["query"]}]}))
            """);
        var p = PluginManifestLoader.Load(dir, false);
        if (PluginRunner.FindPython() == null)
        {
            Assert.Contains("Python was not found", PluginHost.SetEnabled(p, true));
            return;
        }
        Assert.Null(PluginHost.SetEnabled(p, true));
        var items = await SearchWarm(p, "ü");
        Assert.Equal("py ü", Assert.Single(items!).Title);
        Assert.False(Directory.Exists(Path.Combine(dir, "__pycache__")));
    }

    [Fact]
    public async Task The_colour_plugin_answers_through_the_real_runner()
    {
        // The plugin as built next to the tests' configuration (plugins\colour\bin\<config>\net10.0).
        string config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}") ? "Debug" : "Release";
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "EasyApp.sln"))) repo = Path.GetDirectoryName(repo.TrimEnd(Path.DirectorySeparatorChar))!;
        string built = Path.Combine(repo, "plugins", "colour", "bin", config, "net10.0");
        string folder = Path.Combine(PluginHost.BundledFolder, "colour");
        Directory.CreateDirectory(folder);
        foreach (var f in Directory.GetFiles(built)) File.Copy(f, Path.Combine(folder, Path.GetFileName(f)));

        PluginHost.Reload();
        var p = PluginHost.Get("colour");
        Assert.NotNull(p);
        Assert.Null(p!.Problem);
        var items = await SearchWarm(p, "#f80", prefixed: false);
        Assert.NotNull(items);
        Assert.Equal(new[] { "#FF8800", "rgb(255, 136, 0)", "hsl(32, 100%, 50%)" }, items!.Select(i => i.Title));
        Assert.All(items, i => Assert.Equal(PluginVerb.Copy, i.Verb));
    }
}
