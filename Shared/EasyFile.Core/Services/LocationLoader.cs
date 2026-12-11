using System.IO.Enumeration;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.ViewModels;

namespace EasyFile.Services;

public enum LocationKind { FileSystem, ThisPC, RecycleBin, Archive, Search, Network, DiskUsage, Remote }

public sealed record Location(LocationKind Kind, string Path, string? ArchiveFile = null, string ArchiveInner = "")
{
    /// <summary>Path prefix of a disk-usage tab: "usage:C:\Folder".</summary>
    public const string DiskUsagePrefix = "usage:";

    public string Title => Kind switch
    {
        LocationKind.ThisPC => "This PC",
        LocationKind.RecycleBin => "Recycle Bin",
        LocationKind.Network => "Network",
        LocationKind.Search => "Search",
        LocationKind.Remote => Core.Remote.RemoteUrl.TryParse(Path, out _, out _, out var host, out _, out var rp) ? (rp == "/" ? host : Core.Remote.RemotePath.Name(rp)) : Path,
        LocationKind.DiskUsage => "Usage · " + (System.IO.Path.GetFileName(Path[DiskUsagePrefix.Length..].TrimEnd('\\')) is { Length: > 0 } u ? u : Path[DiskUsagePrefix.Length..]),
        LocationKind.Archive => ArchiveInner.Length > 0 ? ArchiveInner.Split('/').Last() : System.IO.Path.GetFileName(ArchiveFile!),
        _ => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } n ? n : Path.TrimEnd('\\'),
    };

    /// <summary>A real folder that file operations can write into.</summary>
    public bool IsWritableFolder => Kind == LocationKind.FileSystem;
}

public sealed class LoadResult
{
    public required Location Location { get; init; }
    public List<FileItem> Items { get; init; } = new();
    public string? Error { get; init; }
}

