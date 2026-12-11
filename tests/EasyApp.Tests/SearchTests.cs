using System.Text;
using EasyStart.Search;
using EasyStart.ViewModels;

namespace EasyApp.Tests;

/// <summary>EasyStart search: maths, units, plugin prefixes, command history and result ranking.</summary>
public class SearchTests
{
    [Theory]
    [InlineData("2+2", "4")]
    [InlineData("2^10*3", "3072")]
    [InlineData("2**3", "8")]
    [InlineData("2^3^2", "512")]
    [InlineData("-(3 - 5) * 4", "8")]
    [InlineData("0.1+0.2", "0.3")]
    [InlineData("10 / 4", "2.5")]
    [InlineData("15% of 80", "12")]
    [InlineData("200 * 5%", "10")]
    [InlineData("7 mod 3", "1")]
    [InlineData("sqrt(16) + abs(-2)", "6")]
    [InlineData("max(3, 9, 4)", "9")]
    [InlineData("0x1F + 0b11", "34")]
    [InlineData("1e3 / 8", "125")]
    [InlineData("6 × 7 ÷ 2", "21")]
    public void Calculator_Evaluates(string input, string expected)
    {
        Assert.True(Calculator.TryEvaluate(input, out double v), input);
        Assert.Equal(expected, Calculator.Format(v));
    }

    [Theory]
    [InlineData("2+")]
    [InlineData("(1+2")]
    [InlineData("1/0")]
    [InlineData("hello")]
    [InlineData("pow(2)")]
    [InlineData("2 3")]
    public void Calculator_RejectsBadInput(string input) => Assert.False(Calculator.TryEvaluate(input, out _));

    [Theory]
    [InlineData("chrome", false)]
    [InlineData("2024", false)]
    [InlineData("windows 11", false)]
    [InlineData("2+2", true)]
    [InlineData("10-3", true)]
    [InlineData("sqrt(9)", true)]
    public void Calculator_OnlyTriggersOnSums(string input, bool expected) => Assert.Equal(expected, Calculator.LooksLikeMaths(input));

    [Theory]
    [InlineData("10 km to mi", "6.21371192237", "mi")]
    [InlineData("100 c to f", "212", "°F")]
    [InlineData("32 F in celsius", "0", "°C")]
    [InlineData("0 c to k", "273.15", "K")]
    [InlineData("1.5 GB to MiB", "1430.51147461", "MiB")]
    [InlineData("1 GiB to MB", "1073.741824", "MB")]
    [InlineData("8 bits to bytes", "1", "B")]
    [InlineData("2 lb to kg", "0.90718474", "kg")]
    [InlineData("1 hour in minutes", "60", "min")]
    [InlineData("100km/h to mph", "62.1371192237", "mph")]
    [InlineData("(2+3) m to cm", "500", "cm")]
    public void Units_Convert(string input, string expected, string unit)
    {
        Assert.True(Units.TryConvert(input, out double v, out string u), input);
        Assert.Equal(expected, Calculator.Format(v));
        Assert.Equal(unit, u);
    }

    [Theory]
    [InlineData("10 km to kg")]
    [InlineData("back to work")]
    [InlineData("10 zz to mi")]
    public void Units_RejectsMismatchedOrUnknown(string input) => Assert.False(Units.TryConvert(input, out _, out _));

    [Fact]
    public void Resolve_PrefixRoutesToOnePlugin()
    {
        var (plugins, text, prefixed) = SearchPlugins.Resolve(">ipconfig /all");
        Assert.True(prefixed);
        Assert.Equal("commands", Assert.Single(plugins).Id);
        Assert.Equal("ipconfig /all", text);

        (plugins, text, prefixed) = SearchPlugins.Resolve("bluetooth");
        Assert.False(prefixed);
        Assert.Equal("bluetooth", text);
        Assert.DoesNotContain(plugins, p => p.Id == "commands"); // only runs with its prefix
        Assert.Contains(plugins, p => p.Id == "settings");
    }

    [Theory]
    [InlineData(">", null)]
    [InlineData("??", null)]
    [InlineData("", "Use 1 to 3 symbols")]
    [InlineData("w", "Use symbols only, no letters, digits or spaces")]
    [InlineData("> ", "Use symbols only, no letters, digits or spaces")]
    public void PrefixProblem_AllowsShortSymbolsOnly(string prefix, string? problem) => Assert.Equal(problem, SearchPlugins.PrefixProblem(prefix));

    [Fact]
    public void SettingsPlugin_FindsBluetoothByName()
    {
        var hits = new SettingsPagesPlugin().Query("bluetooth", false, default).Where(h => h.Score > 0).ToList();
        Assert.Contains(hits, h => ((SettingsPageItem)h.Item).Uri == "ms-settings:bluetooth");
    }

