using System.Globalization;
using System.Text;

namespace EasyFile.Core.Hex;

/// <summary>
/// A file viewed through a small page cache: only the pages on screen are read, so a 20 GB
/// file costs a few hundred KB of memory. Edits are overwrite-only and kept in a sparse map
/// until saved.
/// </summary>
public sealed class HexDocument : IDisposable
{
    private const int PageSize = 64 * 1024;
    private const int MaxPages = 64;
    private FileStream _fs;
    private readonly Dictionary<long, byte[]> _pages = new();
    private readonly LinkedList<long> _lru = new();
    private readonly SortedDictionary<long, byte> _edits = new();
    private readonly Stack<(long Offset, byte? Previous)> _undo = new();
    private readonly object _gate = new();

    public HexDocument(string path)
    {
        Path = path;
        _fs = Open(path);
        Length = _fs.Length;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);

    public string Path { get; }
    public long Length { get; }
    public bool IsModified => _edits.Count > 0;
    public int EditCount => _edits.Count;
    public bool IsEdited(long offset) => _edits.ContainsKey(offset);

    private byte[] Page(long index)
    {
        if (_pages.TryGetValue(index, out var p))
        {
            _lru.Remove(index);
            _lru.AddFirst(index);
            return p;
        }
        long start = index * PageSize;
        int len = (int)Math.Min(PageSize, Math.Max(0, Length - start));
        p = new byte[len];
        _fs.Seek(start, SeekOrigin.Begin);
        int read = 0;
        while (read < len)
        {
            int n = _fs.Read(p, read, len - read);
            if (n <= 0) break;
            read += n;
        }
        _pages[index] = p;
        _lru.AddFirst(index);
        while (_lru.Count > MaxPages)
        {
            _pages.Remove(_lru.Last!.Value);
            _lru.RemoveLast();
        }
        return p;
    }

    /// <summary>Reads bytes (with pending edits applied). Returns the number copied.</summary>
    public int Read(long offset, byte[] buffer, int count)
    {
        lock (_gate)
        {
            if (offset >= Length || offset < 0) return 0;
            count = (int)Math.Min(count, Length - offset);
            int done = 0;
            while (done < count)
            {
                long pos = offset + done;
                var page = Page(pos / PageSize);
                int inPage = (int)(pos % PageSize);
                int n = Math.Min(count - done, page.Length - inPage);
                if (n <= 0) break;
                Buffer.BlockCopy(page, inPage, buffer, done, n);
                done += n;
            }
            if (_edits.Count > 0)
                foreach (var kv in _edits)
                {
                    if (kv.Key < offset) continue;
                    if (kv.Key >= offset + done) break;
                    buffer[kv.Key - offset] = kv.Value;
                }
            return done;
        }
    }

    public byte this[long offset]
    {
        get
        {
            var b = new byte[1];
            return Read(offset, b, 1) == 1 ? b[0] : (byte)0;
        }
    }

    /// <summary>Overwrites one byte (no insert/delete: the file size never changes).</summary>
    public void Write(long offset, byte value)
    {
        if (offset < 0 || offset >= Length) throw new ArgumentOutOfRangeException(nameof(offset));
        lock (_gate)
        {
            byte? prev = _edits.TryGetValue(offset, out var e) ? e : null;
            _undo.Push((offset, prev));
            byte original;
            var page = Page(offset / PageSize);
            original = page[offset % PageSize];
            if (value == original) _edits.Remove(offset);
            else _edits[offset] = value;
        }
    }

    public bool Undo(out long offset)
    {
        lock (_gate)
        {
            offset = -1;
            if (_undo.Count == 0) return false;
            var (o, prev) = _undo.Pop();
            offset = o;
            if (prev is byte p) _edits[o] = p; else _edits.Remove(o);
            return true;
        }
    }

