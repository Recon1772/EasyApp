using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace EasyFile.Core.IO;

public sealed record RecycledItem(string OriginalPath, DateTime DeletedUtc, long Size, string InfoFile, string DataFile)
{
    public bool IsDirectory => Directory.Exists(DataFile);
    public string Name => Path.GetFileName(OriginalPath);
    public string OriginalFolder => Path.GetDirectoryName(OriginalPath) ?? "";
}

public interface IRecycleBin
{
    /// <summary>Sends items to the Recycle Bin. Never falls back to permanent deletion.</summary>
    bool Recycle(IReadOnlyList<string> paths, out string? error);
    /// <summary>Restores the most recent recycled copy of originalPath deleted at or after deletedAfterUtc.</summary>
    bool TryRestore(string originalPath, DateTime deletedAfterUtc, out string? error);
    IReadOnlyList<RecycledItem> List();
}

/// <summary>
/// Recycle Bin via SHFileOperation (FOF_ALLOWUNDO). Restore reads the bin's own index files
/// ($I...) in X:\$Recycle.Bin\&lt;SID&gt; and moves the matching $R... item back, which is exactly
/// what Explorer's "Restore" does, so undo works without any undocumented shell calls.
/// </summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    public static readonly WindowsRecycleBin Instance = new();

    /// <summary>Owner window for the shell's own "too big for the Recycle Bin" warning.</summary>
    public static IntPtr OwnerWindow { get; set; }

    /// <summary>False (with the reason) when the bin can't take this item, so it would be deleted for good instead.</summary>
    public static bool CanTake(string path, out string? why)
    {
        if (!DriveHasRecycleBin(path, out why)) return false;
        if (path.Length >= 260)
        {
            why = $"\"{Path.GetFileName(path)}\" has a path longer than 260 characters, which the Windows Recycle Bin cannot take. Shorten the path, or use Shift+Delete to delete it permanently.";
            return false;
        }
        return true;
    }

    public bool Recycle(IReadOnlyList<string> paths, out string? error)
    {
        error = null;
        if (paths.Count == 0) return true;
        foreach (var p in paths)
        {
            if (!CanTake(p, out var why))
            {
                error = why;
                return false;
            }
        }

        var sb = new StringBuilder();
        foreach (var p in paths) sb.Append(Path.GetFullPath(p).TrimEnd('\\')).Append('\0');
        sb.Append('\0');
        var op = new SHFILEOPSTRUCT
        {
            hwnd = OwnerWindow,
            wFunc = FO_DELETE,
            pFrom = sb.ToString(),
            // WANTNUKEWARNING: if Windows would have to delete permanently (item too big for the
            // bin), it asks the user instead of silently destroying the file.
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING,
        };
        int rc = SHFileOperation(ref op);
        if (op.fAnyOperationsAborted) { error = "Cancelled. Nothing more was deleted."; return false; }
        if (rc != 0)
        {
            error = rc switch
            {
                0x7C or 0x2 or 0x3 => "One of the items no longer exists.",
                0x5 or 0x78 => "Access denied while moving to the Recycle Bin.",
                0x20 => "An item is in use by another program.",
                _ => $"Windows could not move the items to the Recycle Bin (code 0x{rc:X}).",
            };
            return false;
        }
        return true;
    }

    public static bool DriveHasRecycleBin(string path, out string? error)
    {
        error = null;
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
            if (root.StartsWith(@"\\"))
            {
                error = "Network locations have no Recycle Bin. Use Shift+Delete to delete permanently (you will be asked to confirm).";
                return false;
            }
            var di = new DriveInfo(root);
            if (di.DriveType != DriveType.Fixed)
            {
                error = $"Drive {root.TrimEnd('\\')} ({di.DriveType}) has no Recycle Bin. Use Shift+Delete to delete permanently (you will be asked to confirm).";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? Sid()
    {
        try { return WindowsIdentity.GetCurrent().User?.Value; } catch { return null; }
    }

    private static IEnumerable<string> BinFolders()
    {
        string? sid = Sid();
        if (sid == null) yield break;
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = d.DriveType == DriveType.Fixed && d.IsReady; } catch { ok = false; }
            if (!ok) continue;
            string bin = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", sid);
            if (Directory.Exists(bin)) yield return bin;
        }
    }

    private static readonly EnumerationOptions AllFiles = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    public IReadOnlyList<RecycledItem> List()
    {
        var list = new List<RecycledItem>();
        foreach (var bin in BinFolders())
        {
            IEnumerable<string> infos;
            try { infos = Directory.EnumerateFiles(bin, "$I*", AllFiles).ToList(); }
            catch { continue; }
            foreach (var info in infos)
            {
                var item = ReadInfo(info);
                if (item != null && (File.Exists(item.DataFile) || Directory.Exists(item.DataFile))) list.Add(item);
            }
        }
        return list;
    }

    /// <summary>Parses a $I file (Vista/7 v1 layout and Windows 10+ v2 layout).</summary>
    public static RecycledItem? ReadInfo(string infoFile)
    {
        try
        {
            byte[] b = File.ReadAllBytes(infoFile);
            if (b.Length < 24) return null;
            long version = BitConverter.ToInt64(b, 0);
            long size = BitConverter.ToInt64(b, 8);
            long ft = BitConverter.ToInt64(b, 16);
            string path;
            if (version == 2)
            {
                int chars = BitConverter.ToInt32(b, 24);
                path = Encoding.Unicode.GetString(b, 28, Math.Min(chars * 2, b.Length - 28)).TrimEnd('\0');
            }
            else
            {
                path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24)).Split('\0')[0];
            }
            string dir = Path.GetDirectoryName(infoFile)!;
            string data = Path.Combine(dir, "$R" + Path.GetFileName(infoFile)[2..]);
            return new RecycledItem(path, DateTime.FromFileTimeUtc(ft), size, infoFile, data);
        }
        catch
        {
            return null;
        }
    }

    public bool TryRestore(string originalPath, DateTime deletedAfterUtc, out string? error)
    {
        error = null;
        // Several bin items can share an original path (e.g. a replaced file and the copy that
        // replaced it, recycled later by undo). The right one is the one deleted closest to the
        // moment the undo step recorded.
        var match = List()
            .Where(i => string.Equals(i.OriginalPath.TrimEnd('\\'), originalPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                        && i.DeletedUtc >= deletedAfterUtc.AddSeconds(-5))
            .OrderBy(i => Math.Abs((i.DeletedUtc - deletedAfterUtc).Ticks))
            .FirstOrDefault();
        if (match == null)
        {
            error = $"\"{Path.GetFileName(originalPath)}\" is no longer in the Recycle Bin.";
            return false;
        }
        return Restore(match, out error);
    }

    public static bool Restore(RecycledItem item, out string? error)
    {
        error = null;
        try
        {
            if (File.Exists(item.OriginalPath) || Directory.Exists(item.OriginalPath))
            {
                error = $"Cannot restore \"{item.Name}\": an item with that name is already in {item.OriginalFolder}.";
                return false;
            }
            Directory.CreateDirectory(item.OriginalFolder);
            if (Directory.Exists(item.DataFile)) Directory.Move(item.DataFile, item.OriginalPath);
            else File.Move(item.DataFile, item.OriginalPath);
            try { File.Delete(item.InfoFile); } catch { }
            Notify(item.OriginalPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ErrorText.Friendly(ex, item.OriginalPath);
            return false;
        }
    }

    public static bool DeletePermanently(RecycledItem item, out string? error)
    {
        error = null;
        try
        {
            if (Directory.Exists(item.DataFile)) Directory.Delete(item.DataFile, true);
            else if (File.Exists(item.DataFile)) { File.SetAttributes(item.DataFile, FileAttributes.Normal); File.Delete(item.DataFile); }
            if (File.Exists(item.InfoFile)) File.Delete(item.InfoFile);
            return true;
        }
        catch (Exception ex)
        {
            error = ErrorText.Friendly(ex, item.OriginalPath);
            return false;
        }
    }

    public static bool Empty(IntPtr owner, out string? error)
    {
        error = null;
        int hr = SHEmptyRecycleBin(owner, null, SHERB_NOCONFIRMATION | SHERB_NOSOUND);
        if (hr != 0 && hr != unchecked((int)0x8000FFFF)) // E_UNEXPECTED = already empty
        {
            error = $"Emptying the Recycle Bin failed (0x{hr:X8}).";
            return false;
        }
        return true;
    }

    private static void Notify(string path)
    {
        try { SHChangeNotify(0x00002000 /* SHCNE_CREATE */ | 0x00000008 /* MKDIR */, 0x0005 /* SHCNF_PATHW */, path, null); } catch { }
    }

    // ---- interop ------------------------------------------------------------------------
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOSOUND = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, uint flags, string? item1, string? item2);
}