/// <summary>Lists the contents of any location. Runs off the UI thread.</summary>
public static class LocationLoader
{
    /// <summary>Works out what a path means: folder, archive (or folder inside one), or a virtual place.</summary>
    public static Location? Resolve(string input, string? current, out string? error)
    {
        error = null;
        if (input.StartsWith("search:", StringComparison.OrdinalIgnoreCase)) return new Location(LocationKind.Search, input);
        if (Core.Remote.RemoteUrl.IsRemote(input))
        {
            // Only saved connections open (no network call here): their host key / TLS choice is known.
            var conn = Core.Remote.RemoteService.FindByUrl(input.Trim(), out var remotePath);
            if (conn != null) return new Location(LocationKind.Remote, Core.Remote.RemoteUrl.Format(conn, remotePath));
            error = "There is no saved connection for that address. Add it under REMOTE in the sidebar first.";
            return null;
        }
        if (input.StartsWith(Location.DiskUsagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string root = PathParser.Parse(input[Location.DiskUsagePrefix.Length..], current).Path;
            if (Directory.Exists(root)) return new Location(LocationKind.DiskUsage, Location.DiskUsagePrefix + root);
            error = $"{root} is not a folder that can be analysed.";
            return null;
        }
        var parsed = PathParser.Parse(input, current);
        switch (parsed.Kind)
        {
            case PathKind.ThisPC: return new Location(LocationKind.ThisPC, PathParser.ThisPC);
            case PathKind.RecycleBin: return new Location(LocationKind.RecycleBin, PathParser.RecycleBin);
            case PathKind.Network: return new Location(LocationKind.Network, PathParser.Network);
            case PathKind.Invalid: error = parsed.Error; return null;
        }
        string p = parsed.Path;
        if (Directory.Exists(p)) return new Location(LocationKind.FileSystem, p);
        if (ArchiveService.Split(p) is { } split)
            return new Location(LocationKind.Archive, p.TrimEnd('\\'), split.Archive, split.Inner);
        if (p.StartsWith(@"\\") && p.Count(c => c == '\\') == 2)
        {
            error = $"Type a share path such as {p}\\share. Listing the shares of a server is not supported.";
            return null;
        }
        if (File.Exists(p)) { error = "That is a file. Open it from its folder."; return null; }
        error = $"\"{p}\" does not exist or cannot be reached.";
        return null;
    }

    public static LoadResult Load(Location loc, bool showHidden, bool showSystem, CancellationToken ct)
    {
        try
        {
            return loc.Kind switch
            {
                LocationKind.FileSystem => new LoadResult { Location = loc, Items = ListFolder(loc.Path, showHidden, showSystem, ct) },
                LocationKind.ThisPC => new LoadResult { Location = loc, Items = ListDrives() },
                LocationKind.RecycleBin => new LoadResult { Location = loc, Items = ListRecycleBin() },
                LocationKind.Network => new LoadResult { Location = loc, Items = ListNetwork() },
                LocationKind.Archive => new LoadResult { Location = loc, Items = ListArchive(loc, ct) },
                _ => new LoadResult { Location = loc },
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn($"Listing {loc.Path} failed: {ex.Message}");
            string msg = ex is SharpCompress.Common.CryptographicException or SharpCompress.Common.InvalidFormatException
                ? "This archive is encrypted or damaged: " + ex.Message
                : Core.ErrorText.Friendly(ex, loc.Path);
            return new LoadResult { Location = loc, Error = msg };
        }
    }

    public static List<FileItem> ListFolder(string dir, bool showHidden, bool showSystem, CancellationToken ct)
    {
        var skip = FileAttributes.None;
        if (!showHidden) skip |= FileAttributes.Hidden;
        if (!showSystem) skip |= FileAttributes.System;
        var opts = new EnumerationOptions { AttributesToSkip = skip, IgnoreInaccessible = false, ReturnSpecialDirectories = false, BufferSize = 64 * 1024 };
        string prefix = dir.EndsWith('\\') ? dir : dir + "\\";
        var list = new List<FileItem>(256);
        // FileSystemEnumerable gives size/time/attributes straight from FindNextFile: no extra calls per file.
        var e = new FileSystemEnumerable<FileItem>(dir, (ref FileSystemEntry en) =>
        {
            bool isDir = en.IsDirectory;
            string name = en.FileName.ToString();
            return new FileItem(name, prefix + name, isDir, isDir ? -1 : en.Length,
                en.LastWriteTimeUtc.LocalDateTime, en.CreationTimeUtc.LocalDateTime, en.Attributes);
        }, opts);
        int n = 0;
        foreach (var item in e)
        {
            if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
            list.Add(item);
        }
        return list;
    }

    public static List<FileItem> ListDrives()
    {
        var list = new List<FileItem>();
        foreach (var d in DriveInfo.GetDrives())
        {
            string label = "", root = d.RootDirectory.FullName;
            long total = 0, free = 0;
            bool ready = false;
            try
            {
                // IsReady on an offline network drive blocks; use the last sidebar check instead.
                if (d.DriveType == DriveType.Network)
                {
                    list.Add(new FileItem(root.TrimEnd('\\') + " " + (NetworkPaths.MappedTarget(root) ?? ""), root, true, -1, DateTime.MinValue, DateTime.MinValue, FileAttributes.Directory, ItemSource.Drive)
                    {
                        Detail = NetworkPaths.StateOf(root) == NetState.Offline ? "Network drive (offline)" : "Network drive",
                    });
                    continue;
                }
                ready = d.IsReady;
                if (ready) { label = d.VolumeLabel; total = d.TotalSize; free = d.AvailableFreeSpace; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Removed or locked between GetDrives and reading it: listed as not ready.
                ready = false;
                Log.Info($"Drive {root} not readable: {ex.Message}");
            }
            string kind = d.DriveType switch
            {
                DriveType.Fixed => "Local disk",
                DriveType.Removable => "Removable",
                DriveType.Network => "Network drive",
                DriveType.CDRom => "CD/DVD",
                _ => d.DriveType.ToString(),
            };
            string display = (label.Length > 0 ? label : kind) + $" ({root.TrimEnd('\\')})";
            list.Add(new FileItem(display, root, true, total - free, DateTime.MinValue, DateTime.MinValue, FileAttributes.Directory, ItemSource.Drive)
            {
                Detail = ready ? $"{Format.Size(free)} free of {Format.Size(total)}" : kind + " (not ready)",
                DriveTotal = total,
                DriveFree = free,
            });
        }
        return list;
    }

    public static List<FileItem> ListRecycleBin() =>
        WindowsRecycleBin.Instance.List()
            .Select(r => new FileItem(r.Name, r.DataFile, r.IsDirectory, r.IsDirectory ? -1 : r.Size, r.DeletedUtc.ToLocalTime(), r.DeletedUtc.ToLocalTime(),
                r.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal, ItemSource.RecycleBin)
            {
                Detail = r.OriginalFolder,
                Recycled = r,
            }).ToList();

    public static List<FileItem> ListNetwork()
    {
        var list = new List<FileItem>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
            list.Add(new FileItem(d.Name.TrimEnd('\\'), d.RootDirectory.FullName, true, -1, DateTime.MinValue, DateTime.MinValue, FileAttributes.Directory) { Detail = "Mapped drive" + Offline(d.Name) });
        foreach (var p in ConfigService.Current.NetworkLocations)
            list.Add(new FileItem(p, p, true, -1, DateTime.MinValue, DateTime.MinValue, FileAttributes.Directory) { Detail = "Saved network location" + Offline(p) });
        return list;
    }

    private static string Offline(string path) => NetworkPaths.StateOf(path) == NetState.Offline ? " (offline)" : "";

    public static List<FileItem> ListArchive(Location loc, CancellationToken ct)
    {
        var entries = ArchiveService.ReadEntries(loc.ArchiveFile!, ArchivePasswords.Get(loc.ArchiveFile!), ct);
        string basePath = loc.ArchiveFile!.TrimEnd('\\') + (loc.ArchiveInner.Length > 0 ? "\\" + loc.ArchiveInner.Replace('/', '\\') : "");
        return ArchiveService.Children(entries, loc.ArchiveInner)
            .Select(e => new FileItem(e.Name, basePath + "\\" + e.Name, e.IsDirectory, e.IsDirectory ? -1 : e.Size,
                e.Modified ?? DateTime.MinValue, e.Modified ?? DateTime.MinValue, e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal, ItemSource.Archive)
            {
                ArchiveKey = e.Key,
                Detail = e.IsDirectory ? null : $"{Format.Size(e.CompressedSize)} packed",
            }).ToList();
    }
}

/// <summary>Passwords typed for encrypted archives, kept in memory for this session only.</summary>
public static class ArchivePasswords
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase);
    public static string? Get(string archive) { lock (Map) return Map.TryGetValue(archive, out var p) ? p : null; }
    public static void Set(string archive, string password) { lock (Map) Map[archive] = password; }
}

/// <summary>Explorer-like ordering: folders first, then the chosen column, ties by natural name.</summary>
public sealed class FileItemComparer : IComparer<FileItem>
{
    private readonly string _column;
    private readonly bool _desc;

    public FileItemComparer(string column, bool descending) { _column = column; _desc = descending; }

    public int Compare(FileItem? a, FileItem? b)
    {
        if (a == null || b == null) return 0;
        if (a.IsContainer != b.IsContainer) return a.IsContainer ? -1 : 1;
        int r = _column switch
        {
            "Size" => a.Size.CompareTo(b.Size),
            "Modified" => a.Modified.CompareTo(b.Modified),
            "Type" => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            "Detail" => string.Compare(a.Detail, b.Detail, StringComparison.OrdinalIgnoreCase),
            _ => 0,
        };
        if (r == 0) r = NaturalComparer.Instance.Compare(a.Name, b.Name);
        return _desc ? -r : r;
    }
}
