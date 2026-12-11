using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using EasyFile.Services;

namespace EasyFile.Interop;

/// <summary>
/// Hosts the Windows preview handler registered for a file type (PDF, Office, fonts…), the same
/// component Explorer's preview pane uses. Nothing is bundled: if Windows has no handler for the
/// type, there is simply no rich preview. Handlers run out of process in prevhost.exe, so a broken one
/// can't crash this app.
/// </summary>
public sealed class PreviewHandlerHost : HwndHost
{
    private const string HandlerKey = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private IntPtr _child;
    private IPreviewHandler? _handler;
    private object? _comObject;
    private IStream? _stream;

    public static Guid? FindHandler(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext.Length == 0) return null;
        string? Read(string sub)
        {
            try
            {
                using var k = Registry.ClassesRoot.OpenSubKey(sub + @"\shellex\" + HandlerKey);
                return k?.GetValue(null) as string;
            }
            catch { return null; }
        }
        string? clsid = Read(ext) ?? Read(@"SystemFileAssociations\" + ext);
        if (clsid == null)
        {
            try
            {
                using var k = Registry.ClassesRoot.OpenSubKey(ext);
                if (k?.GetValue(null) is string progId && progId.Length > 0) clsid = Read(progId);
            }
            catch { }
        }
        return Guid.TryParse(clsid, out var g) ? g : null;
    }

    public bool Load(string path)
    {
        // A call into the handler process pumps messages, so a new selection can arrive while one is still running:
        // remember it and load it once that call returns (see CallScope).
        if (_calls > 0) { _pending = path; _unloadWanted = false; return true; }
        Release();
        var clsid = FindHandler(path);
        if (clsid == null) return false;
        using var scope = new CallScope(this);
        try
        {
            // Out of process, in Windows' preview host (prevhost.exe), as Explorer does: a handler that hangs or
            // crashes takes down that host, not this app. A handler that can't run there gets no rich preview.
            Guid cls = clsid.Value, unknown = IUnknownId;
            int hr = CoCreateInstance(ref cls, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref unknown, out _comObject);
            if (hr != 0 || _comObject == null)
            {
                Log.Info($"Preview handler for {Path.GetExtension(path)} can't run out of process (0x{hr:X8}); no rich preview");
                _comObject = null;
                return false;
            }
            if (_comObject is IInitializeWithFile f) f.Initialize(path, 0);
            else if (_comObject is IInitializeWithStream s)
            {
                if (SHCreateStreamOnFileEx(path, 0 /* STGM_READ */ | 0x40 /* STGM_SHARE_DENY_NONE */, 0, false, null, out _stream) != 0) { Release(); return false; }
                s.Initialize(_stream!, 0);
            }
            else if (_comObject is IInitializeWithItem i)
            {
                Guid iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item) != 0) { Release(); return false; }
                try { i.Initialize(item, 0); }
                finally { Marshal.ReleaseComObject(item); } // the handler keeps its own reference
            }
            else { Release(); return false; }
            _handler = (IPreviewHandler)_comObject;
            if (_child != IntPtr.Zero) Show();
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException)
        {
            // Includes the handler process crashing or dying (RPC_E_DISCONNECTED, RPC_S_SERVER_UNAVAILABLE).
            Log.Warn($"Preview handler failed for {Path.GetFileName(path)}: {ex.Message}");
            Release();
            return false;
        }
    }

    private void Show()
    {
        if (_handler == null || _child == IntPtr.Zero) return;
        using var scope = new CallScope(this);
        try
        {
            var r = ClientRect();
            _handler.SetWindow(_child, ref r);
            _handler.DoPreview();
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            Log.Warn("DoPreview failed (handler process stopped?): " + ex.Message);
            Release();
        }
    }

    // ---- calls into the handler process --------------------------------------------------------

    private static readonly Guid IUnknownId = new("00000000-0000-0000-C000-000000000046");
    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private int _calls;          // calls into the handler now running (nested ones count too)
    private string? _pending;    // file picked while a call ran; loaded when it returns
    private bool _unloadWanted;  // Unload asked for while a call ran

    /// <summary>Marks a call into the handler; at the end of the outermost one, does the Unload/Load that waited for it.</summary>
    private sealed class CallScope : IDisposable
    {
        private readonly PreviewHandlerHost _host;
        public CallScope(PreviewHandlerHost host) { _host = host; host._calls++; }
        public void Dispose()
        {
            if (--_host._calls > 0) return;
            if (_host._unloadWanted) { _host._unloadWanted = false; _host.Release(); }
            if (_host._pending is { } next)
            {
                _host._pending = null;
                _host.Dispatcher.BeginInvoke(() => _host.Load(next));
            }
        }
    }

    private RECT ClientRect()
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return new RECT { Left = 0, Top = 0, Right = (int)(ActualWidth * dpi.DpiScaleX), Bottom = (int)(ActualHeight * dpi.DpiScaleY) };
    }

    public void Unload()
    {
        _pending = null;
        if (_calls > 0) { _unloadWanted = true; return; } // a call is still running; done when it returns
        Release();
    }

    private void Release()
    {
        if (_handler != null)
        {
            try { _handler.Unload(); }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException) { Log.Info("Preview handler Unload: " + ex.Message); }
        }
        if (_comObject != null) Marshal.FinalReleaseComObject(_comObject);
        if (_stream != null) Marshal.FinalReleaseComObject(_stream);
        _handler = null;
        _comObject = null;
        _stream = null;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _child = CreateWindowEx(0, "static", "", 0x40000000 /* WS_CHILD */ | 0x10000000 /* WS_VISIBLE */ | 0x02000000 /* WS_CLIPCHILDREN */,
            0, 0, 10, 10, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_handler != null) Dispatcher.BeginInvoke(Show);
        return new HandleRef(this, _child);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        Unload();
        DestroyWindow(hwnd.Handle);
        _child = IntPtr.Zero;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_handler == null || _calls > 0) return; // DoPreview still running; it got the size it had then
        using var scope = new CallScope(this);
        try { var r = ClientRect(); _handler.SetRect(ref r); }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException) { Log.Info("Preview handler SetRect: " + ex.Message); }
    }

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandler
    {
        void SetWindow(IntPtr hwnd, ref RECT rect);
        void SetRect(ref RECT rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr hwnd);
        [PreserveSig] uint TranslateAccelerator(ref MSG msg);
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithFile { void Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode); }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream { void Initialize(IStream stream, uint mode); }

    [ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithItem { void Initialize(IShellItem item, uint mode); }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attrs, [MarshalAs(UnmanagedType.Bool)] bool create, IStream? template, out IStream stream);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItem item);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? obj);
}

