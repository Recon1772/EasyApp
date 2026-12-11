using System.Windows.Threading;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>
/// The focus timer card: time left, phase, rounds, start/pause and skip. The timer itself
/// (<see cref="FocusTimerService"/>) keeps running while the menu is closed; this card only redraws
/// every second while the menu is open.
/// </summary>
public sealed class FocusTimerWidget : Widget
{
    private DispatcherTimer? _tick;

    public override string Id => WidgetLayout.FocusTimer;

    private static FocusTimer T => FocusTimerService.Timer;

    public string TimeText
    {
        get
        {
            var left = T.Remaining(DateTime.Now);
            int seconds = (int)Math.Ceiling(left.TotalSeconds);
            return $"{seconds / 60:00}:{seconds % 60:00}";
        }
    }

    public string PhaseText => T.Phase switch
    {
        TimerPhase.Work => (T.Paused ? "PAUSED · " : "WORK · ") + $"ROUND {T.Rounds + 1}",
        TimerPhase.Break => (T.Paused ? "PAUSED · " : "BREAK · ") + $"{T.Rounds} DONE",
        _ => T.Rounds > 0 ? $"{T.Rounds} DONE" : "FOCUS",
    };

    public bool IsBreak => T.Phase == TimerPhase.Break;
    public bool CanSkip => T.Phase != TimerPhase.Idle;
    public bool CanReset => T.Phase != TimerPhase.Idle || T.Rounds > 0;
    public string StartGlyph => T.IsRunning ? "" : ""; // pause / play
    public string StartName => T.IsRunning ? "Pause" : T.Phase == TimerPhase.Idle ? "Start" : "Resume";

    public override void Open()
    {
        FocusTimerService.Changed += Refresh;
        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => OnPropertyChanged(nameof(TimeText));
        _tick.Start();
        Refresh();
    }

    public override void Close()
    {
        FocusTimerService.Changed -= Refresh;
        _tick?.Stop();
        _tick = null;
    }

    private void Refresh()
    {
        foreach (var p in new[] { nameof(TimeText), nameof(PhaseText), nameof(IsBreak), nameof(CanSkip), nameof(CanReset), nameof(StartGlyph), nameof(StartName) })
            OnPropertyChanged(p);
    }
}
