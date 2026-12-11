using EasyStart.Search;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyApp.Tests;

/// <summary>EasyStart learned ranking (frecency).</summary>
public class SearchLearningTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static PluginResult File(string name, SearchGroup group = SearchGroup.Documents) =>
        new() { Name = name, LocationPath = @"C:\x\" + name, ResultGroup = group };

    [Fact]
    public void Frecency_halves_every_half_life()
    {
        var use = new SearchUse { Count = 8, LastUsed = Now.AddDays(-SearchHistory.HalfLifeDays) };
        Assert.Equal(4, SearchHistory.Frecency(use, Now), 6);
        var future = new SearchUse { Count = 8, LastUsed = Now.AddDays(1) }; // clock skew never grows it
        Assert.Equal(8, SearchHistory.Frecency(future, Now), 6);
    }

    [Fact]
    public void Record_adds_to_the_decayed_count()
    {
        var map = new Dictionary<string, SearchUse>();
        SearchHistory.Record(map, "app:a", Now.AddDays(-14));
        SearchHistory.Record(map, "app:a", Now);
        Assert.Equal(1.5, map["app:a"].Count, 6);
        Assert.Equal(Now, map["app:a"].LastUsed);
    }

    [Fact]
    public void Record_keeps_at_most_MaxEntries_and_drops_the_weakest()
    {
        var map = new Dictionary<string, SearchUse>();
        SearchHistory.Record(map, "old", Now.AddDays(-200));
        for (int i = 0; i < SearchHistory.MaxEntries; i++) SearchHistory.Record(map, "k" + i, Now);
        Assert.Equal(SearchHistory.MaxEntries, map.Count);
        Assert.False(map.ContainsKey("old"));
    }

    [Fact]
    public void Boost_is_capped_and_never_beats_an_exact_match()
    {
        Assert.Equal(0, SearchHistory.Boost(0));
        Assert.Equal(SearchHistory.MaxBoost, SearchHistory.Boost(1_000_000));
        Assert.Equal(SearchRanker.Exact - 1, SearchRanker.Learned(900, 1_000_000));
        Assert.Equal(SearchRanker.Exact, SearchRanker.Learned(SearchRanker.Exact, 1_000_000));
    }

    [Fact]
    public void Learning_reorders_matches_but_never_adds_non_matches()
    {
        var report = File("report.docx");
        var reports = File("reports-2024.docx");
        var other = File("budget.xlsx");
        var hits = new[] { new SearchHit(report, 800), new SearchHit(reports, 800), new SearchHit(other, 0) };
        double Freq(LaunchItem i) => i == reports || i == other ? 2 : 0;

        var plain = SearchRanker.Rank(hits, prefixed: false);
        Assert.Equal(new LaunchItem[] { report, reports }, plain);

        var learned = SearchRanker.Rank(hits, prefixed: false, Freq);
        Assert.Equal(new LaunchItem[] { reports, report }, learned);
    }

    [Fact]
    public void A_frequent_good_match_becomes_the_top_result()
    {
        var doc = File("thesis.docx");
        var app = new AppEntry { Name = "Thesaurus", Target = @"C:\t.lnk" };
        var hits = new[] { new SearchHit(app, 800), new SearchHit(doc, 800) };

        var ranked = SearchRanker.Rank(hits, false, i => i == doc ? SearchHistory.TopFrecency : 0);
        Assert.Same(doc, ranked[0]);
        Assert.Equal(SearchGroup.Top, doc.ShownGroup);

        // A weak (substring) match is boosted but not promoted.
        SearchRanker.Rank(new[] { new SearchHit(doc, 400) }, false, _ => 50);
        Assert.Equal(SearchGroup.Documents, doc.ShownGroup);
    }

    [Fact]
    public void Same_file_from_two_sources_is_shown_once_with_its_best_score()
    {
        var a = File("notes.txt");
        var b = File("notes.txt"); // same path, another instance (e.g. from an alias)
        var ranked = SearchRanker.Rank(new[] { new SearchHit(a, 400), new SearchHit(b, SearchRanker.AliasScore, Top: true) }, false);
        Assert.Single(ranked);
        Assert.Same(b, ranked[0]);
    }

    [Fact]
    public void History_keys_are_stable()
    {
        Assert.Equal(@"app:C:\a.lnk", new AppEntry { Target = @"C:\a.lnk" }.HistoryKey);
        Assert.Equal(@"file:C:\x\a.txt", File("a.txt").HistoryKey);
        Assert.Equal("settings:ms-settings:display", new SettingsPageItem { Uri = "ms-settings:display" }.HistoryKey);
        Assert.Equal("shortcut:cmd", new ShortcutItem { Id = "cmd" }.HistoryKey);
        Assert.Null(PluginResult.MakeNotice("x").HistoryKey);
    }

    [Fact]
    public void History_travels_in_config_json()
    {
        var c = new AppConfig();
        SearchHistory.Record(c.SearchHistory, "app:x", Now);
        string json = System.Text.Json.JsonSerializer.Serialize(c, ConfigService.Json);
        Assert.Contains("\"searchHistory\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        ConfigService.Sanitize(back);
        Assert.Equal(1, back.SearchHistory["app:x"].Count, 6);
    }
}
