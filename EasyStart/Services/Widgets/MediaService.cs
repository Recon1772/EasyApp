using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace EasyStart.Services;

public sealed record NowPlaying(string Title, string Artist, bool Playing, ImageSource? Art, bool CanPrevious, bool CanNext);

/// <summary>
/// What's playing, through Windows' system media controls (the same source as the volume flyout).
/// Change events are only subscribed between <see cref="Start"/> and <see cref="Stop"/>, i.e. while the menu is open.
/// </summary>
public static class MediaService
{
    private static readonly object Gate = new();
    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static GlobalSystemMediaTransportControlsSession? _session;
    private static bool _wanted;
    private static string _artKey = "";
    private static ImageSource? _art;

    /// <summary>Something changed (track, play state, app). Raised on a worker thread.</summary>
    public static event Action? Changed;

    /// <summary>Starts watching. Safe to call from the UI thread; the WinRT work runs on a worker.</summary>
    public static void Start()
    {
        lock (Gate) _wanted = true;
        Task.Run(async () =>
        {
            try
            {
                var m = _manager ?? await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                lock (Gate)
                {
                    _manager = m;
                    if (!_wanted) return; // the menu closed while the manager was loading
                    m.CurrentSessionChanged -= OnSessionChanged;
                    m.CurrentSessionChanged += OnSessionChanged;
                    Attach(m.GetCurrentSession());
                }
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Warn($"Media controls not available: {ex.Message}");
                lock (Gate) Forget();
            }
        });
    }

    /// <summary>Stops watching: no more events reach EasyStart until the next Start.</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            _wanted = false;
            try
            {
                if (_manager != null) _manager.CurrentSessionChanged -= OnSessionChanged;
                Attach(null);
            }
            catch (Exception ex)
            {
                // Seen right after sleep: Windows' media objects were gone, so there is nothing left to unsubscribe.
                Log.Warn($"Media controls were lost; connecting again at the next open ({ex.GetType().Name}: {ex.Message})");
                Forget();
            }
        }
    }

    /// <summary>Drops Windows' media objects (call inside Gate), so the next <see cref="Start"/> asks for new ones.</summary>
    private static void Forget()
    {
        _session = null;
        _manager = null;
    }

    private static void OnSessionChanged(GlobalSystemMediaTransportControlsSessionManager m, CurrentSessionChangedEventArgs e)
    {
        lock (Gate)
        {
            try { if (_wanted) Attach(m.GetCurrentSession()); }
            catch (Exception ex)
            {
                Log.Warn($"Media controls were lost; connecting again at the next open ({ex.GetType().Name}: {ex.Message})");
                Forget();
            }
        }
        Changed?.Invoke();
    }

    private static void Attach(GlobalSystemMediaTransportControlsSession? s)
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnMediaChanged;
            _session.PlaybackInfoChanged -= OnPlaybackChanged;
        }
        _session = s;
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnMediaChanged;
            _session.PlaybackInfoChanged += OnPlaybackChanged;
        }
    }

    private static void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => Changed?.Invoke();
    private static void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Changed?.Invoke();

    /// <summary>The current track, or null when nothing is playing or paused.</summary>
    public static async Task<NowPlaying?> ReadAsync()
    {
        GlobalSystemMediaTransportControlsSession? s;
        lock (Gate) s = _session;
        if (s == null) return null;
        try
        {
            var info = s.GetPlaybackInfo();
            var status = info.PlaybackStatus;
            if (status is not (GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                            or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)) return null;
            var p = await s.TryGetMediaPropertiesAsync();
            if (p == null || string.IsNullOrWhiteSpace(p.Title)) return null;
            string artist = string.IsNullOrWhiteSpace(p.Artist) ? p.AlbumArtist ?? "" : p.Artist;
            return new NowPlaying(p.Title.Trim(), artist.Trim(), status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                await ArtAsync(p, s.SourceAppUserModelId), info.Controls.IsPreviousEnabled, info.Controls.IsNextEnabled);
        }
        catch (Exception ex)
        {
            Log.Warn($"Reading media info failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Album art decoded at 64 px; only the current track's picture is kept.</summary>
    private static async Task<ImageSource?> ArtAsync(GlobalSystemMediaTransportControlsSessionMediaProperties p, string app)
    {
        string key = app + "|" + p.Title + "|" + p.Artist + "|" + p.AlbumTitle;
        if (key == _artKey) return _art;
        ImageSource? art = null;
        if (p.Thumbnail != null)
        {
            try
            {
                using var ras = await p.Thumbnail.OpenReadAsync();
                using var src = ras.AsStreamForRead();
                var ms = new MemoryStream();
                await src.CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 64;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                art = bmp;
            }
            catch (Exception ex) { Log.Info($"No album art: {ex.Message}"); }
        }
        _artKey = key;
        _art = art;
        return art;
    }

    public static void PlayPause() => Control(s => s.TryTogglePlayPauseAsync().AsTask());
    public static void Next() => Control(s => s.TrySkipNextAsync().AsTask());
    public static void Previous() => Control(s => s.TrySkipPreviousAsync().AsTask());

    private static void Control(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        GlobalSystemMediaTransportControlsSession? s;
        lock (Gate) s = _session;
        if (s == null) return;
        Task.Run(async () =>
        {
            try { await action(s); }
            catch (Exception ex) { Log.Warn($"Media control failed: {ex.Message}"); }
        });
    }
}
