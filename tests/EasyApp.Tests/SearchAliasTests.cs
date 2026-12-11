using EasyStart.Search;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyApp.Tests;

/// <summary>EasyStart search aliases.</summary>
public class SearchAliasTests
{
    private static readonly AppEntry Ps = new() { Name = "Windows PowerShell", Target = @"C:\ps.lnk" };
    private static readonly PluginResult Thesis = new() { Name = "Thesis", LocationPath = @"D:\Uni\Thesis", ResultGroup = SearchGroup.Folders };

    [Theory]
    [InlineData("", "Use 1 to")]
    [InlineData("=x", "Start with a letter")]
    [InlineData("a/b", "Use letters")]
    [InlineData("averyveryverylongalias", "Use 1 to")]
    public void Bad_aliases_are_refused(string alias, string problem) =>
        Assert.StartsWith(problem, SearchAliases.Problem(new List<SearchAlias>(), alias, "app:x"));

    [Fact]
    public void An_alias_can_belong_to_one_result_only()
    {
        var all = new List<SearchAlias>();
        SearchAliases.Set(all, "ps", Ps);
        Assert.Contains("already the alias of Windows PowerShell", SearchAliases.Problem(all, "PS", Thesis.HistoryKey!));
        Assert.Null(SearchAliases.Problem(all, "ps", Ps.HistoryKey!)); // its own alias again is fine
    }

    [Fact]
    public void Set_replaces_and_empty_removes()
    {
        var all = new List<SearchAlias>();
        SearchAliases.Set(all, "ps", Ps);
        SearchAliases.Set(all, " pwsh ", Ps);
        Assert.Equal("pwsh", Assert.Single(all).Alias);
        Assert.Equal("pwsh", SearchAliases.AliasOf(all, Ps));
        SearchAliases.Set(all, "", Ps);
        Assert.Empty(all);
    }

    [Fact]
    public void Find_matches_the_whole_query_ignoring_case()
    {
        var all = new List<SearchAlias>();
        SearchAliases.Set(all, "thesis", Thesis);
        Assert.NotNull(SearchAliases.Find(all, " THESIS "));
        Assert.Null(SearchAliases.Find(all, "thes"));
        Assert.Null(SearchAliases.Find(all, "thesis draft"));
    }

    [Fact]
    public void A_folder_alias_resolves_to_a_folder_result_without_the_disk()
    {
        var all = new List<SearchAlias>();
        SearchAliases.Set(all, "thesis", Thesis);
        Assert.True(all[0].Folder);
        var item = Assert.IsType<PluginResult>(SearchAliases.Resolve(all[0]));
        Assert.Equal(@"D:\Uni\Thesis", item.LocationPath);
        Assert.Equal(SearchGroup.Folders, item.DefaultGroup);
        Assert.Equal(Thesis.HistoryKey, item.HistoryKey);
    }

    [Fact]
    public void Alias_hit_beats_an_exact_name_match()
    {
        var exact = new AppEntry { Name = "ps", Target = @"C:\other.lnk" };
        var ranked = SearchRanker.Rank(new[]
        {
            new SearchHit(exact, SearchRanker.Exact),
            new SearchHit(Ps, SearchRanker.AliasScore, Top: true),
        }, prefixed: false);
        Assert.Same(Ps, ranked[0]);
        Assert.Same(exact, ranked[1]);
    }

    [Fact]
    public void Aliases_survive_export_and_duplicates_are_dropped_on_load()
    {
        var c = new AppConfig();
        c.SearchAliases.Add(new SearchAlias { Alias = "ps", Key = "app:a", Name = "A" });
        c.SearchAliases.Add(new SearchAlias { Alias = "PS ", Key = "app:b", Name = "B" });
        c.SearchAliases.Add(new SearchAlias { Alias = " ", Key = "app:c", Name = "C" });
        string json = System.Text.Json.JsonSerializer.Serialize(c, ConfigService.Json);
        Assert.Contains("\"searchAliases\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        ConfigService.Sanitize(back);
        var a = Assert.Single(back.SearchAliases);
        Assert.Equal("app:a", a.Key);
    }
}