/// <summary>Reads shell properties (media duration, video size) through IPropertyStore.</summary>
public static class ShellProperties
{
    public static readonly (Guid Fmt, uint Pid) Duration = (new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), 3);
    public static readonly (Guid Fmt, uint Pid) FrameWidth = (new Guid("64440491-4C8B-11D1-8B70-080036B11A03"), 3);
    public static readonly (Guid Fmt, uint Pid) FrameHeight = (new Guid("64440491-4C8B-11D1-8B70-080036B11A03"), 4);
    public static readonly (Guid Fmt, uint Pid) BitRate = (new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), 4);

    public static ulong? GetUInt(string path, (Guid Fmt, uint Pid) key)
    {
        IPropertyStore? store = null;
        try
        {
            Guid iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0x40 /* GPS_BESTEFFORT */, ref iid, out store) != 0 || store == null) return null;
            var pk = new PROPERTYKEY { fmtid = key.Fmt, pid = key.Pid };
            var pv = new PROPVARIANT();
            if (store.GetValue(ref pk, ref pv) != 0) return null;
            try
            {
                return pv.vt switch
                {
                    19 => pv.u32,          // VT_UI4
                    21 => pv.u64,          // VT_UI8
                    20 => (ulong)pv.u64,   // VT_I8
                    _ => null,
                };
            }
            finally { PropVariantClear(ref pv); }
        }
        catch { return null; }
        finally { if (store != null) Marshal.ReleaseComObject(store); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint u32;
        [FieldOffset(8)] public ulong u64;
        [FieldOffset(8)] public IntPtr ptr;
        [FieldOffset(16)] public IntPtr ptr2;
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bc, int flags, ref Guid riid, out IPropertyStore store);

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);
}
