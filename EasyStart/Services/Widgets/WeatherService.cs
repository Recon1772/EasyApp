using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>The last weather reading, kept in weather.json so it survives restarts and network failures.</summary>
public sealed class WeatherCache
{
    /// <summary>The city as typed in Settings.</summary>
    public string City { get; set; } = "";
    /// <summary>The place Open-Meteo matched, e.g. "London, GB".</summary>
    public string Place { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string Unit { get; set; } = "C";
    public double Temperature { get; set; }
    public double High { get; set; }
    public double Low { get; set; }
    public int Code { get; set; }
    public DateTime Fetched { get; set; }
}

/// <summary>A failure the user can fix (shown on the card), as opposed to the network being down.</summary>
public sealed class WeatherException(string message) : Exception(message);

/// <summary>
/// Weather from Open-Meteo (free, no account or key; data CC BY 4.0). Only the typed city name and
/// its coordinates are sent; no location tracking. Callers must check AllowNetwork first.
/// </summary>
public static class WeatherService
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(30);
    public const string Attribution = "Weather data by Open-Meteo.com (CC BY 4.0)";

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("EasyStart");
        return h;
    });

    private static readonly JsonSettingsFile<WeatherCache> CacheFile =
        new(Path.Combine(ConfigService.DataDir, "weather.json"), ConfigService.Json, (m, ex) => Log.Error(m, ex));

    /// <summary>The saved reading, or null when there is none yet.</summary>
    public static WeatherCache? LoadCache()
    {
        var c = CacheFile.Load(new WeatherCache());
        return c.City.Length > 0 ? c : null;
    }

    public static void SaveCache(WeatherCache c) => CacheFile.Save(c);

    /// <summary>°C, or °F where the region doesn't use metric.</summary>
    public static string PreferredUnit => RegionInfo.CurrentRegion.IsMetric ? "C" : "F";

    public static bool SameCity(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether to go online now: only with the network switch on and a city typed, and at most once per
    /// 30 minutes for the same city, counting failed attempts too. A new city or unit is fetched at once.
    /// </summary>
    public static bool ShouldFetch(bool networkAllowed, string city, string unit, WeatherCache? cache,
                                   DateTime? lastAttempt, string? lastAttemptKey, DateTime now)
    {
        if (!networkAllowed || string.IsNullOrWhiteSpace(city)) return false;
        string key = AttemptKey(city, unit);
        if (lastAttempt.HasValue && lastAttemptKey == key && now - lastAttempt.Value < RefreshEvery) return false;
        if (cache != null && SameCity(cache.City, city) && cache.Unit == unit && now - cache.Fetched < RefreshEvery) return false;
        return true;
    }

    public static string AttemptKey(string city, string unit) => city.Trim().ToLowerInvariant() + "|" + unit;

    /// <summary>Looks the city up (unless <paramref name="old"/> already has it) and reads the current weather.</summary>
    public static async Task<WeatherCache> FetchAsync(string city, string unit, WeatherCache? old)
    {
        var inv = CultureInfo.InvariantCulture;
        double lat, lon;
        string place;
        if (old != null && SameCity(old.City, city))
        {
            (lat, lon, place) = (old.Latitude, old.Longitude, old.Place);
        }
        else
        {
            using var geo = JsonDocument.Parse(await Http.Value.GetStringAsync(
                "https://geocoding-api.open-meteo.com/v1/search?count=1&format=json&name=" + Uri.EscapeDataString(city.Trim())));
            if (!geo.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
                throw new WeatherException("City not found");
            var r = results[0];
            lat = r.GetProperty("latitude").GetDouble();
            lon = r.GetProperty("longitude").GetDouble();
            place = r.GetProperty("name").GetString() ?? city;
            if (r.TryGetProperty("country_code", out var cc) && cc.GetString() is { Length: > 0 } code) place += ", " + code;
        }

        string url = "https://api.open-meteo.com/v1/forecast?latitude=" + lat.ToString(inv) + "&longitude=" + lon.ToString(inv) +
                     "&current=temperature_2m,weather_code&daily=temperature_2m_max,temperature_2m_min&forecast_days=1&timezone=auto" +
                     (unit == "F" ? "&temperature_unit=fahrenheit" : "");
        using var doc = JsonDocument.Parse(await Http.Value.GetStringAsync(url));
        var current = doc.RootElement.GetProperty("current");
        var daily = doc.RootElement.GetProperty("daily");
        return new WeatherCache
        {
            City = city.Trim(), Place = place, Latitude = lat, Longitude = lon, Unit = unit,
            Temperature = current.GetProperty("temperature_2m").GetDouble(),
            Code = current.GetProperty("weather_code").GetInt32(),
            High = daily.GetProperty("temperature_2m_max")[0].GetDouble(),
            Low = daily.GetProperty("temperature_2m_min")[0].GetDouble(),
            Fetched = DateTime.Now,
        };
    }

    /// <summary>Short Doto label for a WMO weather code.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "CLEAR",
        1 => "MOSTLY CLEAR",
        2 => "PARTLY CLOUDY",
        3 => "CLOUDY",
        45 or 48 => "FOG",
        >= 51 and <= 57 => "DRIZZLE",
        >= 61 and <= 67 => "RAIN",
        >= 71 and <= 77 => "SNOW",
        >= 80 and <= 82 => "SHOWERS",
        85 or 86 => "SNOW SHOWERS",
        >= 95 and <= 99 => "STORM",
        _ => "",
    };
}
