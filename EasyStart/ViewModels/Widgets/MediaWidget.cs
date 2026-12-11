using System.Windows;
using System.Windows.Media;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>What's playing, with previous / play-pause / next. Hidden while nothing is playing or paused.</summary>
public sealed class MediaWidget : Widget
{
    private NowPlaying? _now;
    private bool _open, _reading, _readAgain;

    public MediaWidget() => IsAvailable = false; // shown once a track is found

    public override string Id => WidgetLayout.Media;

    public string Title => _now?.Title ?? "";
    public string Artist => _now?.Artist ?? "";
    public bool HasArtist => Artist.Length > 0;
    public ImageSource? Art => _now?.Art;
    public bool HasArt => _now?.Art != null;
    public bool CanPrevious => _now?.CanPrevious == true;
    public bool CanNext => _now?.CanNext == true;
    /// <summary>Pause while playing, play while paused (Segoe Fluent Icons).</summary>
    public string PlayGlyph => _now?.Playing == true ? "" : "";

    public override void Open()
    {
        _open = true;
        MediaService.Changed += OnChanged;
        MediaService.Start(); // raises Changed once it has the current session
    }

    public override void Close()
    {
        _open = false;
        MediaService.Changed -= OnChanged;
        MediaService.Stop();
    }

    public void PlayPause() => MediaService.PlayPause();
    public void Next() => MediaService.Next();
    public void Previous() => MediaService.Previous();

    /// <summary>Changes come in bursts (track + state + art); read once, then once more if more arrived meanwhile.</summary>
    private void OnChanged() => Application.Current?.Dispatcher.BeginInvoke(Read);

    private void Read()
    {
        if (!_open) return;
        if (_reading) { _readAgain = true; return; }
        _reading = true;
        Task.Run(MediaService.ReadAsync).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _reading = false;
            Show(t.IsCompletedSuccessfully ? t.Result : null);
            if (_readAgain) { _readAgain = false; Read(); }
        }), TaskScheduler.Default);
    }

    private void Show(NowPlaying? now)
    {
        _now = now;
        foreach (var p in new[] { nameof(Title), nameof(Artist), nameof(HasArtist), nameof(Art), nameof(HasArt), nameof(CanPrevious), nameof(CanNext), nameof(PlayGlyph) })
            OnPropertyChanged(p);
        IsAvailable = now != null;
    }
}
