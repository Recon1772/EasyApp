using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EasyFile.Core.Hex;
using EasyFile.Services;

namespace EasyFile.Controls;

/// <summary>
/// Offset | hex | ASCII view of a HexDocument. Draws only the visible rows, so scrolling a
/// multi-gigabyte file is as cheap as a small one.
/// </summary>
public sealed class HexView : FrameworkElement
{
    public const int BytesPerRow = 16;
    private HexDocument? _doc;
    private long _topRow;
    private long _caret;
    private long _selStart = -1, _selEnd = -1;
    private bool _lowNibble;
    private bool _asciiFocus;
    private Typeface _face = new("Cascadia Mono");
    private double _fontSize = 13, _charW = 8, _rowH = 18;
    private int _offsetDigits = 8;
    private readonly byte[] _rowBuf = new byte[BytesPerRow * 256];

    public HexView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Cursor = Cursors.IBeam;
        UpdateMetrics();
    }

    public event Action? CaretChanged;
    public event Action? ScrollChanged;

    public HexDocument? Document
    {
        get => _doc;
        set
        {
            _doc = value;
            _topRow = 0;
            _caret = 0;
            _selStart = _selEnd = -1;
            _offsetDigits = value != null && value.Length > 0xFFFFFFFFL ? 12 : 8;
            InvalidateVisual();
            ScrollChanged?.Invoke();
            CaretChanged?.Invoke();
        }
    }

    public bool AllowEdit { get; set; }
    public long Caret => _caret;
    public long SelectionStart => _selStart < 0 ? _caret : Math.Min(_selStart, _selEnd);
    public long SelectionLength => _selStart < 0 ? 0 : Math.Abs(_selEnd - _selStart) + 1;
    public long TotalRows => _doc == null ? 0 : (_doc.Length + BytesPerRow - 1) / BytesPerRow;
    public int VisibleRows => Math.Max(1, (int)(ActualHeight / _rowH));
    public long TopRow
    {
        get => _topRow;
        set
        {
            long max = Math.Max(0, TotalRows - VisibleRows + 1);
            long v = Math.Clamp(value, 0, max);
            if (v == _topRow) return;
            _topRow = v;
            InvalidateVisual();
            ScrollChanged?.Invoke();
        }
    }

    public void SetFont(string family, double size)
    {
        _face = new Typeface(family.Split(',')[0].Trim());
        _fontSize = size;
        UpdateMetrics();
        InvalidateVisual();
    }

    private void UpdateMetrics()
    {
        var ft = Text("0", Brushes.White);
        _charW = ft.WidthIncludingTrailingWhitespace;
        _rowH = Math.Ceiling(ft.Height + 4);
    }

    private FormattedText Text(string s, Brush b) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, _fontSize, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    // Column x positions
    private double HexX => (_offsetDigits + 3) * _charW;
    private double HexCellX(int i) => HexX + i * 3 * _charW + (i >= 8 ? _charW : 0);
    private double AsciiX => HexCellX(BytesPerRow) + 2 * _charW;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(ThemeService.Brush("SolidBgBrush"), null, new Rect(RenderSize));
        if (_doc == null) return;
        Brush fg = ThemeService.Brush("FgBrush"), sub = ThemeService.Brush("SubBrush"), accent = ThemeService.Brush("AccentBrush");
        Brush sel = ThemeService.Brush("SelectBrush"), line = ThemeService.Brush("LineBrush"), edited = ThemeService.Brush("WarnBrush");
        int rows = VisibleRows + 1;
        long startOffset = _topRow * BytesPerRow;
        int got = _doc.Read(startOffset, _rowBuf, Math.Min(_rowBuf.Length, rows * BytesPerRow));
        // column separators
        var pen = new Pen(line, 1);
        dc.DrawLine(pen, new Point(HexX - _charW * 1.5, 0), new Point(HexX - _charW * 1.5, ActualHeight));
        dc.DrawLine(pen, new Point(AsciiX - _charW, 0), new Point(AsciiX - _charW, ActualHeight));

        long s0 = SelectionStart, s1 = SelectionStart + Math.Max(1, SelectionLength) - 1;
        bool hasSel = SelectionLength > 0;
        for (int r = 0; r < rows; r++)
        {
            long rowOff = startOffset + r * BytesPerRow;
            if (rowOff >= _doc.Length) break;
            double y = r * _rowH + 2;
            dc.DrawText(Text(rowOff.ToString(_offsetDigits == 8 ? "X8" : "X12"), sub), new Point(_charW, y));
            var hex = new StringBuilder();
            var ascii = new StringBuilder();
            for (int i = 0; i < BytesPerRow; i++)
            {
                int bi = r * BytesPerRow + i;
                long off = rowOff + i;
                if (bi >= got || off >= _doc.Length) break;
                byte b = _rowBuf[bi];
                bool isSel = hasSel && off >= s0 && off <= s1;
                bool isCaret = off == _caret;
                if (isSel)
                {
                    dc.DrawRectangle(sel, null, new Rect(HexCellX(i) - 2, y - 1, _charW * 2 + 4, _rowH - 2));
                    dc.DrawRectangle(sel, null, new Rect(AsciiX + i * _charW, y - 1, _charW, _rowH - 2));
                }
                if (isCaret)
                {
                    var caretPen = new Pen(accent, 1.2);
                    double cx = HexCellX(i) + (_lowNibble && !_asciiFocus ? _charW : 0);
                    dc.DrawRectangle(null, _asciiFocus ? new Pen(sub, 1) : caretPen, new Rect(cx - 1, y - 1, (_asciiFocus ? _charW * 2 : _charW) + 2, _rowH - 2));
                    dc.DrawRectangle(null, _asciiFocus ? caretPen : new Pen(sub, 1), new Rect(AsciiX + i * _charW - 1, y - 1, _charW + 2, _rowH - 2));
                }
                var brush = _doc.IsEdited(off) ? edited : (b == 0 ? sub : fg);
                dc.DrawText(Text(b.ToString("X2"), brush), new Point(HexCellX(i), y));
                ascii.Append(b >= 32 && b < 127 ? (char)b : '·');
            }
            dc.DrawText(Text(ascii.ToString(), fg), new Point(AsciiX, y));
        }
    }

    // ---- caret / selection ------------------------------------------------------------------

    public void MoveCaret(long offset, bool extend = false)
    {
        if (_doc == null || _doc.Length == 0) return;
        offset = Math.Clamp(offset, 0, _doc.Length - 1);
        if (extend)
        {
            if (_selStart < 0) _selStart = _caret;
            _selEnd = offset;
        }
        else _selStart = _selEnd = -1;
        _caret = offset;
        _lowNibble = false;
        long row = offset / BytesPerRow;
        if (row < _topRow) TopRow = row;
        else if (row >= _topRow + VisibleRows) TopRow = row - VisibleRows + 1;
        InvalidateVisual();
        CaretChanged?.Invoke();
    }

    public void Select(long start, long length)
    {
        MoveCaret(start);
        if (length > 1) { _selStart = start; _selEnd = start + length - 1; }
        InvalidateVisual();
        CaretChanged?.Invoke();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_doc == null) return;
        var p = e.GetPosition(this);
        long row = _topRow + (long)(p.Y / _rowH);
        int col;
        if (p.X >= AsciiX - _charW / 2) { col = (int)((p.X - AsciiX) / _charW); _asciiFocus = true; }
        else
        {
            col = 0;
            for (int i = 0; i < BytesPerRow; i++) if (p.X >= HexCellX(i) - _charW / 2) col = i;
            _asciiFocus = false;
        }
        col = Math.Clamp(col, 0, BytesPerRow - 1);
        MoveCaret(row * BytesPerRow + col, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || _doc == null) return;
        var p = e.GetPosition(this);
        long row = _topRow + (long)Math.Max(0, p.Y / _rowH);
        int col = 0;
        if (_asciiFocus) col = (int)((p.X - AsciiX) / _charW);
        else for (int i = 0; i < BytesPerRow; i++) if (p.X >= HexCellX(i) - _charW / 2) col = i;
        MoveCaret(row * BytesPerRow + Math.Clamp(col, 0, BytesPerRow - 1), extend: true);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        TopRow -= e.Delta / 40;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_doc == null) return;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        long target = _caret;
        switch (e.Key)
        {
            case Key.Left: target--; break;
            case Key.Right: target++; break;
            case Key.Up: target -= BytesPerRow; break;
            case Key.Down: target += BytesPerRow; break;
            case Key.PageUp: target -= BytesPerRow * VisibleRows; break;
            case Key.PageDown: target += BytesPerRow * VisibleRows; break;
            case Key.Home: target = ctrl ? 0 : target - target % BytesPerRow; break;
            case Key.End: target = ctrl ? _doc.Length - 1 : target - target % BytesPerRow + BytesPerRow - 1; break;
            case Key.Tab: _asciiFocus = !_asciiFocus; _lowNibble = false; InvalidateVisual(); e.Handled = true; return;
            default: return;
        }
        MoveCaret(target, shift);
        e.Handled = true;
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (_doc == null || string.IsNullOrEmpty(e.Text) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (!AllowEdit) { EditRefused?.Invoke(); return; }
        char c = e.Text[0];
        if (_asciiFocus)
        {
            if (c < 32 || c > 126) return;
            _doc.Write(_caret, (byte)c);
            MoveCaret(_caret + 1);
        }
        else
        {
            int v = Uri.IsHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : -1;
            if (v < 0) return;
            byte old = _doc[_caret];
            byte nb = _lowNibble ? (byte)((old & 0xF0) | v) : (byte)((v << 4) | (old & 0x0F));
            _doc.Write(_caret, nb);
            if (_lowNibble) MoveCaret(_caret + 1);
            else { _lowNibble = true; InvalidateVisual(); }
        }
        Edited?.Invoke();
        e.Handled = true;
    }

    public event Action? EditRefused;
    public event Action? Edited;
}