    /// <summary>
    /// Saves all-or-nothing: the whole file with the edits applied goes to a temp file, which then replaces the
    /// original (SafeReplace.WriteFile). A failed save leaves the original untouched. The caller makes a backup first.
    /// </summary>
    public void Save()
    {
        lock (_gate)
        {
            if (_edits.Count == 0) return;
            IO.SafeReplace.WriteFile(Path, w =>
            {
                var buf = new byte[1 << 20];
                _fs.Seek(0, SeekOrigin.Begin);
                long pos = 0;
                int n;
                while ((n = _fs.Read(buf, 0, buf.Length)) > 0)
                {
                    foreach (var kv in _edits.Where(kv => kv.Key >= pos && kv.Key < pos + n))
                        buf[kv.Key - pos] = kv.Value;
                    w.Write(buf, 0, n);
                    pos += n;
                }
            });
            // The name now holds the new file; read from it from here on.
            _fs.Dispose();
            _fs = Open(Path);
            _edits.Clear();
            _undo.Clear();
            _pages.Clear();
            _lru.Clear();
        }
    }

    /// <summary>
    /// Streams forward (or backward) from start looking for the pattern. Chunks overlap by the
    /// pattern length so matches across chunk borders are found.
    /// </summary>
    public long Find(byte[] pattern, long start, bool forward, IProgress<double>? progress, CancellationToken ct, bool ignoreCase = false)
    {
        if (pattern.Length == 0 || Length == 0) return -1;
        const int Chunk = 1 << 20;
        var buf = new byte[Chunk + pattern.Length];
        byte[] pat = ignoreCase ? pattern.Select(Lower).ToArray() : pattern;
        if (forward)
        {
            for (long pos = Math.Max(0, start); pos < Length; pos += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                int n = Read(pos, buf, buf.Length);
                int idx = IndexOf(buf, n, pat, ignoreCase);
                if (idx >= 0) return pos + idx;
                progress?.Report((double)pos / Length);
                if (n < buf.Length) break;
            }
        }
        else
        {
            long end = Math.Min(start, Length);
            while (end > 0)
            {
                ct.ThrowIfCancellationRequested();
                long pos = Math.Max(0, end - Chunk);
                int n = Read(pos, buf, (int)Math.Min(buf.Length, Length - pos));
                int limit = (int)Math.Min(n, end - pos + pattern.Length - 1);
                int idx = LastIndexOf(buf, limit, pat, ignoreCase, (int)(end - pos));
                if (idx >= 0) return pos + idx;
                progress?.Report(1 - (double)pos / Length);
                end = pos;
            }
        }
        return -1;
    }

    private static byte Lower(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;

    private static int IndexOf(byte[] buf, int n, byte[] pat, bool ic)
    {
        for (int i = 0; i + pat.Length <= n; i++)
        {
            int j = 0;
            while (j < pat.Length && (ic ? Lower(buf[i + j]) : buf[i + j]) == pat[j]) j++;
            if (j == pat.Length) return i;
        }
        return -1;
    }

    private static int LastIndexOf(byte[] buf, int n, byte[] pat, bool ic, int beforeIndex)
    {
        for (int i = Math.Min(n - pat.Length, beforeIndex - 1); i >= 0; i--)
        {
            int j = 0;
            while (j < pat.Length && (ic ? Lower(buf[i + j]) : buf[i + j]) == pat[j]) j++;
            if (j == pat.Length) return i;
        }
        return -1;
    }

    /// <summary>"4D 5A 90", "4d5a90" or "0x4D,0x5A" -> bytes. Null if not valid hex.</summary>
    public static byte[]? ParseHex(string s)
    {
        string clean = s.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Replace(",", " ").Replace("-", " ");
        clean = string.Concat(clean.Where(c => !char.IsWhiteSpace(c)));
        if (clean.Length == 0 || clean.Length % 2 != 0) return null;
        var bytes = new byte[clean.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            if (!byte.TryParse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i])) return null;
        return bytes;
    }

    /// <summary>"0x1F00", "1F00h", "$1F00" (hex) or "7936" (decimal).</summary>
    public static long? ParseOffset(string s)
    {
        s = s.Trim().Replace("_", "").Replace(" ", "");
        bool hex = false;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { s = s[2..]; hex = true; }
        else if (s.StartsWith('$')) { s = s[1..]; hex = true; }
        else if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase)) { s = s[..^1]; hex = true; }
        else if (s.Any(c => c is >= 'a' and <= 'f' or >= 'A' and <= 'F')) hex = true;
        if (hex) return long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static byte[] TextBytes(string text, bool utf16) => utf16 ? Encoding.Unicode.GetBytes(text) : Encoding.UTF8.GetBytes(text);

    public void Dispose() => _fs.Dispose();
}
