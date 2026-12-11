using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace EasyFile.Core.Hashing;

public enum HashAlgo { MD5, SHA1, SHA256, SHA512 }

public static class HashService
{
    private const int BufferSize = 1 << 20;

    public static HashAlgorithmName Name(HashAlgo a) => a switch
    {
        HashAlgo.MD5 => HashAlgorithmName.MD5,
        HashAlgo.SHA1 => HashAlgorithmName.SHA1,
        HashAlgo.SHA256 => HashAlgorithmName.SHA256,
        _ => HashAlgorithmName.SHA512,
    };

    /// <summary>One pass over the file computing every requested algorithm at once. <paramref name="maxBytes"/> hashes only the start of the file.</summary>
    public static Dictionary<HashAlgo, string> Compute(string path, IReadOnlyCollection<HashAlgo> algos,
        IProgress<double>? progress = null, CancellationToken ct = default, long maxBytes = long.MaxValue)
    {
        var hashers = algos.Distinct().ToDictionary(a => a, a => IncrementalHash.CreateHash(Name(a)));
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
            long total = Math.Max(1, Math.Min(fs.Length, maxBytes)), done = 0;
            var buf = new byte[BufferSize];
            int n;
            long lastReport = 0;
            while (done < maxBytes && (n = fs.Read(buf, 0, (int)Math.Min(buf.Length, maxBytes - done))) > 0)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var h in hashers.Values) h.AppendData(buf, 0, n);
                done += n;
                if (progress != null && done - lastReport > 4 * BufferSize) { progress.Report((double)done / total); lastReport = done; }
            }
            progress?.Report(1);
            return hashers.ToDictionary(kv => kv.Key, kv => Convert.ToHexString(kv.Value.GetHashAndReset()).ToLowerInvariant());
        }
        finally
        {
            foreach (var h in hashers.Values) h.Dispose();
        }
    }

    public static string Compute(string path, HashAlgo algo, IProgress<double>? progress = null, CancellationToken ct = default) =>
        Compute(path, new[] { algo }, progress, ct)[algo];

    /// <summary>Hash of the first <paramref name="maxBytes"/> bytes only (a quick pre-check before a full hash).</summary>
    public static string ComputePrefix(string path, HashAlgo algo, long maxBytes, CancellationToken ct = default) =>
        Compute(path, new[] { algo }, null, ct, maxBytes)[algo];

    public static string ComputeBytes(byte[] data, HashAlgo algo)
    {
        using var h = IncrementalHash.CreateHash(Name(algo));
        h.AppendData(data);
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// Cleans up a pasted hash: accepts "AB:CD", "ab cd", "0x...", and sha256sum lines
    /// ("hash  filename" or "SHA256 (file) = hash").
    /// </summary>
    public static string Normalize(string? pasted)
    {
        if (string.IsNullOrWhiteSpace(pasted)) return "";
        string s = pasted.Trim();
        var bsd = Regex.Match(s, @"=\s*([0-9a-fA-F:\- ]+)$");
        if (bsd.Success) s = bsd.Groups[1].Value.Trim();
        // "hash  filename": a whole token that is a complete hash wins.
        foreach (var token in s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = Regex.Replace(token, @"^0x|[:\-]", "");
            if (t.Length is 32 or 40 or 64 or 128 && t.All(IsHex)) return t.ToLowerInvariant();
        }
        var hex = Regex.Match(s, @"^(?:0x)?([0-9a-fA-F][0-9a-fA-F:\- ]*[0-9a-fA-F])");
        if (hex.Success) s = hex.Groups[1].Value;
        s = Regex.Replace(s, @"[\s:\-]", "");
        // "hash filename" leaves letters after the hex; keep the longest valid hash length prefix.
        var m = Regex.Match(s, "^[0-9a-fA-F]+");
        s = m.Success ? m.Value : "";
        foreach (int len in new[] { 128, 64, 40, 32 })
            if (s.Length >= len && (s.Length == len || !IsHex(s[len]))) return s[..len].ToLowerInvariant();
        return s.ToLowerInvariant();
    }

    private static bool IsHex(char c) => Uri.IsHexDigit(c);

    public static HashAlgo? Guess(string normalizedHex) => normalizedHex.Length switch
    {
        32 => HashAlgo.MD5,
        40 => HashAlgo.SHA1,
        64 => HashAlgo.SHA256,
        128 => HashAlgo.SHA512,
        _ => null,
    };

    /// <summary>Compares a pasted hash against computed values. Returns the algorithm that matched.</summary>
    public static HashAlgo? Verify(string pasted, IReadOnlyDictionary<HashAlgo, string> computed)
    {
        string n = Normalize(pasted);
        if (n.Length == 0) return null;
        foreach (var kv in computed)
            if (string.Equals(kv.Value, n, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        return null;
    }

    /// <summary>One line in the format sha256sum / md5sum write and read: "hash *name" (binary mode).</summary>
    public static string SumLine(string hash, string path) => $"{hash} *{Path.GetFileName(path)}";

    /// <summary>Display name: "SHA256" → "SHA-256".</summary>
    public static string Label(HashAlgo a) => a.ToString().Replace("SHA", "SHA-");

    /// <summary>Byte-for-byte check used by "verify after copy".</summary>
    public static bool FilesEqual(string a, string b, CancellationToken ct = default)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
        return Compute(a, HashAlgo.SHA256, null, ct) == Compute(b, HashAlgo.SHA256, null, ct);
    }
}
