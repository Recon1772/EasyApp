using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyStart.Views;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using static EasyStart.Interop.NativeMethods;

namespace EasyStart.Services;

/// <summary>
/// Screen text grab: freezes the screens, lets the user drag a rectangle, reads its text with Windows'
/// own offline OCR (Windows.Media.Ocr, in the languages installed in Windows) and shows it for editing
/// before it is copied. The copy is a normal clipboard copy, so clipboard history records it.
/// Global key: config "textGrabHotkey" ("Off" turns it off), registered through <see cref="HotkeyService.Manager"/>.
/// </summary>
public static class TextGrabService
{
    private static readonly List<TextGrabOverlay> Overlays = new();

    /// <summary>Puts the global key from config "textGrabHotkey" in the shortcut table (never in safe mode).</summary>
    public static void ApplyHotkey()
    {
        string combo = ConfigService.Current.TextGrabHotkey;
        var list = new List<EasyApp.Theme.Shortcut>();
        if (!SafeMode.IsOn && HotkeyService.TryParse(combo, out _, out _))
            list.Add(new EasyApp.Theme.Shortcut
            {
                Id = "grab.text", Name = "Grab text key", Gesture = combo, Kind = EasyApp.Theme.ShortcutKind.Global, Run = StartFromKey,
                Hint = "Pick another key, or Off, in Settings > Keyboard shortcuts. The command palette's \"Grab text from screen\" still works.",
            });
        else if (!SafeMode.IsOn && !string.IsNullOrWhiteSpace(combo) && !combo.Trim().Equals("Off", StringComparison.OrdinalIgnoreCase))
            KeyProblem(combo, $"\"{combo}\" is not a key combination EasyStart understands, so the grab text key is off.");
        HotkeyService.Manager.Set("grab", list);
    }

    private static string? _reportedKey; // the invalid key last reported, so Settings saves don't repeat the notice

    /// <summary>Logs why the grab text key is off and tells the user once per key (a tray notice).</summary>
    private static void KeyProblem(string combo, string why)
    {
        Log.Warn($"Text grab key {combo}: not a valid key");
        if (_reportedKey == combo) return;
        _reportedKey = combo;
        // At startup this runs before the tray icon exists, so the notice waits until the app is idle.
        Application.Current?.Dispatcher.BeginInvoke(() => App.Current?.Notify("GRAB TEXT KEY NOT WORKING",
            why + " Set \"textGrabHotkey\" in config.json to another key, or \"Off\". The command palette's \"Grab text from screen\" still works."),
            DispatcherPriority.ApplicationIdle);
    }

    /// <summary>A grab that couldn't start: logged by the caller, and the user is told why.</summary>
    private static void GrabFailed(string why) =>
        App.Current?.Notify("GRAB TEXT FAILED", why + " Details are in the log.");

    /// <summary>The global key: an open menu is hidden first and given time to go, so it isn't in the screen copy.</summary>
    private static void StartFromKey()
    {
        var menu = App.Current?.Menu;
        if (menu is { IsVisible: true }) { menu.HideMenu(animate: false); Start(delayMs: 200); }
        else Start();
    }

    /// <summary>Starts a grab after <paramref name="delayMs"/> (so a closing menu is out of the picture).</summary>
    public static void Start(int delayMs = 0)
    {
        if (delayMs <= 0) { StartNow(); return; }
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
        t.Tick += (_, _) => { t.Stop(); StartNow(); };
        t.Start();
    }

