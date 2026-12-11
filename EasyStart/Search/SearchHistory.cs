using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Search;

/// <summary>
/// Learned ranking: how often and how recently each result was picked from search (frecency).
/// Kept in config.json ("searchHistory"), so it travels with settings export; never sent anywhere.
/// Each pick adds 1 and the total halves every <see cref="HalfLifeDays"/> days.
/// </summary>
public static class SearchHistory
{
    public const double HalfLifeDays = 14;
    public const int MaxEntries = 500;
    /// <summary>The most a match score can grow from frecency (an exact name match still wins).</summary>
    public const int MaxBoost = 150;
    /// <summary>Frecency from which a good match (prefix or word start) becomes the Top result.</summary>
    public const double TopFrecency = 3;

    public static double Frecency(SearchUse use, DateTime now) =>
        use.Count * Math.Pow(0.5, Math.Max(0, (now - use.LastUsed).TotalDays) / HalfLifeDays);

    public static int Boost(double frecency) =>
        frecency <= 0 ? 0 : (int)Math.Min(MaxBoost, Math.Round(60 * Math.Log(1 + frecency)));

    /// <summary>Adds one pick; drops the weakest entries past <see cref="MaxEntries"/>.</summary>
    public static void Record(Dictionary<string, SearchUse> map, string key, DateTime now)
    {
        double current = map.TryGetValue(key, out var old) ? Frecency(old, now) : 0;
        map[key] = new SearchUse { Count = current + 1, LastUsed = now };
        if (map.Count <= MaxEntries) return;
        foreach (var k in map.OrderBy(kv => Frecency(kv.Value, now)).Take(map.Count - MaxEntries).Select(kv => kv.Key).ToList())
            map.Remove(k);
    }

    /// <summary>The frecency of an item in the user's history (0 when it has none).</summary>
    public static double Of(LaunchItem item)
    {
        string? key = item.HistoryKey;
        return key != null && ConfigService.Current.SearchHistory.TryGetValue(key, out var use) ? Frecency(use, DateTime.UtcNow) : 0;
    }

    /// <summary>Remembers a pick from the search results. Safe mode learns nothing (it never writes config).</summary>
    public static void Picked(LaunchItem item)
    {
        if (SafeMode.IsOn || item.HistoryKey is not { } key) return;
        Record(ConfigService.Current.SearchHistory, key, DateTime.UtcNow);
        ConfigService.Save();
    }

    public static void Reset()
    {
        ConfigService.Current.SearchHistory.Clear();
        ConfigService.Save();
    }
}
