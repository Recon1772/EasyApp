using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EasyStart.Services;

/// <summary>
/// Shows a Windows preview handler (Word, Excel, PowerPoint, …) over the preview panel. The Start menu
/// window is transparent (layered), which can't hold a child window, so the handler draws into a small
/// borderless popup that never takes focus. Everything runs on its own STA thread, so a slow handler never
/// holds up typing, and the handler is created out of process (in Windows' prevhost.exe), so a broken one
/// can't take EasyStart down with it. Newer requests replace older ones; stale ones are skipped.
/// </summary>
public sealed class PreviewHandlerHost
{
    private Dispatcher? _dispatcher;
    private HwndSource? _window;
    private IPreviewHandler? _handler;
    private IStream? _stream;
    private int _gen;

    /// <summary>
    /// Shows the file at <paramref name="screen"/> (physical pixels). True when the handler drew it; false when
    /// it failed or a newer request (or <see cref="Hide"/>) came first.
    /// </summary>
    public Task<bool> ShowAsync(Guid clsid, string path, Int32Rect screen, Color background, Color text)
    {
        int gen = Interlocked.Increment(ref _gen);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread().BeginInvoke(() =>
        {
            if (gen != _gen) { tcs.TrySetResult(false); return; }
            Unload();
            try
            {
                ShowWindow(screen, background);
                _handler = Create(clsid, path);
                if (_handler is IPreviewHandlerVisuals v)
                {
                    try { v.SetBackgroundColor(ColorRef(background)); v.SetTextColor(ColorRef(text)); } catch { /* optional */ }
                }
                var rect = new RECT { Right = screen.Width, Bottom = screen.Height };
                _handler.SetWindow(_window!.Handle, ref rect);
                _handler.SetRect(ref rect);
                _handler.DoPreview();
                bool current = gen == _gen;
                if (!current) Unload();
                tcs.TrySetResult(current);
            }
            catch (Exception ex)
            {
                Log.Warn($"Preview handler {clsid:B} failed for {path}: {ex.Message}");
                Unload();
                tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    public void Hide()
    {
        Interlocked.Increment(ref _gen);
        _dispatcher?.BeginInvoke(Unload);
    }

    private Dispatcher Thread()
    {
        if (_dispatcher != null) return _dispatcher;
        var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Preview handlers" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
        return _dispatcher!;
    }

    private void ShowWindow(Int32Rect screen, Color background)
    {
        _window ??= new HwndSource(new HwndSourceParameters("EasyStart preview")
        {
            WindowStyle = WS_POPUP | WS_CLIPCHILDREN,
            ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            Width = 1,
            Height = 1,
        });
        _window.RootVisual = new Border { Background = new SolidColorBrush(background) };
        SetWindowPos(_window.Handle, HWND_TOPMOST, screen.X, screen.Y, screen.Width, screen.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>Unloads the current handler and hides the popup (preview thread only).</summary>
    private void Unload()
    {
        if (_handler != null)
        {
            try { _handler.Unload(); } catch { }
            try { Marshal.FinalReleaseComObject(_handler); } catch { }
            _handler = null;
        }
        if (_stream != null)
        {
            try { Marshal.FinalReleaseComObject(_stream); } catch { }
            _stream = null;
        }
        if (_window != null) ShowWindowNative(_window.Handle, SW_HIDE);
    }

    private IPreviewHandler Create(Guid clsid, string path)
    {
        var iid = typeof(IPreviewHandler).GUID;
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iid, out object obj);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        if (obj is IInitializeWithFile f)
        {
            try { f.Initialize(path, STGM_READ); return (IPreviewHandler)obj; }
            catch when (obj is IInitializeWithStream) { /* some handlers list both but only take a stream */ }
        }
        if (obj is IInitializeWithStream s)
        {
            hr = SHCreateStreamOnFileEx(path, STGM_READ | STGM_SHARE_DENY_NONE, 0, false, IntPtr.Zero, out var stream);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            _stream = stream;
            s.Initialize(stream, STGM_READ);
            return (IPreviewHandler)obj;
        }
        Marshal.FinalReleaseComObject(obj);
        throw new NotSupportedException("The handler takes neither a file nor a stream");
    }

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    // ---- Interop -------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, x, y; }

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandler
    {
        void SetWindow(IntPtr hwnd, ref RECT rect);
        void SetRect(ref RECT rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr phwnd);
        [PreserveSig] int TranslateAccelerator(ref MSG pmsg);
    }

    [ComImport, Guid("196bf9a5-b346-4ef0-aa1e-5dcdb76768b1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandlerVisuals
    {
        void SetBackgroundColor(int color);
        void SetFont(IntPtr plf);
        void SetTextColor(int color);
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithFile
    {
        void Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, int grfMode);
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream
    {
        void Initialize(IStream pstream, int grfMode);
    }

    private const int CLSCTX_LOCAL_SERVER = 0x4, STGM_READ = 0, STGM_SHARE_DENY_NONE = 0x40;
    private const int WS_POPUP = unchecked((int)0x80000000), WS_CLIPCHILDREN = 0x02000000;
    private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
    private const int SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SW_HIDE = 0;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, int mode, int attributes, bool create, IntPtr template, out IStream stream);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, int flags);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowWindowNative(IntPtr hwnd, int cmd);
}
