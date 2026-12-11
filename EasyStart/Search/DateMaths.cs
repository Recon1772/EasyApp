using System.Globalization;
using System.Text.RegularExpressions;

namespace EasyStart.Search;

/// <summary>
/// Small date sums typed in the search box:
/// "today + 45 days", "1 Jan 2027 - 2 weeks", "days until 31 March", "days since 2024-05-01",
/// "1 Jan 2027 - today", "days between 1 May and 1 June", "3 weeks from tomorrow", "10 days ago".
/// Dates: today/tomorrow/yesterday, 2027-03-31, 31 March [2027], March 31[, 2027], 31/03/2027 (in the
/// culture's day/month order). A date without a year is its next occurrence.
/// </summary>
public static class DateMaths
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Unit = @"(?:days?|d|weeks?|wks?|w|months?|mos?|years?|yrs?|y)";
    private static readonly Regex Offsets = new($@"^(?<date>.+?)(?<ops>(?:\s*[+-]\s*\d{{1,5}}\s*{Unit}\b)+)$", Opt);
    private static readonly Regex OneOffset = new($@"([+-])\s*(\d{{1,5}})\s*({Unit})\b", Opt);
    private static readonly Regex Until = new(@"^(?:how many\s+)?days\s+(?:until|till|til|to)\s+(.+)$", Opt);
    private static readonly Regex Since = new(@"^(?:how many\s+)?days\s+since\s+(.+)$", Opt);
    private static readonly Regex Between = new(@"^(?:how many\s+)?days\s+between\s+(.+?)\s+and\s+(.+)$", Opt);
    private static readonly Regex Relative = new($@"^(\d{{1,5}})\s*({Unit})\s+(from|after|before)\s+(.+)$", Opt);
    private static readonly Regex Ago = new($@"^(\d{{1,5}})\s*({Unit})\s+ago$", Opt);
    private static readonly Regex Ordinal = new(@"\b(\d{1,2})(?:st|nd|rd|th)\b", Opt);

    /// <summary>The answer to show and the text Enter copies, or false when the text isn't a date sum.</summary>
    public static bool TryEvaluate(string text, DateTime today, CultureInfo culture, out string answer, out string copy)
    {
        answer = copy = "";
        text = Regex.Replace(text.Trim(), @"\s+", " ");
        if (text.Length < 5) return false;
        today = today.Date;
        Match m;

        if ((m = Until.Match(text)).Success && TryDate(m.Groups[1].Value, today, culture, out var target))
        {
            int n = (target - today).Days;
            copy = Math.Abs(n).ToString(culture);
            answer = n >= 0 ? $"{Days(n, culture)} until {Long(target, culture)}" : $"{Long(target, culture)} was {Days(-n, culture)} ago";
            return true;
        }
        if ((m = Since.Match(text)).Success && TryDate(m.Groups[1].Value, today, culture, out var from, preferPast: true))
        {
            int n = (today - from).Days;
            copy = n.ToString(culture);
            answer = $"{Days(n, culture)} since {Long(from, culture)}";
            return true;
        }
        if ((m = Between.Match(text)).Success && TryDate(m.Groups[1].Value, today, culture, out var a) && TryDate(m.Groups[2].Value, today, culture, out var b))
        {
            int n = Math.Abs((b - a).Days);
            copy = n.ToString(culture);
            answer = WithWeeks(n, culture);
            return true;
        }
        if ((m = Ago.Match(text)).Success && TryAdd(today, "-", m.Groups[1].Value, m.Groups[2].Value, out var ago))
            return DateAnswer(ago, culture, out answer, out copy);
        if ((m = Relative.Match(text)).Success && TryDate(m.Groups[4].Value, today, culture, out var start)
            && TryAdd(start, m.Groups[3].Value.Equals("before", StringComparison.OrdinalIgnoreCase) ? "-" : "+", m.Groups[1].Value, m.Groups[2].Value, out var rel))
            return DateAnswer(rel, culture, out answer, out copy);

        if ((m = Offsets.Match(text)).Success && TryDate(m.Groups["date"].Value, today, culture, out var d))
        {
            foreach (Match op in OneOffset.Matches(m.Groups["ops"].Value))
                if (!TryAdd(d, op.Groups[1].Value, op.Groups[2].Value, op.Groups[3].Value, out d)) return false;
            return DateAnswer(d, culture, out answer, out copy);
        }

        // date - date: try every "-" as the split, so ISO dates (2027-01-01) still work on either side.
        for (int i = text.IndexOf('-'); i > 0; i = text.IndexOf('-', i + 1))
        {
            if (TryDate(text[..i], today, culture, out var left) && TryDate(text[(i + 1)..], today, culture, out var right))
            {
                int n = (left - right).Days;
                copy = n.ToString(culture);
                answer = n < 0 ? "-" + WithWeeks(-n, culture) : WithWeeks(n, culture);
                return true;
            }
        }
        return false;
    }

    private static bool DateAnswer(DateTime d, CultureInfo culture, out string answer, out string copy)
    {
        answer = Long(d, culture);
        copy = d.ToString("d", culture);
        return true;
    }

    private static string Long(DateTime d, CultureInfo culture) => d.ToString("dddd d MMMM yyyy", culture);
    private static string Days(int n, CultureInfo culture) => n == 1 ? "1 day" : $"{n.ToString("N0", culture)} days";

    private static string WithWeeks(int n, CultureInfo culture)
    {
        if (n < 7) return Days(n, culture);
        int w = n / 7, rest = n % 7;
        string weeks = w == 1 ? "1 week" : $"{w.ToString("N0", culture)} weeks";
        return $"{Days(n, culture)} ({weeks}{(rest > 0 ? $" {Days(rest, culture)}" : "")})";
    }

    private static bool TryAdd(DateTime d, string sign, string amount, string unit, out DateTime result)
    {
        result = d;
        if (!int.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return false;
        if (sign == "-") n = -n;
        try
        {
            result = char.ToLowerInvariant(unit[0]) switch
            {
                'd' => d.AddDays(n),
                'w' => d.AddDays(7.0 * n),
                'm' => d.AddMonths(n),
                'y' => d.AddYears(n),
                _ => throw new ArgumentException(unit),
            };
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; } // past year 9999 or before year 1
    }

    private static readonly string[] WithYear = { "d MMMM yyyy", "d MMM yyyy", "MMMM d yyyy", "MMM d yyyy", "yyyy-M-d", "d MMMM yy", "d MMM yy" };
    private static readonly string[] NoYear = { "d MMMM", "d MMM", "MMMM d", "MMM d" };

    /// <summary>A date the user typed. Without a year it's the next one from today (or the last one, for "since").</summary>
    public static bool TryDate(string text, DateTime today, CultureInfo culture, out DateTime date, bool preferPast = false)
    {
        date = default;
        string t = Ordinal.Replace(text.Trim().Replace(",", " "), "$1");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        switch (t.ToLowerInvariant())
        {
            case "today": case "now": date = today; return true;
            case "tomorrow": date = today.AddDays(1); return true;
            case "yesterday": date = today.AddDays(-1); return true;
        }
        if (t.Length < 3 || !t.Any(char.IsDigit)) return false;

        var styles = DateTimeStyles.AllowWhiteSpaces;
        foreach (var c in new[] { culture, CultureInfo.InvariantCulture })
            if (DateTime.TryParseExact(t, WithYear, c, styles, out date)) return true;

        bool monthFirst = culture.DateTimeFormat.ShortDatePattern.TrimStart().StartsWith("M", StringComparison.OrdinalIgnoreCase);
        string[] numeric = monthFirst
            ? new[] { "M/d/yyyy", "M/d/yy", "M-d-yyyy", "M.d.yyyy" }
            : new[] { "d/M/yyyy", "d/M/yy", "d-M-yyyy", "d.M.yyyy" };
        if (DateTime.TryParseExact(t, numeric, CultureInfo.InvariantCulture, styles, out date)) return true;

        foreach (var c in new[] { culture, CultureInfo.InvariantCulture })
        {
            if (!DateTime.TryParseExact(t, NoYear, c, styles, out var noYear)) continue;
            // TryParseExact fills in the current year; use today's year instead, so tests can fix "today".
            if (!TryOnYear(noYear, today.Year, out date)) continue;
            if (!preferPast && date < today) return TryOnYear(noYear, today.Year + 1, out date);
            if (preferPast && date > today) return TryOnYear(noYear, today.Year - 1, out date);
            return true;
        }
        return false;
    }

    private static bool TryOnYear(DateTime d, int year, out DateTime result)
    {
        result = default;
        if (d.Month == 2 && d.Day == 29 && !DateTime.IsLeapYear(year)) return false;
        result = new DateTime(year, d.Month, d.Day);
        return true;
    }
}

/// <summary>Answers date sums like "today + 45 days" or "days until 31 March"; Enter copies the answer.</summary>
public sealed class DateMathsPlugin : ISearchPlugin
{
    public string Id => "dates";
    public string Name => "Date maths";
    public string Description => "Sums like today + 45 days, days until 31 March or 1 Jan 2027 - today. Enter copies. Works without a prefix.";
    public string? DefaultPrefix => null;
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => false;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        if (!DateMaths.TryEvaluate(text, DateTime.Today, CultureInfo.CurrentCulture, out string answer, out string copy)) yield break;
        yield return new SearchHit(new PluginResult
        {
            Name = answer,
            Keywords = text,
            KindText = "ENTER COPIES",
            GlyphCode = "", // calendar
            ResultGroup = SearchGroup.Dates,
            Execute = () => Services.ClipboardService.Copy(copy),
        }, 900, Top: true);
    }
}
