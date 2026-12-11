using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>A semantic version (major.minor.patch[-pre][+build]); build metadata is ignored.</summary>
public readonly record struct SemVer(int Major, int Minor, int Patch, string Pre) : IComparable<SemVer>
{
    public bool IsPreRelease => Pre.Length > 0;

    /// <summary>Parses "1.2.3", "v1.2.3-beta.1" or "1.2.3+abc". Missing minor/patch count as 0.</summary>
    public static bool TryParse(string? text, out SemVer v)
    {
        v = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        string pre = "";
        int dash = s.IndexOf('-');
        if (dash >= 0) { pre = s[(dash + 1)..]; s = s[..dash]; if (pre.Length == 0) return false; }
        var parts = s.Split('.');
        if (parts.Length is < 1 or > 3) return false;
        var nums = new int[3];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, null, out nums[i])) return false;
        v = new SemVer(nums[0], nums[1], nums[2], pre);
        return true;
    }

    /// <summary>Semver precedence: numbers first; a pre-release is lower than its release; pre parts compare dot by dot.</summary>
    public int CompareTo(SemVer o)
    {
        int c = Major.CompareTo(o.Major);
        if (c == 0) c = Minor.CompareTo(o.Minor);
        if (c == 0) c = Patch.CompareTo(o.Patch);
        if (c != 0) return c;
        if (Pre == o.Pre) return 0;
        if (Pre.Length == 0) return 1;
        if (o.Pre.Length == 0) return -1;
        var a = Pre.Split('.');
        var b = o.Pre.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool an = int.TryParse(a[i], out int ai), bn = int.TryParse(b[i], out int bi);
            c = an && bn ? ai.CompareTo(bi) : an ? -1 : bn ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (IsPreRelease ? "-" + Pre : "");
}

/// <summary>A release found on GitHub.</summary>
public sealed class ReleaseInfo
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>The last check, kept in update.json. Both the newest release and the newest pre-release are kept,
/// so switching "Include pre-releases" takes effect without going online again.</summary>
public sealed class UpdateState
{
    /// <summary>Last attempt, successful or not.</summary>
    public DateTime? LastCheck { get; set; }
    public ReleaseInfo? Latest { get; set; }
    public ReleaseInfo? LatestWithPre { get; set; }
}

/// <summary>
/// Opt-in update check against the GitHub releases API. Only runs while both "Check for updates" and
/// "Allow network features" are on; at most once a day (failures count), plus "Check for updates now".
/// It only reports: nothing is downloaded or installed.
/// </summary>
public static class UpdateService
{
    public const string Repo = "Recon1772/EasyApp";
    public static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    /// <summary>Set this environment variable (e.g. "1.0.0") to pretend to be another version when testing the check.</summary>
    public const string FakeVersionVariable = "EASYSTART_FAKE_VERSION";

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("EasyStart");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    });

    private static readonly JsonSettingsFile<UpdateState> StateFile =
        new(Path.Combine(ConfigService.DataDir, "update.json"), ConfigService.Json, (m, ex) => Log.Error(m, ex));

    private static UpdateState? _state;
    private static bool _checking;

    /// <summary>Raised on the UI thread after a check changes what <see cref="Available"/> returns.</summary>
    public static event Action? Changed;

    public static UpdateState State => _state ??= StateFile.Load(new UpdateState());

    /// <summary>The running version (or the fake one from <see cref="FakeVersionVariable"/>).</summary>
    public static SemVer CurrentVersion
    {
        get
        {
            string? text = Environment.GetEnvironmentVariable(FakeVersionVariable);
            if (string.IsNullOrWhiteSpace(text))
                text = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return SemVer.TryParse(text, out var v) ? v : default;
        }
    }

    public static bool IsEnabled(AppConfig c) => c.CheckForUpdates && c.AllowNetwork;

    /// <summary>The newer release to show (dot, version, link), or null.</summary>
    public static ReleaseInfo? Available => GetAvailable(ConfigService.Current, State, CurrentVersion);

    public static ReleaseInfo? GetAvailable(AppConfig c, UpdateState s, SemVer current)
    {
        if (!IsEnabled(c)) return null;
        var r = c.IncludePreReleases ? s.LatestWithPre : s.Latest;
        return r != null && SemVer.TryParse(r.Version, out var v) && v > current ? r : null;
    }

    public static bool ShouldCheck(bool checkForUpdates, bool allowNetwork, DateTime? lastCheck, DateTime now) =>
        checkForUpdates && allowNetwork && (lastCheck is not { } last || now - last >= CheckEvery || last > now);

    /// <summary>
    /// Picks the newest stable release and the newest release including pre-releases from the API's
    /// /releases JSON. Drafts and tags that are not versions are skipped.
    /// </summary>
    public static (ReleaseInfo? Latest, ReleaseInfo? LatestWithPre) PickLatest(string json)
    {
        (SemVer v, ReleaseInfo r)? stable = null, any = null;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return (null, null);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;
            if (!e.TryGetProperty("tag_name", out var tag) || !SemVer.TryParse(tag.GetString(), out var v)) continue;
            bool markedPre = e.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
            var info = new ReleaseInfo
            {
                Version = v.ToString(),
                Url = e.TryGetProperty("html_url", out var u) && u.GetString() is { } url && url.StartsWith("https://github.com/")
                    ? url : $"https://github.com/{Repo}/releases/tag/{tag.GetString()}",
            };
            if (any == null || v > any.Value.v) any = (v, info);
            if (!markedPre && !v.IsPreRelease && (stable == null || v > stable.Value.v)) stable = (v, info);
        }
        return (stable?.r, any?.r);
    }

    /// <summary>Checks in the background when it is on and a day has passed. Silent on failure.</summary>
    public static void CheckIfDue()
    {
        var c = ConfigService.Current;
        if (_checking || !ShouldCheck(c.CheckForUpdates, c.AllowNetwork, State.LastCheck, DateTime.Now)) return;
        _ = CheckAsync();
    }

    /// <summary>
    /// Checks now (ignores the daily limit, not the switches). Returns false when the check could not run
    /// or GitHub could not be reached. Call from the UI thread.
    /// </summary>
    public static async Task<bool> CheckAsync()
    {
        if (_checking || !IsEnabled(ConfigService.Current)) return false;
        _checking = true;
        var before = Available?.Version;
        try
        {
            State.LastCheck = DateTime.Now;   // failures count too, so a dead network is tried once a day
            string json = await Task.Run(() => Http.Value.GetStringAsync($"https://api.github.com/repos/{Repo}/releases?per_page=20"));
            (State.Latest, State.LatestWithPre) = PickLatest(json);
            Log.Info($"Update check: newest {State.Latest?.Version ?? "none"}, with pre-releases {State.LatestWithPre?.Version ?? "none"}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Update check failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            StateFile.Save(State);
            _checking = false;
            if (Available?.Version != before) Changed?.Invoke();
        }
    }
}
