using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using EasyFile.Core.IO;
using EasyFile.Core.Text;

namespace EasyFile.Core.Search;

public sealed class SearchOptions
{
    public string Root { get; set; } = "";
    /// <summary>Wildcards ("*.jpg;*.png"), a plain word (contains), or a regex when NameIsRegex.</summary>
    public string NamePattern { get; set; } = "*";
    public bool NameIsRegex { get; set; }
    public bool MatchCase { get; set; }
    /// <summary>Text to find inside files. Empty = name search only.</summary>
    public string ContentText { get; set; } = "";
    public bool ContentIsRegex { get; set; }
    /// <summary>Which files to look inside, e.g. "*.cs;*.txt". Empty = any text file.</summary>
    public string ContentFileFilter { get; set; } = "";
    public long? MinSize { get; set; }
    public long? MaxSize { get; set; }
    public DateTime? ModifiedAfter { get; set; }
    public DateTime? ModifiedBefore { get; set; }
    public bool IncludeFolders { get; set; } = true;
    public bool IncludeHidden { get; set; }
    public bool Recursive { get; set; } = true;
    public long MaxContentFileSize { get; set; } = 100L * 1024 * 1024;
    /// <summary>Optional quick-filter query (type:, size:, modified:, name words) every hit must also match.</summary>
    public FileQuery? Query { get; set; }
}

public sealed record SearchHit(string FullPath, bool IsDirectory, long Size, DateTime Modified, FileAttributes Attributes, int Line = 0, string? Preview = null);

public static class SearchEngine
{
    /// <summary>
    /// Walks the tree and reports hits in batches. Never follows junctions/symlinks (no loops),
    /// skips folders it cannot read, and skips binary files for content search.
    /// </summary>
    public static int Run(SearchOptions o, Action<IReadOnlyList<SearchHit>> onBatch, IProgress<string>? progress, CancellationToken ct)
    {
        Regex nameRx = o.NameIsRegex
            ? new Regex(o.NamePattern, o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase)
            : Wildcard.ToRegex(string.IsNullOrWhiteSpace(o.NamePattern) ? "*" : o.NamePattern, o.MatchCase);
        Regex? contentRx = null;
        if (!string.IsNullOrEmpty(o.ContentText))
            contentRx = new Regex(o.ContentIsRegex ? o.ContentText : Regex.Escape(o.ContentText),
                (o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        Regex? contentFilter = string.IsNullOrWhiteSpace(o.ContentFileFilter) ? null : Wildcard.ToRegex(o.ContentFileFilter);

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = o.Recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = o.IncludeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };
        var e = new FileSystemEnumerable<(string Path, bool Dir, long Size, DateTime Mod, FileAttributes Attr)>(o.Root,
            (ref FileSystemEntry x) => (x.ToFullPath(), x.IsDirectory, x.IsDirectory ? -1 : x.Length, x.LastWriteTimeUtc.LocalDateTime, x.Attributes), opts)
        {
            ShouldRecursePredicate = (ref FileSystemEntry x) => (x.Attributes & FileAttributes.ReparsePoint) == 0,
        };

        var batch = new List<SearchHit>();
        int total = 0, scanned = 0;
        var lastFlush = Environment.TickCount64;
        foreach (var it in e)
        {
            ct.ThrowIfCancellationRequested();
            scanned++;
            if ((scanned & 511) == 0) progress?.Report(Path.GetDirectoryName(it.Path) ?? "");
            string name = Path.GetFileName(it.Path);
            if (it.Dir && (!o.IncludeFolders || contentRx != null)) continue;
            if (!nameRx.IsMatch(name)) continue;
            if (!it.Dir)
            {
                if (o.MinSize is long min && it.Size < min) continue;
                if (o.MaxSize is long max && it.Size > max) continue;
            }
            if (o.ModifiedAfter is DateTime a && it.Mod < a) continue;
            if (o.ModifiedBefore is DateTime b && it.Mod > b) continue;
            if (o.Query != null && !o.Query.Matches(name, it.Dir, it.Size, it.Mod)) continue;

            if (contentRx != null)
            {
                if (contentFilter != null && !contentFilter.IsMatch(name)) continue;
                if (it.Size > o.MaxContentFileSize || it.Size == 0) continue;
                var found = FindInFile(it.Path, contentRx, ct);
                if (found == null) continue;
                batch.Add(new SearchHit(it.Path, false, it.Size, it.Mod, it.Attr, found.Value.Line, found.Value.Text));
            }
            else batch.Add(new SearchHit(it.Path, it.Dir, it.Size, it.Mod, it.Attr));
            total++;

            if (batch.Count >= 200 || Environment.TickCount64 - lastFlush > 250)
            {
                onBatch(batch);
                batch = new List<SearchHit>();
                lastFlush = Environment.TickCount64;
            }
        }
        if (batch.Count > 0) onBatch(batch);
        return total;
    }

    /// <summary>First matching line (1-based) and a trimmed preview, or null. Binary files are skipped.</summary>
    public static (int Line, string Text)? FindInFile(string path, Regex rx, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            var head = new byte[Math.Min(8192, fs.Length)];
            int n = fs.Read(head, 0, head.Length);
            if (TextEncoding.LooksBinary(head.AsSpan(0, n))) return null;
            var kind = TextEncoding.Detect(head.AsSpan(0, n), partialSample: true);
            fs.Seek(0, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, TextEncoding.GetEncoding(kind), detectEncodingFromByteOrderMarks: true);
            int lineNo = 0;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lineNo++;
                if ((lineNo & 1023) == 0) ct.ThrowIfCancellationRequested();
                try
                {
                    var m = rx.Match(line);
                    if (!m.Success) continue;
                    int start = Math.Max(0, m.Index - 40);
                    string preview = line.Substring(start, Math.Min(line.Length - start, 160)).Trim();
                    return (lineNo, preview);
                }
                catch (RegexMatchTimeoutException) { return null; }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* locked or unreadable: skip */ }
        return null;
    }
}
