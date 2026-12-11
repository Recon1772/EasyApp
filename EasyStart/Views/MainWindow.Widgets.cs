using System.Windows;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>The widgets row on the Home view: window height and palette commands.</summary>
public partial class MainWindow
{
    private const double BaseHeight = 620;

    /// <summary>The window grows while the widgets row is on, so the pinned grid keeps its space.</summary>
    private void UpdateHeight()
    {
        double h = _compactNow ? CompactHeight : BaseHeight + FullWidgetRowHeight();
        if (_designHeight == h) return;
        _designHeight = h;
        Height = h * _zoom;
        if (IsVisible) PositionOnActiveMonitor(); // stays anchored above the taskbar
    }

    private void MediaPrevious_Click(object sender, RoutedEventArgs e) => _vm.Widgets.Media.Previous();
    private void MediaPlayPause_Click(object sender, RoutedEventArgs e) => _vm.Widgets.Media.PlayPause();
    private void MediaNext_Click(object sender, RoutedEventArgs e) => _vm.Widgets.Media.Next();

    /// <summary>The weather card opens its settings (city, on/off) when it has no reading to show.</summary>
    private void Weather_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!_vm.Widgets.Weather.HasMessage) return;
        HideMenu(animate: false);
        App.Current.OpenSettings("widgets");
    }

    private void TimerStartPause_Click(object sender, RoutedEventArgs e) => FocusTimerService.StartPause();
    private void TimerSkip_Click(object sender, RoutedEventArgs e) => FocusTimerService.Skip();
    private void TimerReset_Click(object sender, RoutedEventArgs e) => FocusTimerService.Reset();

    private void RegisterWidgetCommands()
    {
        Reg("widgets.toggle", "Widgets row: show or hide", "Widgets", "", () =>
        {
            ConfigService.Current.ShowWidgets = !ConfigService.Current.ShowWidgets;
            ConfigService.Save();
            _vm.Widgets.Apply();
            UpdateHeight();
        }, keywords: "calendar agenda media weather cpu gpu");

        var media = _vm.Widgets.Media;
        Reg("media.playPause", "Media: play or pause", "Widgets", "", media.PlayPause, () => media.IsAvailable, "music song track resume");
        Reg("media.next", "Media: next track", "Widgets", "", media.Next, () => media.IsAvailable && media.CanNext, "music song skip");
        var timer = FocusTimerService.Timer;
        Reg("timer.startPause", "Focus timer: start, pause or resume", "Widgets", "", FocusTimerService.StartPause, keywords: "pomodoro work break session");
        Reg("timer.skip", "Focus timer: skip to the next phase", "Widgets", "", FocusTimerService.Skip, () => timer.Phase != TimerPhase.Idle, "pomodoro work break");
        Reg("timer.reset", "Focus timer: reset", "Widgets", "", FocusTimerService.Reset, () => timer.Phase != TimerPhase.Idle || timer.Rounds > 0, "pomodoro stop clear");
        Reg("media.previous", "Media: previous track", "Widgets", "", media.Previous, () => media.IsAvailable && media.CanPrevious, "music song back");
    }
}
