using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using EasyStart.Services;
using static EasyStart.Interop.NativeMethods;

namespace EasyStart.Views;

/// <summary>
/// One monitor's frozen picture, dimmed, where the user drags a rectangle around text. Esc or a
/// right-click cancels (every monitor's overlay). The picked part goes to <see cref="Picked"/>.
/// </summary>
internal sealed class TextGrabOverlay : Window
{
    private readonly BitmapSource _shot;
    private readonly RECT _monitor;
    private readonly Canvas _canvas = new();
    private readonly Path _dim;
    private readonly Rectangle _frame;
    private readonly RectangleGeometry _hole = new();
    private Point? _start;

    /// <summary>The picked part (physical pixels) and where it is on the screen.</summary>
    public event Action<BitmapSource, RECT>? Picked;

    public bool HasBeenActive { get; private set; }

    public TextGrabOverlay(BitmapSource shot, RECT monitor)
    {
        _shot = shot;
        _monitor = monitor;
        Title = "Grab text";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "SolidBgBrush");

        var full = new RectangleGeometry();
        _dim = new Path
        {
            Opacity = 0.45,
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, _hole),
        };
        _dim.SetResourceReference(Shape.FillProperty, "SolidBgBrush");
        _frame = new Rectangle { StrokeThickness = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _frame.SetResourceReference(Shape.StrokeProperty, "AccentBrush");

        var hint = new Border
        {
            CornerRadius = EasyApp.Theme.Radius.Panel,
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = new TextBlock { Text = "Drag around the text to copy  ·  Esc cancels", FontSize = 13 },
        };
        hint.SetResourceReference(Border.BackgroundProperty, "SolidBgBrush");
        ((TextBlock)hint.Child).SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");

        var grid = new Grid();
        grid.Children.Add(new Image { Source = shot, Stretch = Stretch.Fill });
        grid.Children.Add(_dim);
        grid.Children.Add(_canvas);
        _canvas.Children.Add(_frame);
        grid.Children.Add(hint);
        Content = grid;
        System.Windows.Automation.AutomationProperties.SetName(this, "Grab text: drag around the text to copy, Escape cancels");

        SizeChanged += (_, _) => full.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        SourceInitialized += (_, _) =>
        {
            // Put the window on its monitor (physical pixels), then maximise: a borderless maximised
            // window covers the whole monitor at that monitor's own scaling, taskbar included.
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(hwnd, IntPtr.Zero, _monitor.Left, _monitor.Top, _monitor.Right - _monitor.Left, _monitor.Bottom - _monitor.Top, SWP_NOZORDER | SWP_NOACTIVATE);
            WindowState = WindowState.Maximized;
        };
        Activated += (_, _) => HasBeenActive = true;
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; TextGrabService.CloseAll(); } };
        MouseRightButtonUp += (_, _) => TextGrabService.CloseAll();
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
    }

    public bool Contains(POINT p) => p.X >= _monitor.Left && p.X < _monitor.Right && p.Y >= _monitor.Top && p.Y < _monitor.Bottom;

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(_canvas);
        CaptureMouse();
        Update(_start.Value);
        _frame.Visibility = Visibility.Visible;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_start != null) Update(e.GetPosition(_canvas));
    }

    private void Update(Point p)
    {
        var r = new Rect(_start!.Value, p);
        _hole.Rect = r;
        Canvas.SetLeft(_frame, r.X);
        Canvas.SetTop(_frame, r.Y);
        _frame.Width = r.Width;
        _frame.Height = r.Height;
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_start == null) return;
        ReleaseMouseCapture();
        var r = new Rect(_start.Value, e.GetPosition(_canvas));
        _start = null;

        // From this window's units to the picture's pixels (DPI-independent: the picture fills the window).
        double sx = _shot.PixelWidth / Math.Max(1, ActualWidth), sy = _shot.PixelHeight / Math.Max(1, ActualHeight);
        int x = Math.Clamp((int)Math.Round(r.X * sx), 0, _shot.PixelWidth - 1);
        int y = Math.Clamp((int)Math.Round(r.Y * sy), 0, _shot.PixelHeight - 1);
        int w = Math.Min((int)Math.Round(r.Width * sx), _shot.PixelWidth - x);
        int h = Math.Min((int)Math.Round(r.Height * sy), _shot.PixelHeight - y);
        if (w < 4 || h < 4)
        {
            // A click, not a drag: start over.
            _frame.Visibility = Visibility.Collapsed;
            _hole.Rect = Rect.Empty;
            return;
        }
        var crop = new CroppedBitmap(_shot, new Int32Rect(x, y, w, h));
        crop.Freeze();
        Picked?.Invoke(crop, new RECT { Left = _monitor.Left + x, Top = _monitor.Top + y, Right = _monitor.Left + x + w, Bottom = _monitor.Top + y + h });
    }
}
