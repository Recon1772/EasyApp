using System.Globalization;
using System.Windows;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>
/// Opt-in weather for a typed city. Goes online only while "Allow network features" is on, only when the
/// menu opens, and at most every 30 minutes. If that fails, the last reading stays with its time.
/// </summary>
public sealed class WeatherWidget : Widget
{
    private WeatherCache? _cache;
    private bool _cacheLoaded, _fetching, _failed;
    private string _message = "", _failText = "";
    private DateTime? _lastAttempt;
    private string? _lastAttemptKey;

    public override string Id => WidgetLayout.Weather;

    public bool HasReading => _cache != null && _message.Length == 0;
    /// <summary>Why there is no reading (network off, no city, city not found, loading).</summary>
    public string Message => _message;
    public bool HasMessage => _message.Length > 0;
    public string Temperature => _cache == null ? "" : Math.Round(_cache.Temperature).ToString(CultureInfo.CurrentCulture) + "°";
    public string Condition => _cache == null ? "" : WeatherService.Describe(_cache.Code);
    public string Place => _cache?.Place ?? "";
    public string HighLow => _cache == null ? "" : $"H {Math.Round(_cache.High)}°  L {Math.Round(_cache.Low)}°";
    /// <summary>When the shown reading was taken; marked OFFLINE when the last try failed.</summary>
    public string Updated
    {
        get
        {
            if (_cache == null) return "";
            var culture = CultureInfo.CurrentCulture;
            var f = _cache.Fetched;
            string time = f.ToString(culture.DateTimeFormat.ShortTimePattern.Contains('h') ? "h:mm" : "HH:mm", culture);
            if (f.Date != DateTime.Today) time = f.ToString("ddd", culture).ToUpper(culture) + " " + time;
            return (_failed ? "OFFLINE · " : "") + time;
        }
    }
    public string Tip => WeatherService.Attribution + (_cache == null ? "" : $"\nUpdated {_cache.Fetched.ToString("g", CultureInfo.CurrentCulture)}");

    public override void Open()
    {
        var c = ConfigService.Current;
        string city = c.WeatherCity.Trim();
        string unit = WeatherService.PreferredUnit;
        if (!_cacheLoaded) { _cache = WeatherService.LoadCache(); _cacheLoaded = true; }
        if (_cache != null && !WeatherService.SameCity(_cache.City, city)) { _cache = null; _failed = false; }

        if (!c.AllowNetwork) Show("Turn on network features in Settings to use weather");
        else if (city.Length == 0) Show("Type a city in Settings > Widgets");
        else if (_cache == null && _lastAttemptKey == WeatherService.AttemptKey(city, unit) && _failed) Show(_failText);
        else Show(_cache == null ? "Loading…" : "");

        if (_fetching || !WeatherService.ShouldFetch(c.AllowNetwork, city, unit, _cache, _lastAttempt, _lastAttemptKey, DateTime.Now)) return;
        _fetching = true;
        _lastAttempt = DateTime.Now;
        _lastAttemptKey = WeatherService.AttemptKey(city, unit);
        var old = _cache;
        Task.Run(() => WeatherService.FetchAsync(city, unit, old)).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _fetching = false;
            if (t.IsCompletedSuccessfully)
            {
                _cache = t.Result;
                _failed = false;
                WeatherService.SaveCache(_cache);
                Show("");
                return;
            }
            var ex = t.Exception?.GetBaseException();
            _failed = true;
            _failText = ex is WeatherException w ? w.Message : "Weather unavailable (offline?)";
            Log.Info($"Weather update failed: {ex?.Message}");
            Show(_cache == null ? _failText : ""); // keep showing the last reading, marked OFFLINE
        }), TaskScheduler.Default);
    }


    private void Show(string message)
    {
        _message = message;
        foreach (var p in new[] { nameof(HasReading), nameof(Message), nameof(HasMessage), nameof(Temperature), nameof(Condition),
                                  nameof(Place), nameof(HighLow), nameof(Updated), nameof(Tip) })
            OnPropertyChanged(p);
    }
}
