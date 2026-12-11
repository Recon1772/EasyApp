namespace EasyApp.Common;

public static class PowerShellText
{
    /// <summary>
    /// Text for inside a single-quoted PowerShell string. PowerShell treats ' and the curly quotes
    /// U+2018-U+201B all as single quotes, and a doubled one as one literal character, so every one is doubled.
    /// </summary>
    public static string EscapeSingleQuoted(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            sb.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛') sb.Append(c);
        }
        return sb.ToString();
    }
}
