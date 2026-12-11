using EasyStart.Services.QuickToggles;

namespace EasyApp.Tests;

/// <summary>Per-app volume mixer: which sessions show, names, and output switching order.</summary>
public class AudioMixerTests
{
    [Fact]
    public void Group_KeepsPlayingApps_OnePerProcess()
    {
        var sessions = new[]
        {
            new SessionInfo(100, false, true, ""),             // chrome tab 1
            new SessionInfo(0, true, true, "@%SystemRoot%\\System32\\AudioSrv.Dll,-202"), // system sounds
            new SessionInfo(200, false, false, "Spotify"),     // paused: not playing
            new SessionInfo(100, false, true, "Chrome audio"),  // chrome tab 2
            new SessionInfo(300, false, true, null),
        };
        var groups = AudioMixer.Group(sessions);
        Assert.Equal(new uint[] { 100, 300 }, groups.Select(g => g.ProcessId));
        Assert.Equal(new[] { 0, 3 }, groups[0].SessionIndexes);
        Assert.Equal("Chrome audio", groups[0].DisplayName); // first real name of the group
        Assert.Null(groups[1].DisplayName);
    }

    [Fact]
    public void Group_LeavesOutSessionsWithoutOneProcess()
    {
        Assert.Empty(AudioMixer.Group(new[] { new SessionInfo(0, false, true, "Shared") }));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("@%SystemRoot%\\x.dll,-5", null)]
    [InlineData(" Discord ", "Discord")]
    public void CleanName(string? raw, string? expected) => Assert.Equal(expected, AudioMixer.CleanName(raw));

    [Fact]
    public void Next_WrapsRoundAndNeedsTwoDevices()
    {
        var a = new OutputDevice("a", "Speakers", false);
        var b = new OutputDevice("b", "Headphones", true);
        var c = new OutputDevice("c", "Monitor", false);
        Assert.Equal(c, AudioMixer.Next(new[] { a, b, c }));
        Assert.Equal(a, AudioMixer.Next(new[] { a, c with { IsDefault = true } }));
        Assert.Null(AudioMixer.Next(new[] { a with { IsDefault = true } }));
        Assert.Equal(a, AudioMixer.Next(new[] { a, c })); // no default known: first one
    }

    [Fact]
    public void RealDevicesAndSessions_ReadWithoutErrors()
    {
        // Read-only: lists what this PC has (nothing on a build server) and lets go of it.
        var outputs = AudioMixerService.Outputs();
        Assert.True(outputs.Count(o => o.IsDefault) <= 1);
        Assert.All(outputs, o => Assert.False(string.IsNullOrEmpty(o.Name)));
        foreach (var s in AudioMixerService.Sessions())
        {
            Assert.InRange(s.Level, 0, 100);
            s.Release();
        }
    }
}
