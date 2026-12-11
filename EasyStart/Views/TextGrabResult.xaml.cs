using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using EasyStart.Services;
using static EasyStart.Interop.NativeMethods;

namespace EasyStart.Views;

/// <summary>
/// Shows the text read from a grabbed part of the screen, editable, until the user copies it (Enter or
/// Copy) or cancels (Esc). With more than one OCR language installed, pills re-read it in another one.
/// </summary>
internal partial class TextGrabResult : Window
{
    private readonly BitmapSource _picture;
    private readonly RECT _near;
    private int _run; // ignores the answer of an older read when the language changed meanwhile

    public TextGrabResult(BitmapSource picture, RECT near)
    {
        InitializeComponent();
        _picture = picture;
        _near = near;
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox) DragMove(); };
        ContentRendered += (_, _) => { PlaceNearSelection(); Opacity = 1; TextField.Focus(); };

        var languages = TextGrabService.Languages();
        if (languages.Count == 0)
        {
            StatusText.Text = "No OCR language is installed. Add one in Windows Settings > Time & language > Language & region (a language with \"Optical character recognition\").";
            return;
        }
        string? current = TextGrabService.DefaultLanguage() ?? languages[0].Tag;
        if (languages.Count > 1)
        {
            LanguagePanel.Visibility = Visibility.Visible;
            foreach (var (tag, name) in languages)
            {
                var pill = new RadioButton { Content = name, GroupName = "ocrLang", IsChecked = tag == current, Style = (Style)FindResource("Pill") };
                pill.Checked += (_, _) => Read(tag);
                LanguagePanel.Children.Add(pill);
            }
        }
        Read(current);
    }

    private async void Read(string language)
    {
        int run = ++_run;
        StatusText.Text = "Reading…";
        CopyButton.IsEnabled = false;
        string? text;
        try { text = await TextGrabService.RecognizeAsync(_picture, language); }
        catch (Exception ex)
        {
            Log.Error("Text grab: OCR failed", ex);
            if (run == _run) StatusText.Text = "Couldn't read the text: " + ex.Message;
            return;
        }
        if (run != _run) return;
        if (text == null) { StatusText.Text = $"No OCR engine for {language}."; return; }
        TextField.Text = text;
        TextField.SelectAll();
        StatusText.Text = text.Length == 0 ? "No text found. Type it here, or press Esc." : "Check or edit the text, then copy it.";
        CopyButton.IsEnabled = true;
    }

    /// <summary>Just below the grabbed part (above it when there is no room), inside its monitor's work area.</summary>
    private void PlaceNearSelection()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(hwnd, out var me)) return;
        int w = me.Right - me.Left, h = me.Bottom - me.Top;
        var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromPoint(new POINT { X = _near.Left, Y = _near.Top }, 2 /* nearest */), ref mi)) return;
        var work = mi.rcWork;
        int x = Math.Clamp(_near.Left, work.Left, Math.Max(work.Left, work.Right - w));
        int y = _near.Bottom + 12 + h <= work.Bottom ? _near.Bottom + 12 : _near.Top - 12 - h;
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private void TextField_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; if (CopyButton.IsEnabled) Copy(); }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Copy()
    {
        try
        {
            // A normal copy (not ClipboardService.Copy, which skips its own): clipboard history records it.
            if (TextField.Text.Length > 0) Clipboard.SetText(TextField.Text);
            Close();
        }
        catch (Exception ex)
        {
            Log.Warn($"Text grab: copying failed: {ex.Message}");
            StatusText.Text = "The clipboard is busy. Try Copy again.";
        }
    }
}
