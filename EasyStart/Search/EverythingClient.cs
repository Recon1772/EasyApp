using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using EasyStart.Interop;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>
/// Asks a running Everything (voidtools) for file names through its window-message interface
/// (EVERYTHING_IPC_QUERY2 over WM_COPYDATA), the same thing its SDK DLL does, so nothing has to be
/// bundled. The reply comes back as WM_COPYDATA to a message-only window made on the calling thread
/// for the length of one query. Returns null when Everything isn't running or doesn't answer.
/// </summary>
public static class EverythingClient
{
    private static readonly string[] WindowClasses = { "EVERYTHING_TASKBAR_NOTIFICATION", "EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)" };
    private const string ReplyClass = "EasyStartEverythingReply";
    private const int CopyDataQuery2W = 18;
    private const uint ReplyId = 0x4E53_4556;       // our own tag for the reply's dwData
    private const uint RequestFileName = 0x1, RequestPath = 0x2, RequestFullPath = 0x4;
    private const uint ItemFolder = 0x1, ItemDrive = 0x2;
    private const uint SortNameAscending = 1;
    private const uint SmtoAbortIfHung = 0x2, QsAllInput = 0x04FF, PmRemove = 0x1;

    private static readonly NativeMethods.WndProc Proc = WindowProc;   // kept alive for the window class
    private static readonly object RegisterLock = new();
    private static bool _registered;
    [ThreadStatic] private static byte[]? _reply;

    /// <summary>The Everything window to talk to, or zero when it isn't running.</summary>
    public static IntPtr FindEverything()
    {
        foreach (var cls in WindowClasses)
        {
            var hwnd = NativeMethods.FindWindow(cls, null);
            if (hwnd != IntPtr.Zero) return hwnd;
        }
        return IntPtr.Zero;
    }

    /// <summary>Up to <paramref name="max"/> matches (full path, folder?), or null if Everything is unavailable.</summary>
    public static List<(string Path, bool Folder)>? Search(string text, int max, TimeSpan timeout, CancellationToken ct)
    {
        var everything = FindEverything();
        if (everything == IntPtr.Zero) return null;
        if (!EnsureClass()) return null;

        var hwnd = NativeMethods.CreateWindowEx(0, ReplyClass, "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, NativeMethods.GetModuleHandle(null), IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return null;
        _reply = null;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            byte[] query = BuildQuery(hwnd, text, max);
            buffer = Marshal.AllocHGlobal(query.Length);
            Marshal.Copy(query, 0, buffer, query.Length);
            var cds = new NativeMethods.COPYDATASTRUCT { dwData = new IntPtr(CopyDataQuery2W), cbData = query.Length, lpData = buffer };
            if (NativeMethods.SendMessageTimeout(everything, NativeMethods.WM_COPYDATA, hwnd, ref cds, SmtoAbortIfHung, (uint)timeout.TotalMilliseconds, out var ok) == IntPtr.Zero
                || ok == IntPtr.Zero)
                return null;

            // Everything answers later with WM_COPYDATA; sent messages are delivered while we peek.
            var sw = Stopwatch.StartNew();
            while (_reply == null && sw.Elapsed < timeout)
            {
                ct.ThrowIfCancellationRequested();
                NativeMethods.MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 30, QsAllInput);
                while (NativeMethods.PeekMessage(out var m, IntPtr.Zero, 0, 0, PmRemove))
                {
                    NativeMethods.TranslateMessage(ref m);
                    NativeMethods.DispatchMessage(ref m);
                }
            }
            return _reply == null ? null : ParseReply(_reply);
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            NativeMethods.DestroyWindow(hwnd);
            _reply = null;
        }
    }

    /// <summary>EVERYTHING_IPC_QUERY2: seven DWORDs, then the search text as a null-terminated UTF-16 string.</summary>
    public static byte[] BuildQuery(IntPtr replyHwnd, string text, int max)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write((uint)replyHwnd.ToInt64());  // reply_hwnd (window handles fit in 32 bits)
        w.Write(ReplyId);                    // reply_copydata_message
        w.Write(0u);                         // search_flags: no case, whole word, path or regex
        w.Write(0u);                         // offset
        w.Write((uint)max);                  // max_results
        w.Write(RequestFullPath);            // request_flags
        w.Write(SortNameAscending);          // sort_type
        w.Write(Encoding.Unicode.GetBytes(text + "\0"));
        return ms.ToArray();
    }

    /// <summary>
    /// Reads EVERYTHING_IPC_LIST2: five DWORDs (total, count, offset, request_flags, sort), then per item
    /// (flags, data_offset). Each item's data holds the requested strings in flag order, each as a DWORD
    /// length + that many UTF-16 chars + a null.
    /// </summary>
    public static List<(string Path, bool Folder)> ParseReply(byte[] data)
    {
        var list = new List<(string, bool)>();
        if (data.Length < 20) return list;
        uint count = BitConverter.ToUInt32(data, 4), flags = BitConverter.ToUInt32(data, 12);
        if ((flags & RequestFullPath) == 0) return list;
        for (int i = 0; i < count && 20 + i * 8 + 8 <= data.Length; i++)
        {
            uint itemFlags = BitConverter.ToUInt32(data, 20 + i * 8);
            int p = (int)BitConverter.ToUInt32(data, 20 + i * 8 + 4);
            if ((itemFlags & ItemDrive) != 0) continue;
            string? path = null;
            foreach (var f in new[] { RequestFileName, RequestPath, RequestFullPath })
            {
                if ((flags & f) == 0) continue;
                if (p < 0 || p + 4 > data.Length) break;
                int len = (int)BitConverter.ToUInt32(data, p);
                if (len < 0 || p + 4 + len * 2 > data.Length) break;
                if (f == RequestFullPath) { path = Encoding.Unicode.GetString(data, p + 4, len * 2); break; }
                p += 4 + (len + 1) * 2;
            }
            if (!string.IsNullOrEmpty(path)) list.Add((path, (itemFlags & ItemFolder) != 0));
        }
        return list;
    }

    private static bool EnsureClass()
    {
        lock (RegisterLock)
        {
            if (_registered) return true;
            var wc = new NativeMethods.WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
                lpfnWndProc = Proc,
                hInstance = NativeMethods.GetModuleHandle(null),
                lpszClassName = ReplyClass,
            };
            _registered = NativeMethods.RegisterClassEx(ref wc) != 0;
            if (!_registered) Log.Warn($"Everything: RegisterClassEx failed ({Marshal.GetLastWin32Error()})");
            return _registered;
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == NativeMethods.WM_COPYDATA)
        {
            var cds = Marshal.PtrToStructure<NativeMethods.COPYDATASTRUCT>(l);
            if ((uint)cds.dwData.ToInt64() == ReplyId && cds.cbData > 0)
            {
                // The data is only valid during this message, so copy it out.
                var bytes = new byte[cds.cbData];
                Marshal.Copy(cds.lpData, bytes, 0, cds.cbData);
                _reply = bytes;
                return new IntPtr(1);
            }
        }
        return NativeMethods.DefWindowProc(hwnd, msg, w, l);
    }
}
