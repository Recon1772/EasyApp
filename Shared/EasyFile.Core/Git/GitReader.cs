using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyFile.Core.Git;

public enum GitStatus { None, Modified, New, Ignored, Conflict }

public sealed record GitRepoInfo(string Root, string GitDir, string Branch);

/// <summary>
/// Strictly read-only git awareness. With git.exe on PATH it runs
/// "git --no-optional-locks status" (which never writes the index). Without git it reads
/// .git/HEAD, .git/index and .gitignore itself.
/// </summary>
public static class GitReader
{
    private static string? _gitExe;
    private static bool _gitSearched;

    public static string? GitExe
    {
        get
        {
            if (_gitSearched) return _gitExe;
            _gitSearched = true;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    // A relative PATH entry would mean "the current folder": skip it.
                    if (!Path.IsPathFullyQualified(dir.Trim())) continue;
                    string p = Path.Combine(dir.Trim(), "git.exe");
                    if (File.Exists(p)) { _gitExe = p; break; }
                }
                catch { }
            }
            return _gitExe;
        }
    }

    public static GitRepoInfo? FindRepo(string folder)
    {
        try
        {
            var d = new DirectoryInfo(folder);
            while (d != null)
            {
                string dotGit = Path.Combine(d.FullName, ".git");
                if (Directory.Exists(dotGit)) return new GitRepoInfo(d.FullName, dotGit, ReadBranch(dotGit));
                if (File.Exists(dotGit))
                {
                    // worktree / submodule: "gitdir: path"
                    var m = Regex.Match(File.ReadAllText(dotGit), @"gitdir:\s*(.+)");
                    if (m.Success)
                    {
                        string gd = Path.GetFullPath(Path.Combine(d.FullName, m.Groups[1].Value.Trim()));
                        if (Directory.Exists(gd)) return new GitRepoInfo(d.FullName, gd, ReadBranch(gd));
                    }
                }
                d = d.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            CoreLog.Info($"Git repo lookup for {folder} stopped: {ex.Message}");
        }
        return null;
    }

    public static string ReadBranch(string gitDir)
    {
        try
        {
            string head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
            if (head.StartsWith("ref:")) return head[4..].Trim().Replace("refs/heads/", "");
            return head.Length >= 7 ? head[..7] + " (detached)" : head;
        }
        catch { return "?"; }
    }

    /// <summary>Status for the direct children of folder (files and folders containing changes).</summary>
    public static Dictionary<string, GitStatus> StatusForFolder(GitRepoInfo repo, string folder, CancellationToken ct = default)
    {
        var all = GitExe != null && ConfigIsSafe(repo.GitDir) ? StatusViaGit(repo, ct) : null;
        all ??= StatusViaIndex(repo, folder, ct);
        return Collapse(repo.Root, folder, all);
    }

    /// <summary>Maps repo-relative paths to the immediate children of folder.</summary>
    internal static Dictionary<string, GitStatus> Collapse(string root, string folder, Dictionary<string, GitStatus> all)
    {
        var result = new Dictionary<string, GitStatus>(StringComparer.OrdinalIgnoreCase);
        string relFolder = Path.GetRelativePath(root, folder).Replace('\\', '/');
        if (relFolder == ".") relFolder = "";
        foreach (var (path, st) in all)
        {
            string p = path.TrimEnd('/');
            string rest;
            if (relFolder.Length == 0) rest = p;
            else if (p.StartsWith(relFolder + "/", StringComparison.OrdinalIgnoreCase)) rest = p[(relFolder.Length + 1)..];
            else continue;
            if (rest.Length == 0) continue;
            int slash = rest.IndexOf('/');
            string child = slash < 0 ? rest : rest[..slash];
            GitStatus s = slash < 0 ? st : (st == GitStatus.Ignored ? GitStatus.Ignored : GitStatus.Modified);
            if (slash >= 0 && st == GitStatus.Ignored && path.EndsWith('/') && rest.TrimEnd('/') == child) s = GitStatus.Ignored;
            if (!result.TryGetValue(child, out var existing) || Rank(s) > Rank(existing)) result[child] = s;
        }
        return result;
    }

    private static int Rank(GitStatus s) => s switch { GitStatus.Conflict => 4, GitStatus.Modified => 3, GitStatus.New => 2, GitStatus.Ignored => 1, _ => 0 };

    // A repository's own config can make "git status" run commands (core.fsmonitor, filter.<x>.clean with
    // .gitattributes, include.path to another file ...). A folder from a zip or clone is owned by the user, so
    // safe.directory doesn't stop it. git.exe runs only when every section/key of the repo config is in this list.
    private static readonly HashSet<string> SafeSections = new(StringComparer.OrdinalIgnoreCase)
        { "remote", "branch", "user", "pull", "push", "fetch", "gui", "color", "init", "lfs", "submodule" };
    private static readonly HashSet<string> SafeCoreKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "repositoryformatversion", "filemode", "bare", "logallrefupdates", "symlinks", "ignorecase", "precomposeunicode",
        "autocrlf", "safecrlf", "eol", "longpaths", "quotepath", "checkstat", "trustctime", "fscache", "untrackedcache",
        "preloadindex", "sparsecheckout", "sparsecheckoutcone",
    };
    private static readonly HashSet<string> SafeExtensionKeys = new(StringComparer.OrdinalIgnoreCase) { "objectformat", "refstorage" };

    /// <summary>True when the repo's config (and a worktree's common config) holds only allow-listed keys.</summary>
    internal static bool ConfigIsSafe(string gitDir)
    {
        var files = new List<string> { Path.Combine(gitDir, "config") };
        try
        {
            string common = Path.Combine(gitDir, "commondir");
            if (File.Exists(common))
                files.Add(Path.Combine(Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(common).Trim())), "config"));
            foreach (var f in files)
            {
                if (!File.Exists(f)) continue;
                if (UnsafeConfigEntry(File.ReadAllLines(f)) is { } bad)
                {
                    CoreLog.Info($"Git: {f} has \"{bad}\", so status is read without git.exe.");
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            CoreLog.Info($"Git: could not check the config in {gitDir} ({ex.Message}), so status is read without git.exe.");
            return false;
        }
    }

    /// <summary>The first section or key that isn't allow-listed, or null. Strict on purpose: anything odd counts as unsafe.</summary>
    internal static string? UnsafeConfigEntry(IEnumerable<string> lines)
    {
        string section = "";
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            // A continued value could hide a header from this simple reader.
            if (line.EndsWith('\\')) return line;
            if (line[0] == '[')
            {
                int close = line.IndexOf(']');
                if (close < 0) return line;
                string head = line[1..close].Trim();
                int end = head.IndexOfAny(new[] { ' ', '\t', '"', '.' });
                section = (end < 0 ? head : head[..end]).ToLowerInvariant();
                if (section is not ("core" or "extensions") && !SafeSections.Contains(section)) return "[" + head + "]";
                line = line[(close + 1)..].Trim(); // git allows "[core] key = value" on one line
                if (line.Length == 0 || line[0] is '#' or ';') continue;
            }
            int eq = line.IndexOf('=');
            string key = (eq < 0 ? line : line[..eq]).Trim();
            bool ok = section switch
            {
                "core" => SafeCoreKeys.Contains(key),
                "extensions" => SafeExtensionKeys.Contains(key),
                "" => false,
                _ => true,
            };
            if (!ok) return section + "." + key;
        }
        return null;
    }

    private static Dictionary<string, GitStatus>? StatusViaGit(GitRepoInfo repo, CancellationToken ct)
    {
        try
        {
            // -c beats repo config: no fsmonitor hook, no untracked cache; submodules (their own configs) skipped.
            var psi = new ProcessStartInfo(GitExe!, "-c core.fsmonitor=false -c core.untrackedCache=false --no-optional-locks " +
                "status --porcelain=v1 -z --ignored=matching -unormal --ignore-submodules=all")
            {
                WorkingDirectory = repo.Root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            using var p = Process.Start(psi);
            if (p == null) return null;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch { } return null; }
            if (p.ExitCode != 0) return null;
            var map = new Dictionary<string, GitStatus>(StringComparer.OrdinalIgnoreCase);
            var parts = output.Split('\0');
            for (int i = 0; i < parts.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                string e = parts[i];
                if (e.Length < 4) continue;
                string xy = e[..2];
                string path = e[3..];
                if (xy[0] == 'R' || xy[0] == 'C') i++; // rename: next part is the old path
                map[path] = xy switch
                {
                    "??" => GitStatus.New,
                    "!!" => GitStatus.Ignored,
                    "UU" or "AA" or "DD" or "AU" or "UA" or "DU" or "UD" => GitStatus.Conflict,
                    _ when xy[0] == 'A' => GitStatus.New,
                    _ => GitStatus.Modified,
                };
            }
            return map;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            CoreLog.Info("git status failed, using index reader: " + ex.Message);
            return null;
        }
    }

    // ---- no git.exe: read the index --------------------------------------------------------

    public sealed record IndexEntry(string Path, uint MTimeSeconds, uint Size, string Sha1);

    public static List<IndexEntry> ReadIndex(string gitDir)
    {
        var list = new List<IndexEntry>();
        string file = Path.Combine(gitDir, "index");
        if (!File.Exists(file)) return list;
        byte[] b = File.ReadAllBytes(file);
        if (b.Length < 12 || Encoding.ASCII.GetString(b, 0, 4) != "DIRC") return list;
        uint version = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(4));
        uint count = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(8));
        int pos = 12;
        string prev = "";
        for (uint n = 0; n < count && pos + 62 <= b.Length; n++)
        {
            int start = pos;
            uint mtime = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos + 8));
            uint size = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos + 36));
            string sha = Convert.ToHexString(b, pos + 40, 20).ToLowerInvariant();
            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos + 60));
            pos += 62;
            if (version >= 3 && (flags & 0x4000) != 0) pos += 2;
            string path;
            if (version == 4)
            {
                // prefix compression: varint = bytes to drop from previous path
                int strip = 0;
                byte c = b[pos++];
                strip = c & 0x7F;
                while ((c & 0x80) != 0) { c = b[pos++]; strip = ((strip + 1) << 7) | (c & 0x7F); }
                int end = Array.IndexOf(b, (byte)0, pos);
                path = prev[..Math.Max(0, prev.Length - strip)] + Encoding.UTF8.GetString(b, pos, end - pos);
                pos = end + 1;
            }
            else
            {
                int end = Array.IndexOf(b, (byte)0, pos);
                path = Encoding.UTF8.GetString(b, pos, end - pos);
                pos = end;
                int entryLen = pos - start;
                int padded = (entryLen + 8) & ~7;
                pos = start + padded;
            }
            prev = path;
            int stage = (flags >> 12) & 0x3;
            list.Add(new IndexEntry(path, mtime, size, stage != 0 ? "conflict" : sha));
        }
        return list;
    }

    private static Dictionary<string, GitStatus> StatusViaIndex(GitRepoInfo repo, string folder, CancellationToken ct)
    {
        var map = new Dictionary<string, GitStatus>(StringComparer.OrdinalIgnoreCase);
        List<IndexEntry> index;
        try { index = ReadIndex(repo.GitDir); }
        catch (Exception ex) { CoreLog.Info("Could not read git index: " + ex.Message); return map; }
        var tracked = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in index) tracked[e.Path] = e;
        var ignore = GitIgnore.Load(repo.Root, repo.GitDir);

        string relFolder = Path.GetRelativePath(repo.Root, folder).Replace('\\', '/');
        if (relFolder == ".") relFolder = "";
        string prefix = relFolder.Length == 0 ? "" : relFolder + "/";
        int hashed = 0;

        // Tracked files under this folder: modified or deleted?
        foreach (var e in index)
        {
            ct.ThrowIfCancellationRequested();
            if (!e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (e.Sha1 == "conflict") { map[e.Path] = GitStatus.Conflict; continue; }
            string full = Path.Combine(repo.Root, e.Path.Replace('/', '\\'));
            var fi = new FileInfo(full);
            if (!fi.Exists) { map[e.Path] = GitStatus.Modified; continue; }
            if ((uint)fi.Length != e.Size) { map[e.Path] = GitStatus.Modified; continue; }
            uint mt = (uint)new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
            if (mt == e.MTimeSeconds) continue;
            // Timestamp changed but size did not: hash it like git would (bounded effort).
            bool direct = e.Path.IndexOf('/', prefix.Length) < 0;
            if (direct && hashed < 300 && fi.Length < 20_000_000)
            {
                hashed++;
                byte[] data = File.ReadAllBytes(full);
                if (BlobSha(data) == e.Sha1) continue;
                byte[] lf = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data).Replace("\r\n", "\n"));
                if (BlobSha(lf) == e.Sha1) continue; // autocrlf checkout
            }
            map[e.Path] = GitStatus.Modified;
        }

        // Untracked / ignored direct children.
        try
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name == ".git") continue;
                string rel = prefix + entry.Name;
                bool isDir = entry is DirectoryInfo;
                if (ignore.IsIgnored(rel, isDir)) { map[rel + (isDir ? "/" : "")] = GitStatus.Ignored; continue; }
                if (isDir)
                {
                    bool anyTracked = tracked.Keys.Any(k => k.StartsWith(rel + "/", StringComparison.OrdinalIgnoreCase));
                    if (!anyTracked) map[rel + "/"] = GitStatus.New;
                }
                else if (!tracked.ContainsKey(rel)) map[rel] = GitStatus.New;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLog.Info($"Git: could not list {folder} for new/ignored files: {ex.Message}");
        }
        return map;
    }

    public static string BlobSha(byte[] content)
    {
        byte[] header = Encoding.ASCII.GetBytes($"blob {content.Length}\0");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha.AppendData(header);
        sha.AppendData(content);
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }
}