    [Fact]
    public void CalculatorPlugin_IsTopResultAndCopiesPlainNumber()
    {
        var hit = Assert.Single(new CalculatorPlugin().Query("10 km to m", false, default));
        Assert.True(hit.Top);
        Assert.Equal("= 10000 m", hit.Item.Name);
        Assert.Empty(new CalculatorPlugin().Query("notepad", false, default));
    }

    [Fact]
    public void WebPlugin_NeverMakesAResultForAnEmptyPlainQuery()
    {
        Assert.Empty(new WebSearchPlugin().Query("", false, default));
        var hit = Assert.Single(new WebSearchPlugin().Query("a&b", false, default));
        Assert.False(hit.Top);
        Assert.Equal(SearchGroup.Web, hit.Item.DefaultGroup);
    }

    [Fact]
    public void History_MovesToFrontAndIsCapped()
    {
        var list = new List<string> { "b", "a" };
        CommandRunner.AddToHistory(list, "a", max: 3);
        Assert.Equal(new[] { "a", "b" }, list);
        CommandRunner.AddToHistory(list, "c", max: 3);
        CommandRunner.AddToHistory(list, "d", max: 3);
        Assert.Equal(new[] { "d", "c", "a" }, list);
    }

    [Fact]
    public void CommandLine_EncodesPowerShellAndPassesCmdAsIs()
    {
        var (exe, args) = CommandRunner.CommandLine("echo \"hi\" | Out-Host", cmd: false);
        Assert.EndsWith("powershell.exe", exe, StringComparison.OrdinalIgnoreCase);
        string encoded = args.Split(' ').Last();
        Assert.Equal("echo \"hi\" | Out-Host", Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));
        Assert.Contains("-NoExit", args);

        (exe, args) = CommandRunner.CommandLine("dir & echo done", cmd: true);
        Assert.EndsWith("cmd.exe", exe, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/k dir & echo done", args);
    }

    // ---- Windows Search index ----------------------------------------------------------------

    [Theory]
    [InlineData("report", "\"report*\"")]
    [InlineData("q3 report", "\"q3*\" AND \"report*\"")]
    [InlineData("it's \"x\"", "\"its*\" AND \"x*\"")]
    [InlineData("a", null)]
    [InlineData("' \"", null)]
    public void ContainsTerms_PrefixesWordsAndDropsQuotes(string input, string? expected) =>
        Assert.Equal(expected, IndexSearchPlugin.ContainsTerms(input));

    [Theory]
    [InlineData("15% of 80 + 2^3", true)]
    [InlineData("1.5 GB to MiB", true)]
    [InlineData("q3-2024 report", false)]
    [InlineData("notes", false)]
    public void IndexPlugin_SkipsQueriesTheCalculatorAnswers(string text, bool skip)
    {
        Assert.Equal(skip, IndexSearchPlugin.IsCalculation(text));
        if (skip) Assert.Empty(new IndexSearchPlugin().Query(text, false, default));
    }

