using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyStart.Services;

/// <summary>
/// The parts of text expansion that don't touch Windows: code rules, the short typed-text buffer
/// and snippet placeholders. <see cref="TextExpansionService"/> feeds it keys.
/// </summary>
public static class TextExpansion
{
    public const int MinCodeLength = 2;
    /// <summary>Also the most characters the buffer ever holds.</summary>
    public const int MaxCodeLength = 32;

    /// <summary>Why this code can't be used, or null.</summary>
    public static string? CodeProblem(string code)
    {
        if (code.Length < MinCodeLength) return $"Use at least {MinCodeLength} characters";
        if (code.Length > MaxCodeLength) return $"Use at most {MaxCodeLength} characters";
        if (code.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return "No spaces or line breaks";
        return null;
    }

    private static readonly Regex Placeholder = new(@"\{(date|time|clipboard)(?::([^{}]+))?\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Fills in {date}, {time}, {date:FORMAT}, {time:FORMAT} (.NET date formats) and {clipboard}.
    /// Anything else in braces, and a format that doesn't work, stays as typed.
    /// </summary>
    public static string Expand(string text, DateTime now, Func<string?> clipboard)
    {
        string? clip = null;
        bool clipRead = false;
        return Placeholder.Replace(text, m =>
        {
            string name = m.Groups[1].Value.ToLowerInvariant();
            string? format = m.Groups[2].Success ? m.Groups[2].Value : null;
            if (name == "clipboard")
            {
                if (format != null) return m.Value;
                if (!clipRead) { clip = clipboard(); clipRead = true; }
                return clip ?? "";
            }
            try { return now.ToString(format ?? (name == "date" ? "d" : "t"), CultureInfo.CurrentCulture); }
            catch (FormatException) { return m.Value; }
        });
    }
}

/// <summary>
/// The last few characters typed (never more than <see cref="TextExpansion.MaxCodeLength"/>), used
/// only to spot a code. Lives in memory on the hook thread and is never saved or logged.
/// </summary>
public sealed class ExpansionBuffer
{
    private readonly StringBuilder _text = new(TextExpansion.MaxCodeLength + 2);

    public int Length => _text.Length;

    public void Clear() => _text.Clear();

    public void Backspace()
    {
        if (_text.Length == 0) return;
        int n = _text.Length >= 2 && char.IsLowSurrogate(_text[^1]) && char.IsHighSurrogate(_text[^2]) ? 2 : 1;
        _text.Length -= n;
    }

    /// <summary>Adds typed text; returns the longest code the text now ends with, or null.</summary>
    public string? Add(string typed, IReadOnlyList<string> codes)
    {
        _text.Append(typed);
        if (_text.Length > TextExpansion.MaxCodeLength) _text.Remove(0, _text.Length - TextExpansion.MaxCodeLength);
        string s = _text.ToString();
        string? best = null;
        foreach (var code in codes)
        {
            if (code.Length == 0 || !s.EndsWith(code, StringComparison.Ordinal) || (best != null && best.Length >= code.Length)) continue;
            // A code that starts with a letter or digit must not be the end of a longer word ("sig" in "design").
            int before = s.Length - code.Length - 1;
            if (char.IsLetterOrDigit(code[0]) && before >= 0 && char.IsLetterOrDigit(s[before])) continue;
            best = code;
        }
        if (best != null) _text.Clear();
        return best;
    }
}