    private static void StartNow()
    {
        if (Overlays.Count > 0) return; // already grabbing
        try
        {
            // Every monitor gets its own overlay, so each one uses that monitor's scaling.
            var monitors = new List<RECT>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(m, ref mi)) monitors.Add(mi.rcMonitor);
                return true;
            }, IntPtr.Zero);
            // Capture all of them first, so no overlay ends up in another monitor's picture.
            var shots = monitors.Select(r => (Rect: r, Shot: Capture(r))).Where(s => s.Shot != null).ToList();
            if (shots.Count == 0)
            {
                Log.Warn($"Text grab: no screen could be copied ({monitors.Count} monitors found)");
                GrabFailed("The screen couldn't be copied (a protected or full-screen app may be in front).");
                return;
            }
            foreach (var (rect, shot) in shots)
            {
                var o = new TextGrabOverlay(shot!, rect);
                o.Picked += OnPicked;
                o.Closed += (_, _) => Overlays.Remove(o);
                // Switching away (Alt+Tab, Win key) cancels; clicking another monitor's overlay doesn't.
                o.Deactivated += (_, _) => o.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (Overlays.Count > 0 && Overlays.Any(x => x.HasBeenActive) && Overlays.All(x => !x.IsActive)) CloseAll();
                });
                Overlays.Add(o);
                o.Show();
            }
            // The monitor under the mouse takes the keyboard (Esc).
            GetCursorPos(out var cursor);
            (Overlays.FirstOrDefault(o => o.Contains(cursor)) ?? Overlays.FirstOrDefault())?.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Text grab failed to start", ex);
            CloseAll();
            GrabFailed($"It couldn't start ({ex.Message}).");
        }
    }

    internal static void CloseAll()
    {
        foreach (var o in Overlays.ToList()) o.Close();
        Overlays.Clear();
    }

    private static void OnPicked(BitmapSource crop, RECT screenRect)
    {
        CloseAll();
        var box = new TextGrabResult(crop, screenRect);
        box.Show();
        box.Activate();
    }

    /// <summary>A copy of one monitor's pixels (physical pixels), or null if the copy failed.</summary>
    private static BitmapSource? Capture(RECT r)
    {
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr bmp = CreateCompatibleBitmap(screen, w, h);
        try
        {
            IntPtr old = SelectObject(mem, bmp);
            bool ok = BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT);
            SelectObject(mem, old);
            if (!ok) { Log.Warn($"Text grab: screen copy failed (error {Marshal.GetLastWin32Error()})"); return null; }
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---- OCR -------------------------------------------------------------------------------

    /// <summary>The OCR languages installed in Windows (tag, display name).</summary>
    public static List<(string Tag, string Name)> Languages()
    {
        try { return OcrEngine.AvailableRecognizerLanguages.Select(l => (l.LanguageTag, l.NativeName)).ToList(); }
        catch (Exception ex) { Log.Warn($"OCR languages unavailable: {ex.Message}"); return new(); }
    }

    /// <summary>The language the user's Windows languages pick, or null when none of them has OCR.</summary>
    public static string? DefaultLanguage()
    {
        try { return OcrEngine.TryCreateFromUserProfileLanguages()?.RecognizerLanguage.LanguageTag; }
        catch { return null; }
    }

    /// <summary>Reads the text in the picture. Null when no OCR engine exists for that language.</summary>
    public static async Task<string?> RecognizeAsync(BitmapSource picture, string? languageTag)
    {
        var engine = languageTag != null
            ? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(languageTag))
            : OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null) return null;

        var bitmap = ToSoftwareBitmap(Prepare(picture, (int)OcrEngine.MaxImageDimension));
        var result = await engine.RecognizeAsync(bitmap);
        return TextGrabText.Join(result.Lines.Select(l => l.Text), engine.RecognizerLanguage.LanguageTag);
    }

    /// <summary>Small crops read much better at twice the size; anything over the engine's limit is shrunk.</summary>
    private static BitmapSource Prepare(BitmapSource src, int maxDim)
    {
        double scale = TextGrabText.ScaleFor(src.PixelWidth, src.PixelHeight, maxDim);
        if (scale != 1) src = new TransformedBitmap(src, new ScaleTransform(scale, scale));
        return src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
    }

    private static SoftwareBitmap ToSoftwareBitmap(BitmapSource src)
    {
        int stride = src.PixelWidth * 4;
        var pixels = new byte[stride * src.PixelHeight];
        src.CopyPixels(pixels, stride, 0);
        var buffer = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(pixels);
        return SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, src.PixelWidth, src.PixelHeight, BitmapAlphaMode.Premultiplied);
    }

    private const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
    [DllImport("gdi32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
}

/// <summary>Pure text and size rules of the text grab (unit tested).</summary>
public static class TextGrabText
{
    /// <summary>
    /// One line per OCR line. Windows puts a space between every word, which for Chinese and Japanese
    /// means between characters: those spaces are removed between two CJK characters.
    /// </summary>
    public static string Join(IEnumerable<string> lines, string languageTag)
    {
        bool cjk = languageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || languageTag.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (cjk) line = RemoveCjkSpaces(line);
            if (sb.Length > 0) sb.Append(Environment.NewLine);
            sb.Append(line);
        }
        return sb.ToString();
    }

    private static string RemoveCjkSpaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == ' ' && i > 0 && i < s.Length - 1 && IsCjk(s[i - 1]) && IsCjk(s[i + 1])) continue;
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static bool IsCjk(char c) =>
        c is >= '　' and <= 'ヿ'    // CJK punctuation, hiragana, katakana
          or >= '㐀' and <= '䶿'    // extension A
          or >= '一' and <= '鿿'    // unified ideographs
          or >= '＀' and <= '￯';   // full-width forms

    /// <summary>2× for small crops (when it still fits), shrink to fit when over the limit, else 1.</summary>
    public static double ScaleFor(int width, int height, int maxDim)
    {
        int longest = Math.Max(width, height);
        if (longest > maxDim) return (double)maxDim / longest;
        if (Math.Min(width, height) < 300 && longest * 2 <= maxDim) return 2;
        return 1;
    }
}
