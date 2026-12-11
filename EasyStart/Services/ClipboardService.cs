using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using EasyStart.Interop;

namespace EasyStart.Services;

/// <summary>
/// Records text copied anywhere in Windows (WM_CLIPBOARDUPDATE) into <see cref="ClipboardStore"/>,
/// and puts entries back on the clipboard / pastes them. Runs on the UI thread.
/// </summary>
public static class ClipboardService
{
    public static readonly ClipboardStore Store = new(Path.Combine(ConfigService.DataDir, "clipboard.dat"));

    /// <summary>Raised (UI thread) whenever the list changes.</summary>
    public static event Action? Changed;

    private static HwndSource? _window;
    private static bool _listening;
    private static DateTime _ignoreUntil;     // our own SetText triggers an update we don't record
    private static DispatcherTimer? _saveTimer;

    public static void Start()
    {
        Store.Load();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Store.Save(); };
        Apply(ConfigService.Current.ClipboardHistory);
    }

    /// <summary>Starts or stops watching the clipboard (Settings toggle).</summary>
    public static void Apply(bool enabled)
    {
        if (enabled == _listening) return;
        if (_window == null)
        {
            // Message-only window (parent HWND_MESSAGE) to receive WM_CLIPBOARDUPDATE.
            var p = new HwndSourceParameters("EasyStartClipboard") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 };
            _window = new HwndSource(p);
            _window.AddHook(WndProc);
        }
        if (enabled)
        {
            _listening = NativeMethods.AddClipboardFormatListener(_window.Handle);
            if (!_listening) Log.Warn($"AddClipboardFormatListener failed (error {Marshal.GetLastWin32Error()})");
        }
        else
        {
            NativeMethods.RemoveClipboardFormatListener(_window.Handle);
            _listening = false;
        }
    }

    public static void Shutdown()
    {
        Apply(false);
        if (_saveTimer?.IsEnabled == true) { _saveTimer.Stop(); Store.Save(); }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            // Read after the copying app has finished; it may still hold the clipboard right now.
            Application.Current?.Dispatcher.BeginInvoke(() => Record(retry: true), DispatcherPriority.Background);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static void Record(bool retry)
    {
        if (DateTime.UtcNow < _ignoreUntil) return;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data == null || IsPrivate(data)) return;

            string? text = null;
            if (data.GetDataPresent(DataFormats.UnicodeText)) text = data.GetData(DataFormats.UnicodeText) as string;
            else if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
                text = string.Join(Environment.NewLine, files);

            if (Store.Add(text, DateTime.Now)) OnChanged();
        }
        catch (COMException) when (retry)
        {
            // Clipboard busy (another app has it open): try once more shortly.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            t.Tick += (_, _) => { t.Stop(); Record(retry: false); };
            t.Start();
        }
        catch (Exception ex) { Log.Warn($"Reading the clipboard failed: {ex.Message}"); }
    }

    /// <summary>
    /// Formats that password managers and Windows set to say "don't record this copy".
    /// https://learn.microsoft.com/windows/win32/dataxchg/clipboard-formats#cloud-clipboard-and-clipboard-history-formats
    /// </summary>
    public static bool IsPrivate(IDataObject data)
    {
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return true;
        if (data.GetDataPresent("Clipboard Viewer Ignore")) return true;
        if (data.GetDataPresent("CanIncludeInClipboardHistory"))
        {
            // DWORD: 0 = don't include. Treat anything unreadable as private too.
            if (data.GetData("CanIncludeInClipboardHistory") is not MemoryStream ms || ms.Length < 4) return true;
            var b = new byte[4];
            ms.Position = 0;
            ms.ReadExactly(b, 0, 4);
            if (BitConverter.ToInt32(b, 0) == 0) return true;
        }
        return false;
    }

    /// <summary>Whether what is on the clipboard now is marked private (UI thread). A busy clipboard counts as private.</summary>
    public static bool CurrentIsPrivate()
    {
        try { return Clipboard.GetDataObject() is { } data && IsPrivate(data); }
        catch (System.Runtime.InteropServices.ExternalException) { return true; }
    }

    /// <summary>Text plus Windows' documented "don't record" formats (the same ones <see cref="IsPrivate"/> reads).</summary>
    public static DataObject PrivateText(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[1]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        return data;
    }

    /// <summary>Puts the text on the clipboard. Returns false if the clipboard could not be set.</summary>
    /// <param name="keepOutOfHistory">
    /// Marks the copy so Windows clipboard history (Win+V) and cloud sync skip it, and so does our own history.
    /// For text put on the clipboard only to paste it (text expansion), not text the user chose to copy.
    /// </param>
    public static bool Copy(string text, bool keepOutOfHistory = false)
    {
        try
        {
            _ignoreUntil = DateTime.UtcNow.AddMilliseconds(500);
            if (keepOutOfHistory) Clipboard.SetDataObject(PrivateText(text), copy: true);
            else Clipboard.SetText(text);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Setting the clipboard failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Copies the text, then sends Ctrl+V to whichever window now has focus.</summary>
    public static void Paste(string text, bool keepOutOfHistory = false)
    {
        if (!Copy(text, keepOutOfHistory)) return;
        NativeMethods.Send(
            NativeMethods.Key(NativeMethods.VK_CONTROL, false),
            NativeMethods.Key(NativeMethods.VK_V, false),
            NativeMethods.Key(NativeMethods.VK_V, true),
            NativeMethods.Key(NativeMethods.VK_CONTROL, true));
    }

    public static void SetPinned(ClipEntry e, bool pinned) { Store.SetPinned(e, pinned); OnChanged(); }
    /// <summary>Sets or clears a pinned snippet's expansion code; returns why it can't be set, or null.</summary>
    public static string? SetCode(ClipEntry e, string? code)
    {
        var problem = Store.SetCode(e, code);
        if (problem == null) OnChanged();
        return problem;
    }

    public static void Delete(ClipEntry e) { if (Store.Delete(e)) OnChanged(); }
    public static void ClearUnpinned() { Store.ClearUnpinned(); OnChanged(); }

    /// <summary>Adds pinned snippets from a settings backup; returns how many were new.</summary>
    public static int AddPinned(IEnumerable<(string Text, DateTime Copied, string? Code)> clips)
    {
        int added = clips.Count(c => Store.AddPinned(c.Text, c.Copied, c.Code));
        if (added > 0) OnChanged();
        return added;
    }

    private static void OnChanged()
    {
        _saveTimer?.Stop();
        _saveTimer?.Start();
        TextExpansionService.RefreshCodes();
        Changed?.Invoke();
    }
}
