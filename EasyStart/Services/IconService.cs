using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyStart.Interop;

namespace EasyStart.Services;

/// <summary>
/// Extracts icons through the shell (IShellItemImageFactory), which handles .lnk files,
/// executables, folders and packaged apps (shell:AppsFolder\AUMID) uniformly.
///
/// Caching, so opening stays fast:
///   1. memory: colour + greyscale BitmapSources, frozen, keyed by parsing name;
///   2. disk:   PNGs in %LOCALAPPDATA%\EasyStart\IconCache keyed by a hash of the path and
///              the file's last-write time, so a changed shortcut gets a fresh icon.
/// All extraction runs on a dedicated STA thread, never on the UI thread.
/// </summary>
public static class IconService
{
    public const int Size = 64;

    private static readonly ConcurrentDictionary<string, IconPair> Memory = new(StringComparer.OrdinalIgnoreCase);
    private static readonly StaWorker Worker = new("IconWorker");

    public static bool Greyscale { get; set; } = true;

    public sealed record IconPair(BitmapSource? Color, BitmapSource? Grey);

    /// <summary>Requests an icon; the callback runs on the UI thread (immediately if cached).</summary>
    public static void Request(string parsingName, Action<IconPair> onLoaded)
    {
        if (Memory.TryGetValue(parsingName, out var hit)) { onLoaded(hit); return; }
        var dispatcher = Application.Current.Dispatcher;
        Worker.Post(() =>
        {
            var pair = Memory.GetOrAdd(parsingName, Load);
            dispatcher.BeginInvoke(() => onLoaded(pair));
        });
    }

    private static IconPair Load(string parsingName)
    {
        try
        {
            string cacheFile = CachePath(parsingName);
            BitmapSource? color = null;
            if (File.Exists(cacheFile))
            {
                try
                {
                    using var fs = File.OpenRead(cacheFile);
                    var frame = BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    frame.Freeze();
                    color = frame;
                }
                catch { color = null; }
            }

            if (color == null)
            {
                color = Extract(parsingName);
                if (color != null) TrySaveCache(cacheFile, color);
            }

            if (color == null) return new IconPair(null, null);
            return new IconPair(color, ToGrey(color));
        }
        catch (Exception ex)
        {
            Log.Warn($"Icon load failed for {parsingName}: {ex.Message}");
            return new IconPair(null, null);
        }
    }

    private static string CachePath(string parsingName)
    {
        long stamp = 0;
        try { if (File.Exists(parsingName)) stamp = File.GetLastWriteTimeUtc(parsingName).Ticks; } catch { }
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(parsingName.ToLowerInvariant() + "|" + stamp));
        return Path.Combine(ConfigService.CacheDir, Convert.ToHexString(hash) + ".png");
    }

    private static void TrySaveCache(string file, BitmapSource bmp)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.CacheDir);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(file);
            enc.Save(fs);
        }
        catch { /* cache is best-effort */ }
    }

    // ---- Shell extraction ---------------------------------------------------------------

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindCtx, [In] ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

    /// <summary>
    /// A shell thumbnail of a file's contents where Windows has a thumbnailer, else its icon (preview panel
    /// fallback). Runs on the icon worker thread; the result is frozen.
    /// </summary>
    public static Task<BitmapSource?> ThumbnailAsync(string path, int size) =>
        Worker.Invoke(() => Extract(path, size, SIIGBF_BIGGERSIZEOK));

    private static BitmapSource? Extract(string parsingName, int size = Size, int flags = SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hbm = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory);
            // ICONONLY (the default): the app icon, never a thumbnail of the file contents.
            int hr = factory.GetImage(new SIZE { cx = size, cy = size }, flags, out hbm);
            if (hr != 0 || hbm == IntPtr.Zero) return null;
            return FromHBitmap(hbm);
        }
        catch (Exception ex)
        {
            Log.Warn($"Shell icon extraction failed for {parsingName}: {ex.Message}");
            return null;
        }
        finally
        {
            if (hbm != IntPtr.Zero) NativeMethods.DeleteObject(hbm);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>
    /// Imaging.CreateBitmapSourceFromHBitmap drops the alpha channel of shell icons (you get
    /// black corners), so the 32-bit pixels are copied out with GetDIBits instead. A negative
    /// height asks GDI for a top-down DIB, matching WPF's row order.
    /// </summary>
    private static BitmapSource? FromHBitmap(IntPtr hbm)
    {
        if (NativeMethods.GetObject(hbm, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;

        var header = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        IntPtr bmi = Marshal.AllocHGlobal(header.biSize + 1024); // room for a colour table, just in case
        IntPtr dc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            Marshal.StructureToPtr(header, bmi, false);
            var px = new byte[w * h * 4];
            if (NativeMethods.GetDIBits(dc, hbm, 0, (uint)h, px, bmi, 0) == 0) return null;

            bool anyAlpha = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 0xFF; // legacy icon without alpha

            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            src.Freeze();
            return src;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, dc);
            Marshal.FreeHGlobal(bmi);
        }
    }

    /// <summary>Luminance greyscale that keeps the alpha channel (FormatConvertedBitmap to Gray8 would not).</summary>
    private static BitmapSource ToGrey(BitmapSource src)
    {
        var s = src.Format == PixelFormats.Pbgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
        int w = s.PixelWidth, h = s.PixelHeight;
        var px = new byte[w * h * 4];
        s.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < px.Length; i += 4)
        {
            byte g = (byte)Math.Min(255, px[i] * 0.114 + px[i + 1] * 0.587 + px[i + 2] * 0.299);
            px[i] = px[i + 1] = px[i + 2] = g;
        }
        var grey = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        grey.Freeze();
        return grey;
    }
}
