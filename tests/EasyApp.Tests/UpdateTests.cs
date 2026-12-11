using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Opt-in update check: version comparison, when to check, and reading the GitHub releases list.</summary>
public class UpdateTests
{
    private static SemVer V(string s) { Assert.True(SemVer.TryParse(s, out var v), s); return v; }

    [Theory]
    [InlineData("1.10.0", "1.9.9")]
    [InlineData("2.0.0", "1.99.99")]
    [InlineData("1.10.1", "1.10.0")]
    [InlineData("1.10.0", "1.10.0-rc.1")]
    [InlineData("1.10.0-rc.1", "1.10.0-beta.2")]
    [InlineData("1.10.0-beta.11", "1.10.0-beta.2")]
    [InlineData("1.10.0-beta.2", "1.10.0-beta")]
    [InlineData("1.10.0-beta", "1.10.0-1")]
    public void Newer_ComparesBySemverRules(string newer, string older)
    {
        Assert.True(V(newer) > V(older));
        Assert.True(V(older) < V(newer));
    }

    [Fact]
    public void Parse_IgnoresPrefixAndBuildMetadata()
    {
        Assert.Equal(V("1.10.0"), V("v1.10.0"));
        Assert.Equal(V("1.10.0"), V("1.10.0+859c5df"));
        Assert.Equal(V("1.10.0"), V("1.10"));
        Assert.Equal("1.2.3-beta.1", V("V1.2.3-beta.1+x").ToString());
        foreach (var bad in new[] { "", "latest", "1.x", "1.2.3.4", "1.2.3-", "-1.0.0" })
            Assert.False(SemVer.TryParse(bad, out _), bad);
    }

