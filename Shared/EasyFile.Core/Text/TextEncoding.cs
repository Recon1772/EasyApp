using System.Globalization;
using System.Text;

namespace EasyFile.Core.Text;

public enum EncodingKind { Utf8, Utf8Bom, Utf16LE, Utf16BE, Ansi }
public enum LineEnding { CRLF, LF, CR, Mixed, None }

public static class TextEncoding
{
    static TextEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding Ansi => Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);

    public static string Label(EncodingKind k) => k switch
    {
        EncodingKind.Utf8 => "UTF-8",
        EncodingKind.Utf8Bom => "UTF-8 BOM",
        EncodingKind.Utf16LE => "UTF-16 LE",
        EncodingKind.Utf16BE => "UTF-16 BE",
        _ => $"ANSI ({Ansi.WebName})",
    };

    public static string Label(LineEnding e) => e switch { LineEnding.CRLF => "CRLF", LineEnding.LF => "LF", LineEnding.CR => "CR", LineEnding.Mixed => "Mixed", _ => "CRLF" };

    /// <summary>BOMs first, then strict UTF-8, then a UTF-16 heuristic, else the ANSI code page.</summary>
    /// <param name="partialSample">True when data is only the start of a longer file (a cut-off multi-byte character at the end is then fine).</param>
    public static EncodingKind Detect(ReadOnlySpan<byte> data, bool partialSample = false)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) return EncodingKind.Utf8Bom;
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return EncodingKind.Utf16LE;
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return EncodingKind.Utf16BE;
        if (data.Length == 0) return EncodingKind.Utf8;

        // UTF-16 without BOM: lots of zero bytes in one parity.
        int sample = Math.Min(data.Length, 4096) & ~1;
        int evenZeros = 0, oddZeros = 0;
        for (int i = 0; i < sample; i += 2)
        {
            if (data[i] == 0) evenZeros++;
            if (data[i + 1] == 0) oddZeros++;
        }
        int pairs = Math.Max(1, sample / 2);
        if (oddZeros > pairs * 0.4 && evenZeros < pairs * 0.05) return EncodingKind.Utf16LE;
        if (evenZeros > pairs * 0.4 && oddZeros < pairs * 0.05) return EncodingKind.Utf16BE;

        return IsValidUtf8(data, partialSample) ? EncodingKind.Utf8 : EncodingKind.Ansi;
    }

    public static bool IsValidUtf8(ReadOnlySpan<byte> data, bool partialSample = false)
    {
        // A truncated multi-byte sequence at the very end of a *sample* is not an error.
        int end = data.Length;
        for (int back = 1; partialSample && back <= 3 && back <= data.Length; back++)
        {
            byte b = data[data.Length - back];
            if ((b & 0xC0) == 0xC0) { end = data.Length - back; break; }
            if ((b & 0x80) == 0) break;
        }
        try
        {
            new UTF8Encoding(false, true).GetCharCount(data[..end]);
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }

    public static bool LooksBinary(ReadOnlySpan<byte> data)
    {
        var kind = Detect(data);
        if (kind is EncodingKind.Utf16LE or EncodingKind.Utf16BE) return false;
        int n = Math.Min(data.Length, 8192);
        int control = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = data[i];
            if (b == 0) return true;
            if (b < 8 || (b > 13 && b < 32 && b != 27)) control++;
        }
        return n > 0 && control > n / 10;
    }

    public static Encoding GetEncoding(EncodingKind k) => k switch
    {
        EncodingKind.Utf8 => new UTF8Encoding(false),
        EncodingKind.Utf8Bom => new UTF8Encoding(true),
        EncodingKind.Utf16LE => new UnicodeEncoding(false, true),
        EncodingKind.Utf16BE => new UnicodeEncoding(true, true),
        _ => Ansi,
    };

    public static int BomLength(EncodingKind k) => k switch { EncodingKind.Utf8Bom => 3, EncodingKind.Utf16LE or EncodingKind.Utf16BE => 2, _ => 0 };

    public static string Decode(byte[] data, EncodingKind k)
    {
        int bom = 0;
        if (k == EncodingKind.Utf8Bom && data.Length >= 3 && data[0] == 0xEF) bom = 3;
        else if (k is EncodingKind.Utf16LE or EncodingKind.Utf16BE && data.Length >= 2 && (data[0] == 0xFF || data[0] == 0xFE)) bom = 2;
        return GetEncoding(k).GetString(data, bom, data.Length - bom);
    }

    /// <summary>Encodes text, writing a BOM only for the kinds that carry one.</summary>
    public static byte[] Encode(string text, EncodingKind k)
    {
        var enc = GetEncoding(k);
        byte[] body = enc.GetBytes(text);
        byte[] pre = k is EncodingKind.Utf8Bom or EncodingKind.Utf16LE or EncodingKind.Utf16BE ? enc.GetPreamble() : Array.Empty<byte>();
        if (pre.Length == 0) return body;
        var all = new byte[pre.Length + body.Length];
        pre.CopyTo(all, 0);
        body.CopyTo(all, pre.Length);
        return all;
    }

    /// <summary>True when every character survives a round trip (e.g. no emoji lost to ANSI).</summary>
    public static bool CanRepresent(string text, EncodingKind k)
    {
        if (k != EncodingKind.Ansi) return true;
        var strict = Encoding.GetEncoding(Ansi.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try { strict.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    public static LineEnding DetectLineEnding(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
            else if (c == '\n') lf++;
        }
        int kinds = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        if (kinds == 0) return LineEnding.None;
        if (kinds > 1) return LineEnding.Mixed;
        return crlf > 0 ? LineEnding.CRLF : lf > 0 ? LineEnding.LF : LineEnding.CR;
    }

    public static string ConvertLineEndings(string text, LineEnding target)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return target switch
        {
            LineEnding.CRLF => normalized.Replace("\n", "\r\n"),
            LineEnding.CR => normalized.Replace('\n', '\r'),
            _ => normalized,
        };
    }
}
