using System.Windows.Threading;
using EasyStart.Services.QuickToggles;

namespace EasyStart.Services;

public enum TimerPhase { Idle, Work, Break }

/// <summary>
/// Pomodoro-style timer state: work and break phases that follow each other, pause, skip and a count
/// of finished work rounds. Times come from the caller, so it is plain to test. Not saved.
/// </summary>
public sealed class FocusTimer
{
    private DateTime _endsAt;
    private TimeSpan _left;

    public TimeSpan Work { get; set; } = TimeSpan.FromMinutes(25);
    public TimeSpan Break { get; set; } = TimeSpan.FromMinutes(5);

    public TimerPhase Phase { get; private set; } = TimerPhase.Idle;
    public bool Paused { get; private set; }
    /// <summary>Work phases finished (by time or by Skip) since the last reset.</summary>
    public int Rounds { get; private set; }

    public bool IsRunning => Phase != TimerPhase.Idle && !Paused;

    /// <summary>When the running phase ends; null while idle or paused.</summary>
    public DateTime? EndsAt => IsRunning ? _endsAt : null;

    public TimeSpan Remaining(DateTime now) => Phase == TimerPhase.Idle ? Work
        : Paused ? _left
        : _endsAt > now ? _endsAt - now : TimeSpan.Zero;

    /// <summary>Idle → starts work; running → pauses; paused → carries on.</summary>
    public void StartPause(DateTime now)
    {
        if (Phase == TimerPhase.Idle) Begin(TimerPhase.Work, now);
        else if (Paused) { Paused = false; _endsAt = now + _left; }
        else { _left = Remaining(now); Paused = true; }
    }

    /// <summary>Ends the current phase now and starts the next. Returns the phase that ended.</summary>
    public TimerPhase Skip(DateTime now)
    {
        var ended = Phase;
        if (Phase == TimerPhase.Idle) return ended;
        Advance(now);
        return ended;
    }

    /// <summary>Moves on when the running phase's time is up. Returns the phase that ended, or null.</summary>
    public TimerPhase? Tick(DateTime now)
    {
        if (!IsRunning || now < _endsAt) return null;
        var ended = Phase;
        Advance(now);
        return ended;
    }

    public void Reset()
    {
        Phase = TimerPhase.Idle;
        Paused = false;
        Rounds = 0;
    }

    private void Advance(DateTime now)
    {
        if (Phase == TimerPhase.Work) { Rounds++; Begin(TimerPhase.Break, now); }
        else Begin(TimerPhase.Work, now);
    }

    private void Begin(TimerPhase phase, DateTime now)
    {
        Phase = phase;
        Paused = false;
        _endsAt = now + (phase == TimerPhase.Work ? Work : Break);
    }
}

/// <summary>
/// The one focus timer (UI thread). While a phase runs, a single timer is set for its end, so nothing
/// polls in the background; the widget shows seconds only while the menu is open. At each phase end a
/// quiet notification (no sound, respects Do not disturb), and optionally focus mode on for work and
/// off for breaks.
/// </summary>
public static class FocusTimerService
{
    public static readonly FocusTimer Timer = new();
    private static DispatcherTimer? _end;
    private static bool _focusOn; // focus mode we turned on, so we only turn off our own

    /// <summary>Raised on the UI thread when the phase, pause or round count changes.</summary>
    public static event Action? Changed;

    /// <summary>Shows a notification (title, text); set by the app to the tray icon.</summary>
    public static Action<string, string>? Notify { get; set; }

    public static void StartPause()
    {
        ApplyLengths();
        var before = Timer.Phase;
        Timer.StartPause(DateTime.Now);
        if (before == TimerPhase.Idle) SetFocus(true);
        Update();
    }

    public static void Skip()
    {
        var ended = Timer.Skip(DateTime.Now);
        if (ended == TimerPhase.Idle) return;
        PhaseChanged();
    }

    public static void Reset()
    {
        Timer.Reset();
        SetFocus(false);
        Update();
    }

    /// <summary>New lengths from Settings apply from the next phase.</summary>
    public static void ApplyLengths()
    {
        var c = ConfigService.Current;
        Timer.Work = TimeSpan.FromMinutes(c.FocusTimerWorkMinutes);
        Timer.Break = TimeSpan.FromMinutes(c.FocusTimerBreakMinutes);
    }

    private static void Ended()
    {
        var ended = Timer.Tick(DateTime.Now);
        if (ended == null) { Update(); return; } // woke early (clock change): set the timer again
        Notify?.Invoke(ended == TimerPhase.Work ? "Time for a break" : "Break over",
            ended == TimerPhase.Work
                ? $"Round {Timer.Rounds} done. Break for {Timer.Break.TotalMinutes:0} minutes."
                : $"Back to work for {Timer.Work.TotalMinutes:0} minutes.");
        PhaseChanged();
    }

    private static void PhaseChanged()
    {
        ApplyLengths();
        SetFocus(Timer.Phase == TimerPhase.Work);
        Update();
    }

    private static void Update()
    {
        _end?.Stop();
        if (Timer.EndsAt is { } at)
        {
            _end ??= new DispatcherTimer();
            _end.Tick -= OnEnd;
            _end.Tick += OnEnd;
            var wait = at - DateTime.Now;
            _end.Interval = wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(1);
            _end.Start();
        }
        Changed?.Invoke();
    }

    private static void OnEnd(object? sender, EventArgs e)
    {
        _end?.Stop();
        Ended();
    }

    private static void SetFocus(bool on)
    {
        if (on && !ConfigService.Current.FocusTimerFocusMode) return;
        if (!on && !_focusOn) return;
        _focusOn = on;
        // The focus API is loaded on a worker the first time (see RadioService).
        Task.Run(async () =>
        {
            await RadioService.StartAsync();
            if (RadioService.FocusOn is { } now && now != on) RadioService.SetFocus(on);
        });
    }
}