    [Fact]
    public void ShortFolder_UsesTildeAndShortensLongPaths()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal("~\\Documents", IndexSearchPlugin.ShortFolder(Path.Combine(home, "Documents", "a.txt")));
        string s = IndexSearchPlugin.ShortFolder(@"D:\Very long folder name\Another long folder\Reports\2024\x.pdf");
        Assert.StartsWith("…\\", s);
        Assert.EndsWith("Reports\\2024", s);
    }

    [Fact]
    public void IndexPlugin_AnswersOrSaysWhyNot_AndHonoursCancellation()
    {
        var plugin = new IndexSearchPlugin();
        var hits = plugin.Query("windows", false, default).ToList(); // real index: files, or one notice if it is off/empty
        Assert.All(hits, h => Assert.True(h.Item is PluginResult));
        Assert.True(hits.All(h => !h.Item.IsNotice) || hits.Count == 1);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => plugin.Query("windows", false, cts.Token).ToList());
    }

    // ---- Window switcher -----------------------------------------------------------------------

    [Fact]
    public void WindowList_HasTitlesAndSkipsTheDesktop()
    {
        var windows = WindowSwitcherPlugin.List();
        Assert.All(windows, w => Assert.False(string.IsNullOrWhiteSpace(w.Title)));
        Assert.DoesNotContain(windows, w => w.Title == "Program Manager");
    }

    [Fact]
    public void WindowSwitcher_EmptyPrefixedQueryKeepsZOrder()
    {
        WindowSwitcherPlugin.Refresh();
        var hits = new WindowSwitcherPlugin().Query("", true, default).Where(h => !h.Item.IsNotice).ToList();
        Assert.Equal(hits.OrderByDescending(h => h.Score).Select(h => h.Item), hits.Select(h => h.Item));
        Assert.All(hits, h => Assert.Equal(SearchGroup.Windows, h.Item.DefaultGroup));
    }

    [Fact]
    public void Activate_ReturnsFalseForAClosedWindow() => Assert.False(WindowSwitcherPlugin.Activate(new IntPtr(0x7FFFFFF0)));

    // ---- Ranking -----------------------------------------------------------------------------

    private static PluginResult R(string name, SearchGroup g) => new() { Name = name, ResultGroup = g };

    [Fact]
    public void Rank_OrdersByGroupThenScore()
    {
        var hits = new[]
        {
            new SearchHit(R("web", SearchGroup.Web), 900),
            new SearchHit(R("doc", SearchGroup.Documents), 800),
            new SearchHit(R("win", SearchGroup.Windows), 300),
            new SearchHit(new SettingsPageItem { Name = "Display" }, 400),
            new SearchHit(new AppEntry { Name = "Disp app" }, 400),
            new SearchHit(new AppEntry { Name = "Display tool" }, 800),
        };
        var names = SearchRanker.Rank(hits, prefixed: false).Select(i => i.Name).ToList();
        Assert.Equal(new[] { "Display tool", "Disp app", "win", "Display", "doc", "web" }, names);
    }

    [Fact]
    public void Rank_ExactMatchWinsOverGroupOrder()
    {
        var setting = new SettingsPageItem { Name = "Bluetooth & devices" };
        var app = new AppEntry { Name = "Bluetooth helper" };
        var hits = new[]
        {
            new SearchHit(app, SearchRanker.Score(app.Name, "", "bluetooth & devices")),
            new SearchHit(setting, SearchRanker.Score(setting.Name, "", "bluetooth & devices")),
        };
        var ranked = SearchRanker.Rank(hits, prefixed: false);
        Assert.Same(setting, ranked[0]);
        Assert.Equal(SearchGroup.Top, setting.ShownGroup);
        Assert.Equal("TOP RESULT", setting.GroupTitle);
    }

    [Fact]
    public void Rank_CapsGroupsUnlessPrefixed_AndDropsZeroScores()
    {
        var hits = Enumerable.Range(0, 30).Select(i => new SearchHit(R("c" + i, SearchGroup.Commands), 500 - i))
            .Append(new SearchHit(R("none", SearchGroup.Web), 0)).ToList();
        Assert.Equal(5, SearchRanker.Rank(hits, prefixed: false).Count);
        var all = SearchRanker.Rank(hits, prefixed: true);
        Assert.Equal(30, all.Count);
        Assert.DoesNotContain(all, i => i.Name == "none");
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("clean", 0)]
    [InlineData("running 0 1234", 1)]
    [InlineData("running 1 1234", 2)]
    [InlineData("running 5 1234", 6)]
    [InlineData("running garbage", 1)]
    [InlineData("nonsense", 0)]
    public void SafeMode_CountsUncleanExitsInARow(string? state, int expected) =>
        Assert.Equal(expected, EasyStart.Services.SafeMode.CrashesBefore(state));

    [Fact]
    public void SafeMode_StartsAfterTwoCrashesInARow()
    {
        Assert.True(EasyStart.Services.SafeMode.CrashesBefore("running 1 99") >= EasyStart.Services.SafeMode.CrashLimit);
        Assert.False(EasyStart.Services.SafeMode.CrashesBefore("running 0 99") >= EasyStart.Services.SafeMode.CrashLimit);
    }

    [Fact]
    public void SafeMode_StateIsWrittenOnceAnotherProgramLetsGoOfTheFile()
    {
        using var t = new TempDir();
        string path = t.File("run-state.txt", "running 0 99");
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.ThrowsAny<IOException>(() => EasyStart.Services.AtomicFile.WriteAllText(path, "clean")); // a single try
        using var release = new Timer(_ => held.Dispose(), null, 300, Timeout.Infinite);
        EasyStart.Services.SafeMode.WriteWithRetry(path, "clean");
        Assert.Equal("clean", File.ReadAllText(path));
    }

    [Fact]
    public void FilesConfig_IsWatchedBeforeFilesEverRan()
    {
        using var t = new TempDir();
        string path = t["EasyFile\\config.json"]; // the folder doesn't exist yet
        using var seen = new ManualResetEventSlim();
        using var watcher = EasyStart.Services.HotkeyService.WatchFile(path, seen.Set);
        EasyApp.Common.SharedSettingsFile.Write(path, "{}"); // how Files saves: a .tmp swapped in
        Assert.True(seen.Wait(5000));
    }
}
