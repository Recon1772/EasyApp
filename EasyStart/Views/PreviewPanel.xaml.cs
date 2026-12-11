using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using EasyStart.Search;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>
/// Quick preview of the selected file result. Loading happens in <see cref="PreviewService"/> off the UI
/// thread; while the panel is open it follows the selection, but only after a short pause, and every
/// change cancels the previous load, so typing and arrowing never wait for a preview.
/// </summary>
public partial class PreviewPanel : UserControl
{
    private const int FollowDelayMs = 200;

    private readonly PreviewHandlerHost _host = new();
    private readonly DispatcherTimer _delay;
    private CancellationTokenSource? _cts;
    private LaunchItem? _pending;
    private string? _shownPath;

    public PreviewPanel()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
        _delay = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(FollowDelayMs) };
        _delay.Tick += (_, _) => { _delay.Stop(); Load(_pending); };
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>Only file and folder results from search have a preview.</summary>
    public static bool CanPreview(LaunchItem? item) => item is PluginResult && ResultActions.PathOf(item) != null;

    public void Open(LaunchItem item)
    {
        Visibility = Visibility.Visible;
        _delay.Stop();
        // After the layout pass, so the area has its size for decoding and for the handler popup.
        Dispatcher.BeginInvoke(() => { if (IsOpen) Load(item); }, DispatcherPriority.Loaded);
    }

    /// <summary>The selection changed: show the new one after a short pause (nothing while closed).</summary>
    public void Follow(LaunchItem? item)
    {
        if (!IsOpen) return;
        string? path = item != null ? ResultActions.PathOf(item) : null;
        if (path != null && path == _shownPath) return;
        _pending = item;
        Cancel();
        _delay.Stop();
        _delay.Start();
    }

    public void Close()
    {
        if (!IsOpen) return;
        Cancel();
        _delay.Stop();
        Visibility = Visibility.Collapsed;
        _shownPath = null;
        PictureView.Source = InfoPicture.Source = null;
        TextView.Text = "";
    }

    private void Cancel()
    {
        _cts?.Cancel();
        _cts = null;
        _host.Hide();
    }

    private async void Load(LaunchItem? item)
    {
        Cancel();
        if (!CanPreview(item))
        {
            _shownPath = null;
            TitleText.Text = item?.Name ?? "";
            DetailsText.Text = "";
            ShowInfo(null, "Nothing to preview here. Space previews files and folders.");
            return;
        }
        string path = ResultActions.PathOf(item!)!;
        _shownPath = path;
        TitleText.Text = item!.Name;
        DetailsText.Text = "";
        Show(LoadingText);

        var cts = _cts = new CancellationTokenSource();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int pixelWidth = (int)Math.Max(64, Area.ActualWidth * scale);
        PreviewContent c;
        try { c = await PreviewService.LoadAsync(path, ResultActions.IsFolder(item), pixelWidth, cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            if (cts != _cts) return;
            Log.Warn($"Preview of {path} failed: {ex.Message}");
            ShowInfo(null, "Can't preview this file.");
            return;
        }
        if (cts != _cts || !IsOpen) return;

        DetailsText.Text = c.Details;
        switch (c.Kind)
        {
            case PreviewKind.Image:
                PictureView.Source = c.Image;
                Show(PictureView);
                break;
            case PreviewKind.Text:
                TextView.Text = c.Text ?? "";
                TextView.ScrollToHome();
                Show(TextView);
                break;
            case PreviewKind.Handler:
                bool shown = await _host.ShowAsync(c.Handler, path, AreaOnScreen(), ColorOf("SolidBgBrush"), ColorOf("FgBrush"));
                if (cts != _cts || !IsOpen) return;
                if (shown) Show(null); // the handler's popup covers the area
                else ShowInfo(await PreviewService.Thumb(path, pixelWidth), "No preview for this type.", cts);
                break;
            default:
                ShowInfo(c.Image, c.Message ?? "");
                break;
        }
    }

    private void ShowInfo(ImageSource? picture, string message, CancellationTokenSource? cts = null)
    {
        if (cts != null && cts != _cts) return;
        InfoPicture.Source = picture;
        InfoPicture.Visibility = picture != null ? Visibility.Visible : Visibility.Collapsed;
        MessageText.Text = message;
        Show(InfoView);
    }

    private void Show(UIElement? which)
    {
        foreach (UIElement e in new UIElement[] { LoadingText, PictureView, TextView, InfoView })
            e.Visibility = e == which ? Visibility.Visible : Visibility.Collapsed;
        if (which != PictureView) PictureView.Source = null;
        if (which != TextView) TextView.Text = "";
    }

    /// <summary>The content area in physical screen pixels (transforms and DPI included).</summary>
    private Int32Rect AreaOnScreen()
    {
        var a = Area.PointToScreen(new Point(0, 0));
        var b = Area.PointToScreen(new Point(Area.ActualWidth, Area.ActualHeight));
        return new Int32Rect((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Max(1, Math.Round(b.X - a.X)), (int)Math.Max(1, Math.Round(b.Y - a.Y)));
    }

    private Color ColorOf(string brushKey) => TryFindResource(brushKey) is SolidColorBrush b ? b.Color : Colors.Black;
}
