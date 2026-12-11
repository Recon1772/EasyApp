namespace EasyApp.Common;

/// <summary>Subsequence fuzzy match with bonuses for word starts and consecutive runs (like VS Code's palette).</summary>
public static class Fuzzy
{
    /// <summary>Returns a score (higher is better) or null when the query is not a subsequence.</summary>
    public static int? Score(string query, string candidate)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        if (string.IsNullOrEmpty(candidate)) return null;
        int qi = 0, score = 0, run = 0, lastMatch = -2;
        for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            char c = candidate[ci];
            if (char.ToLowerInvariant(c) != char.ToLowerInvariant(query[qi])) { run = 0; continue; }
            int s = 1;
            bool wordStart = ci == 0 || !char.IsLetterOrDigit(candidate[ci - 1]) || (char.IsUpper(c) && char.IsLower(candidate[ci - 1]));
            if (wordStart) s += 8;
            if (lastMatch == ci - 1) { run++; s += 4 * run; } else run = 0;
            if (c == query[qi]) s += 1; // exact case
            score += s;
            lastMatch = ci;
            qi++;
        }
        if (qi < query.Length) return null;
        // Prefer shorter candidates and matches that start early.
        score -= candidate.Length / 8;
        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score += 25;
        else if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase)) score += 12;
        return score;
    }

    public static IEnumerable<(T Item, int Score)> Filter<T>(IEnumerable<T> items, string query, Func<T, string> text)
    {
        foreach (var item in items)
        {
            if (Score(query, text(item)) is int s) yield return (item, s);
        }
    }
}