/// <summary>Minimal .gitignore matcher (root .gitignore + .git/info/exclude): *, **, ?, leading /, trailing /, !negation.</summary>
public sealed class GitIgnore
{
    private readonly List<(Regex Rx, bool Negate, bool DirOnly)> _rules = new();

    public static GitIgnore Load(string root, string gitDir)
    {
        var g = new GitIgnore();
        foreach (var f in new[] { Path.Combine(root, ".gitignore"), Path.Combine(gitDir, "info", "exclude") })
        {
            try { if (File.Exists(f)) foreach (var line in File.ReadAllLines(f)) g.Add(line); } catch { }
        }
        return g;
    }

    public void Add(string line)
    {
        string l = line.TrimEnd();
        if (l.Length == 0 || l.StartsWith('#')) return;
        bool negate = l.StartsWith('!');
        if (negate) l = l[1..];
        bool dirOnly = l.EndsWith('/');
        l = l.TrimEnd('/');
        bool anchored = l.StartsWith('/') || l.TrimStart('/').Contains('/');
        l = l.TrimStart('/');
        var sb = new StringBuilder(anchored ? "^" : "(^|/)");
        for (int i = 0; i < l.Length; i++)
        {
            char c = l[i];
            if (c == '*' && i + 1 < l.Length && l[i + 1] == '*')
            {
                sb.Append(".*");
                i++;
                if (i + 1 < l.Length && l[i + 1] == '/') i++;
            }
            else if (c == '*') sb.Append("[^/]*");
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append("(/|$)");
        _rules.Add((new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), negate, dirOnly));
    }

    public bool IsIgnored(string relPath, bool isDir)
    {
        bool ignored = false;
        foreach (var (rx, neg, dirOnly) in _rules)
        {
            if (dirOnly && !isDir && !relPath.Contains('/')) continue;
            if (rx.IsMatch(relPath)) ignored = !neg;
        }
        return ignored;
    }
}