    [Fact]
    public void ShouldCheck_OnlyWithBothSwitches_AtMostOnceADay()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0);
        Assert.False(UpdateService.ShouldCheck(false, true, null, now));
        Assert.False(UpdateService.ShouldCheck(true, false, null, now));
        Assert.True(UpdateService.ShouldCheck(true, true, null, now));
        Assert.False(UpdateService.ShouldCheck(true, true, now.AddHours(-23), now));
        Assert.True(UpdateService.ShouldCheck(true, true, now.AddHours(-24), now));
        Assert.True(UpdateService.ShouldCheck(true, true, now.AddDays(2), now)); // clock moved back
    }

    private const string Releases = """
        [
          {"tag_name":"v1.12.0","draft":true,"prerelease":false,"html_url":"https://github.com/Recon1772/EasyApp/releases/tag/v1.12.0"},
          {"tag_name":"v1.11.0-beta.1","draft":false,"prerelease":true,"html_url":"https://github.com/Recon1772/EasyApp/releases/tag/v1.11.0-beta.1"},
          {"tag_name":"v1.10.0","draft":false,"prerelease":false,"html_url":"https://github.com/Recon1772/EasyApp/releases/tag/v1.10.0"},
          {"tag_name":"nightly","draft":false,"prerelease":false,"html_url":"https://github.com/x"},
          {"tag_name":"v1.9.1","draft":false,"prerelease":false,"html_url":"https://example.com/evil"}
        ]
        """;

    [Fact]
    public void PickLatest_SkipsDraftsAndNonVersions_SplitsPreReleases()
    {
        var (latest, withPre) = UpdateService.PickLatest(Releases);
        Assert.Equal("1.10.0", latest!.Version);
        Assert.Equal("https://github.com/Recon1772/EasyApp/releases/tag/v1.10.0", latest.Url);
        Assert.Equal("1.11.0-beta.1", withPre!.Version);
        Assert.Equal((null, null), UpdateService.PickLatest("[]"));
        Assert.Equal((null, null), UpdateService.PickLatest("{\"message\":\"Not Found\"}"));
    }

    [Fact]
    public void PickLatest_OnlyLinksToGitHub()
    {
        var (latest, _) = UpdateService.PickLatest("""[{"tag_name":"v2.0.0","html_url":"https://example.com/evil"}]""");
        Assert.Equal("https://github.com/Recon1772/EasyApp/releases/tag/v2.0.0", latest!.Url);
    }

    [Fact]
    public void Available_NeedsBothSwitches_NewerVersion_AndPreReleaseSetting()
    {
        var state = new UpdateState
        {
            Latest = new ReleaseInfo { Version = "1.10.0", Url = "u1" },
            LatestWithPre = new ReleaseInfo { Version = "1.11.0-beta.1", Url = "u2" },
        };
        var c = new AppConfig { AllowNetwork = true, CheckForUpdates = true };
        Assert.Equal("1.10.0", UpdateService.GetAvailable(c, state, V("1.9.1"))!.Version);
        Assert.Null(UpdateService.GetAvailable(c, state, V("1.10.0")));   // up to date: no pre-releases offered
        c.IncludePreReleases = true;
        Assert.Equal("1.11.0-beta.1", UpdateService.GetAvailable(c, state, V("1.10.0"))!.Version);
        c.AllowNetwork = false;
        Assert.Null(UpdateService.GetAvailable(c, state, V("1.0.0")));
        c.AllowNetwork = true; c.CheckForUpdates = false;
        Assert.Null(UpdateService.GetAvailable(c, state, V("1.0.0")));
    }

    [Fact]
    public void CurrentVersion_MatchesTheBuiltVersion()
    {
        if (Environment.GetEnvironmentVariable(UpdateService.FakeVersionVariable) is { Length: > 0 }) return;
        var asm = typeof(UpdateService).Assembly.GetName().Version!;
        Assert.Equal(new SemVer(asm.Major, asm.Minor, asm.Build, ""), UpdateService.CurrentVersion);
    }

    [Fact]
    public void UpdateSettings_AreOffByDefault()
    {
        var c = new AppConfig();
        Assert.False(c.CheckForUpdates);
        Assert.False(c.IncludePreReleases);
        Assert.False(c.AllowNetwork);
    }

    [Fact]
    public void Compare_IsATotalOrder_ForSorting()
    {
        string[] sorted = { "0.9.0", "1.0.0-1", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta",
                            "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0", "2.0.0", "10.0.0" };
        var shuffled = sorted.Reverse().Select(V).ToList();
        shuffled.Sort();
        Assert.Equal(sorted, shuffled.Select(v => v.ToString()));
        foreach (var s in sorted) Assert.Equal(0, V(s).CompareTo(V(s)));
    }

    [Fact]
    public void Parse_TrimsSpaces_RejectsSignsOverflowAndJunk()
    {
        Assert.Equal(V("2.3.0"), V("  v2.3.0 \n"));
        Assert.Equal(V("2.0.0"), V("2"));
        foreach (var bad in new[] { null, "  ", "v", "1..2", "1.2.", "+1.2.3", "1.-2.3", "1.2.3 beta", "99999999999.0.0", "1.2.3-+x" })
            Assert.False(SemVer.TryParse(bad, out _), bad ?? "null");
    }

    [Fact]
    public void Available_OnlyWhenStrictlyNewerThanThisBuild()
    {
        var c = new AppConfig { AllowNetwork = true, CheckForUpdates = true };
        var s = new UpdateState { Latest = new ReleaseInfo { Version = "2.3.0", Url = "https://github.com/x" } };
        Assert.NotNull(UpdateService.GetAvailable(c, s, V("2.2.1")));
        Assert.NotNull(UpdateService.GetAvailable(c, s, V("2.3.0-rc.1")));     // the release beats its own pre-release
        Assert.Null(UpdateService.GetAvailable(c, s, V("2.3.0")));             // same version
        Assert.Null(UpdateService.GetAvailable(c, s, V("2.4.0")));             // running a newer build
        s.Latest.Version = "garbage";
        Assert.Null(UpdateService.GetAvailable(c, s, V("1.0.0")));
    }

    [Fact]
    public void PickLatest_EmptyOrNonArray_GivesNothing()
    {
        Assert.Equal((null, null), UpdateService.PickLatest("[]"));
        Assert.Equal((null, null), UpdateService.PickLatest("{\"message\":\"Not Found\"}"));
    }
}
