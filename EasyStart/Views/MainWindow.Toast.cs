using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace EasyStart.Views;

/// <summary>
/// The toast: a short line at the bottom of the menu confirming what an action did (pinned, copied,
/// theme changed) or why it failed. No animation, so it needs nothing for "Reduce animations".
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _toastTimer;

    /// <summary>Shows <paramref name="message"/> for a few seconds (longer for errors, which get the accent dot).</summary>
    public void Toast(string message, bool error = false)
    {
        if (_toastTimer == null)
        {
            _toastTimer = new DispatcherTimer();
            _toastTimer.Tick += (_, _) => HideToast();
        }
        ToastDot.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        ToastBox.Visibility = Visibility.Visible;
        EasyApp.Theme.Announcer.Say(ToastText, message); // sets the text and lets screen readers speak it
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 6 : 2.5);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>Also called when the menu hides, so an old message isn't shown next time.</summary>
    private void HideToast()
    {
        _toastTimer?.Stop();
        ToastBox.Visibility = Visibility.Collapsed;
    }

    private void Toast_Click(object sender, MouseButtonEventArgs e) => HideToast();
}
