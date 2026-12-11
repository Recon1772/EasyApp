using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace EasyStart.Services;

/// <summary>One entry of a jump list: a recent document or a task (a program with arguments).</summary>
public sealed record JumpItem(string Name, string Path, string? Arguments)
{
    /// <summary>Tasks run a program; documents are opened with the app.</summary>
    public bool IsTask => Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
}

public sealed class JumpListData
{
    public List<JumpItem> Recent { get; init; } = new();
    public List<JumpItem> Tasks { get; init; } = new();
    /// <summary>The app's program, used to open documents with it; null for packaged apps.</summary>
    public string? Exe { get; init; }
}

/// <summary>
/// Reads Windows' own jump-list data for an app:
///  - recent and frequent documents through IApplicationDocumentLists (documented shell API), by the
///    app's AppUserModelID; when that has nothing, recent files from the Recent folder whose type opens
///    with the app's program;
///  - tasks ("New window" and so on) from %APPDATA%\Microsoft\Windows\Recent\CustomDestinations. Windows
///    has no public API to read these, so the files are read only, and any surprise gives no tasks.
/// Everything runs on the shell STA worker and never throws to the caller.
/// </summary>
public static class JumpListService
{
    private const int MaxItems = 10;
    private static readonly Dictionary<string, (DateTime At, JumpListData Data)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (DateTime Stamp, List<TaskLink> Links)> TaskFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when "Show recently opened items in Start, Jump Lists and File Explorer" is off in Windows
    /// settings: Windows then keeps no recent items, so there are none to show.
    /// </summary>
    public static bool RecentTrackingOff
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
                return k?.GetValue("Start_TrackDocs") is int v && v == 0;
            }
            catch { return false; }
        }
    }

    public static Task<JumpListData> GetAsync(string appTarget, string appName) =>
        StaWorker.Shell.Invoke(() =>
        {
            lock (Cache)
                if (Cache.TryGetValue(appTarget, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromSeconds(20)) return hit.Data;
            var data = Load(appTarget, appName);
            lock (Cache) Cache[appTarget] = (DateTime.UtcNow, data);
            return data;
        });

    /// <summary>
    /// Clears Windows' recent items for every app (Recent folder and jump lists), the documented way:
    /// SHAddToRecentDocs with a null item. Pinned jump-list items in EasyStart are kept.
    /// </summary>
    public static void ClearRecent()
    {
        SHAddToRecentDocs(SHARD_PIDL, IntPtr.Zero);
        lock (Cache) Cache.Clear();
        Log.Info("Recent items cleared (SHAddToRecentDocs)");
    }

    private static JumpListData Load(string target, string name)
    {
        try
        {
            bool packaged = target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase);
            string? exe = packaged ? null : LinkTarget(target);
            string? appId = packaged ? target["shell:AppsFolder\\".Length..] : LinkAppId(target);
            if (string.IsNullOrEmpty(appId) && AppIndexService.AppIds.TryGetValue(name, out var id)) appId = id;

            var recent = new List<JumpItem>();
            if (!string.IsNullOrEmpty(appId)) recent = DocumentList(appId);
            if (recent.Count == 0 && exe != null) recent = RecentByProgram(exe);

            var tasks = exe != null || appId != null ? Tasks(exe, appId) : new();
            return new JumpListData { Recent = recent, Tasks = tasks, Exe = exe };
        }
        catch (Exception ex)
        {
            Log.Warn($"Jump list for {name} failed: {ex.Message}");
            return new JumpListData();
        }
    }

    // ---- Recent / frequent documents ---------------------------------------------------------

    private static List<JumpItem> DocumentList(string appId)
    {
        var result = new List<JumpItem>();
        IApplicationDocumentLists? lists = null;
        try
        {
            lists = (IApplicationDocumentLists)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ApplicationDocumentLists)!)!;
            lists.SetAppID(appId);
            foreach (int type in new[] { ADLT_RECENT, ADLT_FREQUENT })
            {
                var iid = typeof(IObjectArray).GUID;
                if (lists.GetList(type, MaxItems, ref iid, out var obj) != 0 || obj is not IObjectArray array) continue;
                try
                {
                    array.GetCount(out uint count);
                    for (uint i = 0; i < count && result.Count < MaxItems; i++)
                    {
                        var itemIid = typeof(IShellItem).GUID;
                        try
                        {
                            array.GetAt(i, ref itemIid, out var o);
                            if (o is not IShellItem item) continue;
                            string? path = DisplayName(item, SIGDN_FILESYSPATH);
                            string? title = DisplayName(item, SIGDN_NORMALDISPLAY);
                            Marshal.ReleaseComObject(item);
                            if (path == null || result.Any(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                            if (!File.Exists(path) && !Directory.Exists(path)) continue;
                            result.Add(new JumpItem(title ?? System.IO.Path.GetFileName(path), path, null));
                        }
                        catch { /* an item that is not a plain shell item (e.g. a link): skip it */ }
                    }
                }
                finally { Marshal.ReleaseComObject(array); }
            }
        }
        catch (Exception ex) { Log.Warn($"Document list for {appId} failed: {ex.Message}"); }
        finally { if (lists != null) Marshal.ReleaseComObject(lists); }
        return result;
    }

    private static string? DisplayName(IShellItem item, uint sigdn)
    {
        try
        {
            item.GetDisplayName(sigdn, out IntPtr p);
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch { return null; }
    }

    /// <summary>Fallback for apps without a document list: recent files whose type opens with <paramref name="exe"/>.</summary>
    private static List<JumpItem> RecentByProgram(string exe)
    {
        var result = new List<JumpItem>();
        try
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            var byExt = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(150))
            {
                if (result.Count >= MaxItems) break;
                string? file = LinkTarget(link.FullName);
                if (file == null || !File.Exists(file)) continue;
                string ext = System.IO.Path.GetExtension(file);
                if (ext.Length == 0) continue;
                if (!byExt.TryGetValue(ext, out bool match))
                    byExt[ext] = match = string.Equals(AssocExe(ext), exe, StringComparison.OrdinalIgnoreCase);
                if (match && !result.Any(r => r.Path.Equals(file, StringComparison.OrdinalIgnoreCase)))
                    result.Add(new JumpItem(System.IO.Path.GetFileName(file), file, null));
            }
        }
        catch (Exception ex) { Log.Warn($"Recent files for {exe} failed: {ex.Message}"); }
        return result;
    }

    private static string? AssocExe(string ext)
    {
        uint size = 1024;
        var sb = new StringBuilder((int)size);
        return AssocQueryString(0, ASSOCSTR_EXECUTABLE, ext, null, sb, ref size) == 0 ? sb.ToString() : null;
    }

    // ---- Tasks (CustomDestinations) ------------------------------------------------------------

    public sealed record TaskLink(string Title, string Path, string Arguments, string? AppId);

    /// <summary>The tasks of the CustomDestinations file whose links start this app.</summary>
    private static List<JumpItem> Tasks(string? exe, string? appId)
    {
        string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Recent), "CustomDestinations");
        if (!Directory.Exists(dir)) return new();
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*.customDestinations-ms").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var links = ReadTaskFile(file);
            bool mine = links.Any(l => exe != null && l.Path.Equals(exe, StringComparison.OrdinalIgnoreCase)
                                    || appId != null && string.Equals(l.AppId, appId, StringComparison.OrdinalIgnoreCase));
            // Only tasks that start a program that exists: packaged apps' tasks point at shell ids, and
            // links to other shortcuts may need a verb (e.g. "Run as administrator") a link can't carry.
            if (mine)
                return links.Where(l => l.Title.Length > 0 && l.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(l.Path)).Take(MaxItems)
                    .Select(l => new JumpItem(l.Title, l.Path, l.Arguments)).ToList();
        }
        return new();
    }

    private static List<TaskLink> ReadTaskFile(FileInfo file)
    {
        lock (TaskFiles)
            if (TaskFiles.TryGetValue(file.FullName, out var hit) && hit.Stamp == file.LastWriteTimeUtc) return hit.Links;
        List<TaskLink> links;
        try { links = ParseCustomDestinations(File.ReadAllBytes(file.FullName)); }
        catch (Exception ex) { Log.Warn($"Reading {file.Name} failed: {ex.Message}"); links = new(); }
        lock (TaskFiles) TaskFiles[file.FullName] = (file.LastWriteTimeUtc, links);
        return links;
    }

    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    private const uint CategoryFooter = 0xBABFFBAB;

    /// <summary>
    /// The task links (category type 2) of a .customDestinations-ms file. Layout: version, category
    /// count, reserved; then per category its type (0 = named list, 1 = known list, 2 = tasks), the
    /// name for type 0, the entry count, the entries (a CLSID followed by that object's saved
    /// stream: a serialized shell link) and a footer. Returns what it read before anything unexpected.
    /// </summary>
    public static List<TaskLink> ParseCustomDestinations(byte[] data)
    {
        var result = new List<TaskLink>();
        IStream stream = SHCreateMemStream(data, (uint)data.Length) ?? throw new InvalidOperationException("SHCreateMemStream failed");
        try
        {
            if (ReadInt(stream) != 2) return result; // format version
            int categories = ReadInt(stream);
            ReadInt(stream);
            for (int c = 0; c < categories && c < 64; c++)
            {
                int type = ReadInt(stream);
                if (type == 1) { ReadInt(stream); }                     // known category: no entries
                else if (type is 0 or 2)
                {
                    if (type == 0) { int len = ReadShort(stream); Skip(stream, len * 2); }
                    int count = ReadInt(stream);
                    if (count is < 0 or > 500) return result;
                    for (int i = 0; i < count; i++)
                    {
                        if (new Guid(ReadBytes(stream, 16)) != CLSID_ShellLink) return result; // can't know its length
                        var link = LoadLink(stream);
                        if (link == null) return result;
                        if (type == 2) result.Add(link);
                    }
                }
                else return result;
                if ((uint)ReadInt(stream) != CategoryFooter) return result;
            }
        }
        catch { /* truncated or unknown layout: keep what was read */ }
        finally { Marshal.ReleaseComObject(stream); }
        return result;
    }

    /// <summary>Loads one shell link from the stream's position (which ends up just after it).</summary>
    private static TaskLink? LoadLink(IStream stream)
    {
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink)!)!;
        try
        {
            if (((IPersistStream)link).Load(stream) != 0) return null;
            var sl = (IShellLinkW)link;
            var sb = new StringBuilder(1024);
            sl.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            string path = sb.ToString();
            sb.Clear();
            sl.GetArguments(sb, sb.Capacity);
            string args = sb.ToString();

            string title = "", appId = "";
            bool separator = false;
            if (link is IPropertyStore props)
            {
                title = Indirect(StringProp(props, PKEY_Title) ?? "");
                appId = StringProp(props, PKEY_AppUserModel_ID) ?? "";
                separator = BoolProp(props, PKEY_AppUserModel_IsDestListSeparator);
            }
            if (title.Length == 0) { sb.Clear(); sl.GetDescription(sb, sb.Capacity); title = Indirect(sb.ToString()); }
            return new TaskLink(separator ? "" : title, path, args, appId.Length > 0 ? appId : null);
        }
        catch { return null; }
        finally { Marshal.ReleaseComObject(link); }
    }

    /// <summary>"@shell32.dll,-123" style strings are resolved; anything else is returned as is.</summary>
    private static string Indirect(string s)
    {
        if (!s.StartsWith('@')) return s;
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(s, sb, (uint)sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : "";
    }

    private static byte[] ReadBytes(IStream s, int n)
    {
        var buf = new byte[n];
        IntPtr read = Marshal.AllocCoTaskMem(4);
        try
        {
            s.Read(buf, n, read);
            if (Marshal.ReadInt32(read) != n) throw new EndOfStreamException();
            return buf;
        }
        finally { Marshal.FreeCoTaskMem(read); }
    }

    private static int ReadInt(IStream s) => BitConverter.ToInt32(ReadBytes(s, 4));
    private static int ReadShort(IStream s) => BitConverter.ToUInt16(ReadBytes(s, 2));
    private static void Skip(IStream s, int n) => s.Seek(n, 1 /* STREAM_SEEK_CUR */, IntPtr.Zero);

    // ---- Shortcut helpers ------------------------------------------------------------------------

    /// <summary>The program or file a .lnk points to, or null.</summary>
    public static string? LinkTarget(string lnk)
    {
        if (!lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(lnk)) return null;
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink)!)!;
        try
        {
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch { return null; }
        finally { Marshal.ReleaseComObject(link); }
    }

    /// <summary>The AppUserModelID stored in a shortcut, or null when it has none.</summary>
    private static string? LinkAppId(string lnk)
    {
        if (!File.Exists(lnk)) return null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreFromParsingName(lnk, IntPtr.Zero, 0, ref iid, out var props);
            try { return StringProp(props, PKEY_AppUserModel_ID) is { Length: > 0 } id ? id : null; }
            finally { Marshal.ReleaseComObject(props); }
        }
        catch { return null; }
    }

    private static string? StringProp(IPropertyStore props, PROPERTYKEY key)
    {
        if (props.GetValue(ref key, out var v) != 0) return null;
        try { return v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : null; }
        finally { PropVariantClear(ref v); }
    }

    private static bool BoolProp(IPropertyStore props, PROPERTYKEY key)
    {
        if (props.GetValue(ref key, out var v) != 0) return false;
        try { return v.vt == 11 /* VT_BOOL */ && (short)v.p.ToInt64() != 0; }
        finally { PropVariantClear(ref v); }
    }

    // ---- Interop -------------------------------------------------------------------------------

    private static readonly Guid CLSID_ApplicationDocumentLists = new("86bec222-30f2-47e0-9f25-60d11cd75c28");
    private const int ADLT_RECENT = 0, ADLT_FREQUENT = 1;
    private const uint SIGDN_NORMALDISPLAY = 0, SIGDN_FILESYSPATH = 0x80058000;
    private const uint SHARD_PIDL = 1;
    private const int ASSOCSTR_EXECUTABLE = 2;

    private static readonly PROPERTYKEY PKEY_Title = new(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);
    private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    private static readonly PROPERTYKEY PKEY_AppUserModel_IsDestListSeparator = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 6);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PROPERTYKEY
    {
        public readonly Guid fmtid;
        public readonly uint pid;
        public PROPERTYKEY(Guid f, uint p) { fmtid = f; pid = p; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        private ushort r1, r2, r3;
        public IntPtr p;
        private IntPtr p2;
    }

    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDocumentLists
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int GetList(int listType, uint itemsDesired, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attribs);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistStream
    {
        void GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load(IStream stream);
        [PreserveSig] int Save(IStream stream, [MarshalAs(UnmanagedType.Bool)] bool clearDirty);
        [PreserveSig] int GetSizeMax(out long size);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        void Commit();
    }

    [DllImport("shell32.dll")]
    private static extern void SHAddToRecentDocs(uint flags, IntPtr pv);

    [DllImport("shlwapi.dll")]
    private static extern IStream? SHCreateMemStream(byte[] init, uint size);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, uint cch, IntPtr reserved);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder? output, ref uint cch);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr pbc, int flags, ref Guid riid, out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);
}
