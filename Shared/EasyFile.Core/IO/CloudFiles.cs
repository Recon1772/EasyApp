using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace EasyFile.Core.IO;

/// <summary>Sync status of a file in a cloud-synced folder (OneDrive or any other Windows cloud-files provider).</summary>
public enum CloudState { None, Available, AlwaysKeep, OnlineOnly, Syncing, Error }

/// <summary>
/// Reads Windows' cloud-files information. Nothing here opens file contents, so nothing triggers a download.
/// All calls are local (the provider answers through the file system); still, callers run them on a worker.
/// </summary>
public static class CloudFiles
{
    // File attributes Windows sets on cloud placeholders (winnt.h).
    public const FileAttributes Offline = FileAttributes.Offline;                           // 0x1000
    public const FileAttributes RecallOnOpen = (FileAttributes)0x40000;
    public const FileAttributes Pinned = (FileAttributes)0x80000;
    public const FileAttributes Unpinned = (FileAttributes)0x100000;
    public const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>Status from the attributes a folder listing already returns (no extra calls).</summary>
    public static CloudState FromAttributes(FileAttributes a)
    {
        if ((a & Pinned) != 0) return CloudState.AlwaysKeep;
        if ((a & (RecallOnDataAccess | RecallOnOpen | Offline)) != 0) return CloudState.OnlineOnly;
        return CloudState.Available;
    }

    /// <summary>True when the file's data is not on this PC, so reading it would download it.</summary>
    public static bool IsOnlineOnly(FileAttributes a) => (a & (RecallOnDataAccess | RecallOnOpen | Offline)) != 0;

    private static readonly ConcurrentDictionary<string, bool> RootCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the folder is inside a registered sync root. Cached per folder; local folders only.</summary>
    public static bool IsInSyncRoot(string folder)
    {
        if (NetworkPaths.IsNetwork(folder)) return false;
        return RootCache.GetOrAdd(folder, f =>
        {
            try
            {
                var buf = Marshal.AllocHGlobal(1024);
                try { return CfGetSyncRootInfoByPath(f, 0 /* CF_SYNC_ROOT_INFO_BASIC */, buf, 1024, out _) == 0; }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
        });
    }

    /// <summary>
    /// Names in the folder that the provider has not finished syncing (placeholder not "in sync"), from one
    /// directory listing. Read through FindFirstFileEx so the reparse tag comes along; no file is opened.
    /// </summary>
    public static HashSet<string> NotInSync(string folder, CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var h = FindFirstFileExW(Path.Combine(PathParser.ToLongPath(folder), "*"), 1 /* FindExInfoBasic */, out var fd, 0, IntPtr.Zero, 2 /* FIND_FIRST_EX_LARGE_FETCH */);
        if (h == new IntPtr(-1)) return result;
        try
        {
            int n = 0;
            do
            {
                if ((++n & 255) == 0) ct.ThrowIfCancellationRequested();
                if (fd.cFileName is "." or "..") continue;
                uint state = CfGetPlaceholderStateFromFindData(ref fd);
                if (state != 0xFFFFFFFF && (state & 0x1 /* PLACEHOLDER */) != 0 && (state & 0x8 /* IN_SYNC */) == 0)
                    result.Add(fd.cFileName);
            } while (FindNextFileW(h, out fd));
        }
        finally { FindClose(h); }
        return result;
    }

    /// <summary>
    /// For a file that is not in sync: Error when the shell's sync status reports one, Syncing when it reports none,
    /// and None (no icon) when the status can't be read at all, rather than claiming it is syncing.
    /// Reads one shell property (System.SyncTransferStatus); does not open the file.
    /// </summary>
    public static CloudState SyncingOrError(string path)
    {
        try
        {
            var iid = typeof(IShellItem2).GUID;
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
            if (hr != 0 || item == null)
            {
                CoreLog.Info($"Cloud status of {path} unreadable (0x{hr:X8})");
                return CloudState.None;
            }
            try
            {
                var key = SyncTransferStatusKey;
                // No value is normal for an item that is just waiting to sync.
                if (item.GetUInt32(ref key, out uint status) == 0 && (status & 0x10 /* STS_HASERROR */) != 0) return CloudState.Error;
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            CoreLog.Info($"Cloud status of {path} unreadable: {ex.Message}");
            return CloudState.None;
        }
        return CloudState.Syncing;
    }

    /// <summary>
    /// "Always keep on this device" (keep = true) or "Free up space" (keep = false) for one file or folder.
    /// Sets the pinned / unpinned attribute like Explorer does; the provider then downloads or frees the data.
    /// </summary>
    public static void SetKeep(string path, bool keep)
    {
        var a = File.GetAttributes(path);
        var next = keep ? (a | Pinned) & ~Unpinned : (a | Unpinned) & ~Pinned;
        if (next != a) File.SetAttributes(path, next);
    }

    public static string Describe(CloudState s) => s switch
    {
        CloudState.Available => "Available on this device",
        CloudState.AlwaysKeep => "Always kept on this device",
        CloudState.OnlineOnly => "Online-only (downloads when opened)",
        CloudState.Syncing => "Syncing",
        CloudState.Error => "Sync problem: open the provider (e.g. OneDrive) to see why",
        _ => "",
    };

    // PKEY_SyncTransferStatus {FCEFF153-E839-4CF3-A9E7-EA22832094B8}, 103
    private static readonly PROPERTYKEY SyncTransferStatusKey = new() { fmtid = new Guid("FCEFF153-E839-4CF3-A9E7-EA22832094B8"), pid = 103 };

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        public uint dwFileType, dwCreatorType;
        public ushort wFinderFlags;
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        // IShellItem
        void BindToHandler(); void GetParent(); void GetDisplayName(); void GetAttributes(); void Compare();
        // IShellItem2 (in vtable order, up to GetUInt32)
        void GetPropertyStore(); void GetPropertyStoreWithCreateObject(); void GetPropertyStoreForKeys();
        void GetPropertyDescriptionList(); void Update(); void GetProperty(); void GetCLSID(); void GetFileTime();
        void GetInt32();
        void GetString();
        [PreserveSig] int GetUInt32(ref PROPERTYKEY key, out uint value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem2? item);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfGetSyncRootInfoByPath(string path, int infoClass, IntPtr info, uint length, out uint returned);

    [DllImport("cldapi.dll")]
    private static extern uint CfGetPlaceholderStateFromFindData(ref WIN32_FIND_DATAW findData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATAW data, int searchOp, IntPtr filter, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATAW data);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr h);
}
