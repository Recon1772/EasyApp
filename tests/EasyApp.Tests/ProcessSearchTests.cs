using EasyStart.Search;

namespace EasyApp.Tests;

/// <summary>Process search ("kill chrome"): query parsing, the protected list, matching, and a real snapshot.</summary>
public class ProcessSearchTests
{
    [Theory]
    [InlineData("kill chrome", "chrome")]
    [InlineData("End  Teams ", "Teams")]
    [InlineData("kill ", "")]
    [InlineData("kill", null)]          // still typing a word
    [InlineData("killer queen", null)]  // a normal search
    [InlineData("chrome", null)]
    [InlineData("endnote", null)]
    public void ParseQuery(string query, string? expected) => Assert.Equal(expected, ProcessSearch.ParseQuery(query));

    [Theory]
    [InlineData("csrss")]
    [InlineData("LSASS")]
    [InlineData("winlogon")]
    [InlineData("svchost")]
    [InlineData("dwm")]
    [InlineData("System")]
    [InlineData("smss")]
    [InlineData("services")]
    public void CriticalProcesses_AreProtected(string name) => Assert.True(ProcessSearch.IsProtected(name));

    [Theory]
    [InlineData("chrome")]
    [InlineData("notepad")]
    [InlineData("explorer")]
    public void OrdinaryApps_AreNotProtected(string name) => Assert.False(ProcessSearch.IsProtected(name));

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", true, true)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false, false)] // no window: nothing to close politely
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_1.0\CalculatorApp.exe", true, false)]
    [InlineData(@"C:\Windows\System32\ApplicationFrameHost.exe", true, false)]
    [InlineData(null, true, false)]
    public void CanRestart(string? exe, bool hasWindow, bool expected) => Assert.Equal(expected, ProcessSearch.CanRestart(exe, hasWindow));

    [Theory]
    [InlineData(512L * 1024 * 1024, "512 MB")]
    [InlineData(1536L * 1024 * 1024, "1.5 GB")]
    [InlineData(100L, "1 MB")]
    public void FormatMemory(long bytes, string expected) =>
        Assert.Equal(expected, ProcessSearch.FormatMemory(bytes).Replace(',', '.'));

    [Fact]
    public void Match_BestNameFirst_ThenMemory()
    {
        var apps = new[]
        {
            new RunningApp("Notepad", "notepad", null, new[] { 1 }, 10, true),
            new RunningApp("Google Chrome", "chrome", null, new[] { 2, 3 }, 900, true),
            new RunningApp("Chromium helper", "chromehelper", null, new[] { 4 }, 2000, false),
        };
        Assert.Equal(new[] { "chrome", "chromehelper" }, ProcessSearch.Match(apps, "chrome").Select(a => a.ProcessName));
        // No name: everything, biggest first.
        Assert.Equal(new[] { "chromehelper", "chrome", "notepad" }, ProcessSearch.Match(apps, "").Select(a => a.ProcessName));
        Assert.Empty(ProcessSearch.Match(apps, "zzz"));
    }

    [Fact]
    public void Snapshot_NeverHasProtectedProcessesOrItself()
    {
        var apps = ProcessPlugin.Snapshot();
        Assert.NotEmpty(apps); // at least the test host's own siblings run in this session
        Assert.DoesNotContain(apps, a => ProcessSearch.IsProtected(a.ProcessName));
        Assert.DoesNotContain(apps, a => a.ProcessIds.Contains(Environment.ProcessId));
        Assert.All(apps, a => Assert.True(a.Memory >= 0));
    }

    [Fact]
    public void Plugin_IgnoresOrdinaryQueries()
    {
        var p = new ProcessPlugin();
        Assert.Empty(p.Query("chrome", false, CancellationToken.None));
        Assert.Contains(p.Query("kill zzzz-no-such-app", false, CancellationToken.None), h => h.Item.IsNotice);
    }
}
