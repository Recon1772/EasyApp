using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using EasyFile.Core.Hex;
using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.Views;

/// <summary>Streaming hex viewer/editor. Read-only until "Edit" is ticked; saving keeps a backup first.</summary>
public partial class HexWindow : Window
{
    private HexDocument? _doc;
    private byte[]? _lastPattern;
    private bool _lastIgnoreCase;
    private CancellationTokenSource? _findCts;

    public HexWindow()
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        ThemeService.ApplyTitleBar(this);
        View.SetFont(ConfigService.Current.Editor.FontFamily, ConfigService.Current.Editor.FontSize);
        View.CaretChanged += UpdateStatus;
        View.ScrollChanged += SyncScroll;
        View.SizeChanged += (_, _) => SyncScroll();
        View.EditRefused += () => Msg("Read-only. Tick \"Edit (overwrite)\" to change bytes.");
        View.Edited += UpdateStatus;
        PreviewKeyDown += Window_PreviewKeyDown;
        Closing += Window_Closing;
        Closed += (_, _) => { _findCts?.Cancel(); _doc?.Dispose(); };
        ThemeService.ThemeChanged += View.InvalidateVisual;
    }

    public static void Open(string path)
    {
        try
        {
            var w = new HexWindow();
            w.Load(path);
            w.Show();
            w.View.Focus();
        }
        catch (Exception ex)
        {
            Log.Error("Hex open failed", ex);
            Dialogs.Info(null, "COULD NOT OPEN", Core.ErrorText.Friendly(ex, path), path, error: true);
        }
    }

    private void Load(string path)
    {
        _doc?.Dispose();
        _doc = new HexDocument(path);
        View.Document = _doc;
        Title = $"{Path.GetFileName(path)} · Hex";
        FileText.Text = $"{path}  ·  {Format.Size(_doc.Length)} ({_doc.Length:N0} bytes)";
        UpdateStatus();
    }

    private void SyncScroll()
    {
        Scroll.Maximum = Math.Max(0, View.TotalRows - View.VisibleRows + 1);
        Scroll.ViewportSize = View.VisibleRows;
        Scroll.LargeChange = View.VisibleRows;
        Scroll.Value = View.TopRow;
    }

    private void Scroll_Scroll(object sender, ScrollEventArgs e) => View.TopRow = (long)Scroll.Value;

    private void UpdateStatus()
    {
        if (_doc == null) return;
        long c = View.Caret;
        PosText.Text = $"0x{c:X} ({c:N0})" + (View.SelectionLength > 1 ? $"  ·  {View.SelectionLength:N0} SELECTED" : "");
        var b = new byte[8];
        int n = _doc.Read(c, b, 8);
        var sb = new StringBuilder();
        sb.Append($"u8 {b[0]}  i8 {(sbyte)b[0]}");
        if (n >= 2) sb.Append($"  u16 {BitConverter.ToUInt16(b, 0)}");
        if (n >= 4) sb.Append($"  u32 {BitConverter.ToUInt32(b, 0)}  i32 {BitConverter.ToInt32(b, 0)}");
        if (n >= 8) sb.Append($"  i64 {BitConverter.ToInt64(b, 0)}");
        ValueText.Text = sb.ToString();
        ModeText.Text = (View.AllowEdit ? "OVERWRITE" : "READ-ONLY") + (_doc.IsModified ? $"  ·  {_doc.EditCount} EDITED" : "");
        ModeText.Foreground = _doc.IsModified ? ThemeService.Brush("AccentTextBrush") : ThemeService.Brush("SubBrush");
    }

    private void Msg(string s) => MsgText.Text = s;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && e.Key == Key.G) { GoTo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { Find(); e.Handled = true; }
        else if (e.Key == Key.F3) { FindNext(!shift); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { Save(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Z) { Undo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.C) { CopySelection(); e.Handled = true; }
        else if (e.Key == Key.Escape) { _findCts?.Cancel(); }
    }

    private void GoTo()
    {
        if (_doc == null) return;
        string? s = Dialogs.Input(this, "GO TO OFFSET", "Hex (0x1F00, 1F00h) or decimal", $"0x{View.Caret:X}", ok: "Go",
            validate: t => HexDocument.ParseOffset(t) is long o && o >= 0 && o < Math.Max(1, _doc.Length) ? null : "Offset is outside the file.");
        if (s != null && HexDocument.ParseOffset(s) is long off) View.MoveCaret(off);
        View.Focus();
    }

    private void Find()
    {
        if (_doc == null) return;
        string? s = Dialogs.Input(this, "FIND", "Hex bytes (4D 5A 90) or text in quotes (\"PNG\"). Text search is case-insensitive.", _lastQuery, ok: "Find");
        if (s == null) return;
        _lastQuery = s;
        s = s.Trim();
        if (s.Length >= 2 && s.StartsWith('"') && s.EndsWith('"')) { _lastPattern = Encoding.UTF8.GetBytes(s[1..^1]); _lastIgnoreCase = true; }
        else if (HexDocument.ParseHex(s) is { } bytes) { _lastPattern = bytes; _lastIgnoreCase = false; }
        else { _lastPattern = Encoding.UTF8.GetBytes(s); _lastIgnoreCase = true; }
        FindNext(true, fromCaret: true);
    }

    private string _lastQuery = "";

    private async void FindNext(bool forward, bool fromCaret = false)
    {
        if (_doc == null || _lastPattern == null) { Find(); return; }
        _findCts?.Cancel();
        var cts = _findCts = new CancellationTokenSource();
        long start = forward ? View.Caret + (fromCaret ? 0 : 1) : View.Caret;
        var pattern = _lastPattern;
        bool ic = _lastIgnoreCase;
        var doc = _doc;
        Msg("Searching… (Esc cancels)");
        var progress = new Progress<double>(p => Msg($"Searching… {p:P0} (Esc cancels)"));
        try
        {
            long hit = await Task.Run(() => doc.Find(pattern, start, forward, progress, cts.Token, ic), cts.Token);
            if (hit < 0) { Msg(forward ? "Not found after the cursor." : "Not found before the cursor."); return; }
            View.Select(hit, pattern.Length);
            Msg($"Found at 0x{hit:X}");
        }
        catch (OperationCanceledException) { Msg("Search cancelled."); }
    }

    private void Undo()
    {
        if (_doc != null && _doc.Undo(out long off)) { View.MoveCaret(off); UpdateStatus(); }
    }

    private void CopySelection()
    {
        if (_doc == null) return;
        long len = Math.Min(Math.Max(1, View.SelectionLength), 1_000_000);
        var buf = new byte[len];
        int n = _doc.Read(View.SelectionStart, buf, (int)len);
        FileClipboard.SetText(string.Join(" ", buf.Take(n).Select(b => b.ToString("X2"))));
        Msg($"Copied {n} byte(s) as hex");
    }

    private bool Save()
    {
        if (_doc == null || !_doc.IsModified) { Msg("Nothing to save."); return true; }
        long size = _doc.Length;
        if (size > 2L * 1024 * 1024 * 1024 &&
            !Dialogs.Confirm(this, "LARGE BACKUP", $"Saving first copies the whole file ({Format.Size(size)}) to the backup folder. Continue?", "Save"))
            return false;
        if (BackupService.Backup(_doc.Path) == null &&
            !Dialogs.Confirm(this, "NO BACKUP", "A backup copy could not be made (see the log). Save anyway?", "Save anyway", destructive: true))
            return false;
        try
        {
            int n = _doc.EditCount;
            _doc.Save();
            View.InvalidateVisual();
            UpdateStatus();
            Msg($"Saved {n} changed byte(s). Backup in %APPDATA%\\EasyFile\\backups.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Hex save failed", ex);
            Dialogs.Info(this, "SAVE FAILED", Core.ErrorText.Friendly(ex, _doc.Path), error: true);
            return false;
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_doc == null || !_doc.IsModified) return;
        int c = Dialogs.Choose(this, "UNSAVED BYTES", $"{_doc.EditCount} changed byte(s) are not saved.", new[] { "Save", "Discard", "Cancel" });
        if (c == 0 && !Save()) e.Cancel = true;
        else if (c != 0 && c != 1) e.Cancel = true;
    }

    private void Edit_Changed(object sender, RoutedEventArgs e)
    {
        View.AllowEdit = EditToggle.IsChecked == true;
        UpdateStatus();
        View.Focus();
    }

    private void Find_Click(object sender, RoutedEventArgs e) => Find();
    private void GoTo_Click(object sender, RoutedEventArgs e) => GoTo();
    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Save_Click(object sender, RoutedEventArgs e) => Save();
}
