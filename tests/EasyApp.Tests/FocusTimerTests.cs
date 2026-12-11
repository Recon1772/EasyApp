using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>The focus timer's phases, pause, skip and rounds, with times passed in.</summary>
public class FocusTimerTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 9, 0, 0);

    private static FocusTimer Make() => new() { Work = TimeSpan.FromMinutes(25), Break = TimeSpan.FromMinutes(5) };

    [Fact]
    public void Idle_ShowsWorkLength_AndHasNoEnd()
    {
        var t = Make();
        Assert.Equal(TimerPhase.Idle, t.Phase);
        Assert.Equal(TimeSpan.FromMinutes(25), t.Remaining(T0));
        Assert.Null(t.EndsAt);
        Assert.Null(t.Tick(T0.AddHours(1)));
    }

    [Fact]
    public void WorkThenBreakThenWork_CountsRounds()
    {
        var t = Make();
        t.StartPause(T0);
        Assert.Equal(T0.AddMinutes(25), t.EndsAt);
        Assert.Null(t.Tick(T0.AddMinutes(24)));
        Assert.Equal(TimerPhase.Work, t.Tick(T0.AddMinutes(25)));
        Assert.Equal(TimerPhase.Break, t.Phase);
        Assert.Equal(1, t.Rounds);
        Assert.Equal(T0.AddMinutes(30), t.EndsAt);
        Assert.Equal(TimerPhase.Break, t.Tick(T0.AddMinutes(30)));
        Assert.Equal(TimerPhase.Work, t.Phase);
        Assert.Equal(1, t.Rounds);
    }

    [Fact]
    public void Pause_KeepsTimeLeft_ResumeCarriesOn()
    {
        var t = Make();
        t.StartPause(T0);
        t.StartPause(T0.AddMinutes(10));          // pause with 15 min left
        Assert.True(t.Paused);
        Assert.Null(t.EndsAt);
        Assert.Null(t.Tick(T0.AddHours(2)));      // nothing ends while paused
        Assert.Equal(TimeSpan.FromMinutes(15), t.Remaining(T0.AddHours(2)));
        t.StartPause(T0.AddHours(2));
        Assert.Equal(T0.AddHours(2).AddMinutes(15), t.EndsAt);
    }

    [Fact]
    public void Skip_EndsThePhaseNow_AndWorkSkipCountsARound()
    {
        var t = Make();
        Assert.Equal(TimerPhase.Idle, t.Skip(T0));
        t.StartPause(T0);
        Assert.Equal(TimerPhase.Work, t.Skip(T0.AddMinutes(3)));
        Assert.Equal(TimerPhase.Break, t.Phase);
        Assert.Equal(1, t.Rounds);
        Assert.Equal(T0.AddMinutes(8), t.EndsAt);
        Assert.Equal(TimerPhase.Break, t.Skip(T0.AddMinutes(4)));
        Assert.Equal(TimerPhase.Work, t.Phase);
    }

    [Fact]
    public void Reset_GoesIdle_AndClearsRounds()
    {
        var t = Make();
        t.StartPause(T0);
        t.Skip(T0);
        t.Reset();
        Assert.Equal(TimerPhase.Idle, t.Phase);
        Assert.Equal(0, t.Rounds);
        Assert.False(t.IsRunning);
    }

    [Fact]
    public void NewLengths_ApplyFromTheNextPhase()
    {
        var t = Make();
        t.StartPause(T0);
        t.Break = TimeSpan.FromMinutes(10);
        Assert.Equal(T0.AddMinutes(25), t.EndsAt);
        t.Tick(T0.AddMinutes(25));
        Assert.Equal(T0.AddMinutes(35), t.EndsAt);
    }

    [Fact]
    public void Config_ClampsLengths_AndKnowsTheWidget()
    {
        var c = new AppConfig { FocusTimerWorkMinutes = 0, FocusTimerBreakMinutes = 500 };
        ConfigService.Sanitize(c);
        Assert.Equal(1, c.FocusTimerWorkMinutes);
        Assert.Equal(60, c.FocusTimerBreakMinutes);
        Assert.False(c.FocusTimerFocusMode);
        Assert.Contains(c.Widgets, w => w.Id == WidgetLayout.FocusTimer && w.Visible);
    }
}
