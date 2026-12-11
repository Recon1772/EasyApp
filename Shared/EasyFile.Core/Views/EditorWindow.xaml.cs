using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using Markdig;
using Microsoft.Win32;
using EasyFile.Core.IO;
using EasyFile.Core.Text;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>One open file in the editor.</summary>
public sealed class EditorDocument : ObservableObject
{
    private bool _dirty, _active;
    public required string Path { get; set; }
    public required TextEditor Editor { get; init; }
    public EncodingKind Encoding { get; set; }
    public LineEnding LineEnding { get; set; }
    public bool ReadOnly { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public FoldingManager? Folding { get; set; }
    public object? FoldingStrategy { get; set; }
    public string Title => System.IO.Path.GetFileName(Path);
    public bool Dirty { get => _dirty; set { if (Set(ref _dirty, value)) Raise(nameof(DirtyVisibility)); } }
    public Visibility DirtyVisibility => _dirty ? Visibility.Visible : Visibility.Collapsed;
    public bool IsActive { get => _active; set => Set(ref _active, value); }
    public void RaiseTitle() => Raise(nameof(Title));
}

public partial class EditorWindow : Window
{
    public const long LargeFileLimit = 50L * 1024 * 1024;
    private static EditorWindow? _shared;

    private readonly ObservableCollection<EditorDocument> _docs = new();
    private EditorDocument? _active;
    private readonly DispatcherTimer _foldTimer, _previewTimer;
    private bool _suppressLanguage;

    public EditorWindow()
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        ThemeService.ApplyTitleBar(this);
        TabStrip.ItemsSource = _docs;
        foreach (var (label, _) in HighlightingService.Languages) LanguageBox.Items.Add(new ComboBoxItem { Content = label });
        _foldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _foldTimer.Tick += (_, _) => { _foldTimer.Stop(); UpdateFoldings(_active); };
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RenderPreview(); };
        PreviewKeyDown += Window_PreviewKeyDown;
        Preview.Navigating += Preview_Navigating;
        Activated += (_, _) => CheckExternalChanges();
        Closing += Window_Closing;
        Closed += (_, _) => { if (_shared == this) _shared = null; };
        ThemeService.ThemeChanged += ApplyThemeToEditors;
        UpdateEmpty();
    }

    /// <summary>Opens a file in the shared editor window (a new tab), or focuses it if already open.</summary>
    public static void Open(string path, bool readOnly = false, int line = 0)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { Dialogs.Info(null, "NOT FOUND", $"\"{path}\" no longer exists.", error: true); return; }
            if (fi.Length > LargeFileLimit)
            {
                int c = Dialogs.Choose(null, "LARGE FILE", $"This file is {Core.IO.Format.Size(fi.Length)}. Files over 50 MB open read-only in the editor and can be slow. The hex viewer streams the file instead.",
                    new[] { "Open in hex viewer", "Open read-only in editor", "Cancel" }, detail: path);
                if (c == 0) { HexWindow.Open(path); return; }
                if (c != 1) return;
                readOnly = true;
            }
            else
            {
                byte[] head = ReadHead(path, 8192);
                if (TextEncoding.LooksBinary(head) && !FileTypes.IsKnownText(path))
                {
                    int c = Dialogs.Choose(null, "BINARY FILE", "This looks like a binary file. Editing it as text can damage it.", new[] { "Open in hex viewer", "Open as text anyway", "Cancel" }, detail: path);
                    if (c == 0) { HexWindow.Open(path); return; }
                    if (c != 1) return;
                }
            }
            _shared ??= new EditorWindow();
            var w = _shared;
            if (!w.IsVisible) w.Show();
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            w.OpenDocument(path, readOnly, line);
        }
        catch (Exception ex)
        {
            Log.Error("Editor open failed", ex);
            Dialogs.Info(null, "COULD NOT OPEN", Core.ErrorText.Friendly(ex, path), path, error: true);
        }
    }

    private static byte[] ReadHead(string path, int n)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[Math.Min(n, fs.Length)];
        int read = fs.Read(buf, 0, buf.Length);
        return buf[..read];
    }

    private void OpenDocument(string path, bool readOnly, int line)
    {
        var existing = _docs.FirstOrDefault(d => PathParser.PathEquals(d.Path, path));
        if (existing != null)
        {
            Activate(existing);
            if (line > 0) GoToLine(line);
            return;
        }
        byte[] bytes = File.ReadAllBytes(path);
        var enc = TextEncoding.Detect(bytes);
        string text = TextEncoding.Decode(bytes, enc);
        var editor = CreateEditor();
        editor.Document = new TextDocument(text) { FileName = path };
        editor.Document.UndoStack.ClearAll();
        var doc = new EditorDocument
        {
            Path = path,
            Editor = editor,
            Encoding = enc,
            LineEnding = TextEncoding.DetectLineEnding(text) is var le && le == LineEnding.None ? LineEnding.CRLF : le,
            ReadOnly = readOnly,
            LastWriteUtc = File.GetLastWriteTimeUtc(path),
        };
        editor.IsReadOnly = readOnly;
        doc.ReadOnly = readOnly;
        editor.TextChanged += (_, _) =>
        {
            doc.Dirty = true;
            if (doc == _active) { UpdateStatus(); _foldTimer.Stop(); _foldTimer.Start(); if (PreviewBorder.Visibility == Visibility.Visible) { _previewTimer.Stop(); _previewTimer.Start(); } }
        };
        editor.TextArea.Caret.PositionChanged += (_, _) => { if (doc == _active) UpdateStatus(); };
        editor.TextArea.SelectionChanged += (_, _) => { if (doc == _active) UpdateStatus(); };
        SetLanguage(doc, HighlightingService.DefinitionNameFor(path));
        _docs.Add(doc);
        Activate(doc);
        doc.Dirty = false;
        if (line > 0) Dispatcher.BeginInvoke(() => GoToLine(line), DispatcherPriority.Loaded);
    }

    private TextEditor CreateEditor()
    {
        var cfg = ConfigService.Current.Editor;
        var e = new TextEditor
        {
            FontFamily = new FontFamily(cfg.FontFamily),
            FontSize = cfg.FontSize,
            ShowLineNumbers = cfg.ShowLineNumbers,
            WordWrap = cfg.WordWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(6, 0, 0, 0),
        };
        e.Options.ShowSpaces = cfg.ShowWhitespace;
        e.Options.ShowTabs = cfg.ShowWhitespace;
        e.Options.ShowEndOfLine = false;
        e.Options.IndentationSize = cfg.TabSize;
        e.Options.ConvertTabsToSpaces = cfg.ConvertTabsToSpaces;
        e.Options.EnableHyperlinks = false;
        e.Options.EnableEmailHyperlinks = false;
        e.Options.HighlightCurrentLine = true;
        ApplyTheme(e);
        return e;
    }

    private static void ApplyTheme(TextEditor e)
    {
        e.Background = ThemeService.Brush("SolidBgBrush");
        e.Foreground = ThemeService.Brush("FgBrush");
        e.LineNumbersForeground = ThemeService.Brush("SubBrush");
        e.TextArea.SelectionBrush = ThemeService.Brush("SelectBrush");
        e.TextArea.SelectionForeground = null;
        e.TextArea.SelectionBorder = new Pen(ThemeService.Brush("AccentBrush"), 1);
        e.TextArea.Caret.CaretBrush = ThemeService.Brush("AccentBrush");
        e.TextArea.TextView.CurrentLineBackground = ThemeService.Brush("HoverBrush");
        e.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        e.TextArea.TextView.LinkTextForegroundBrush = ThemeService.Brush("FgBrush");
        e.SetValue(FoldingMargin.FoldingMarkerBrushProperty, ThemeService.Brush("SubBrush"));
        e.SetValue(FoldingMargin.FoldingMarkerBackgroundBrushProperty, ThemeService.Brush("SolidBgBrush"));
        e.SetValue(FoldingMargin.SelectedFoldingMarkerBrushProperty, ThemeService.Brush("FgBrush"));
        e.SetValue(FoldingMargin.SelectedFoldingMarkerBackgroundBrushProperty, ThemeService.Brush("SolidBgBrush"));
    }

    private void ApplyThemeToEditors()
    {
        HighlightingService.Recolor();
        foreach (var d in _docs)
        {
            ApplyTheme(d.Editor);
            var h = d.Editor.SyntaxHighlighting;
            d.Editor.SyntaxHighlighting = null;
            d.Editor.SyntaxHighlighting = h;
        }
    }

    private void SetLanguage(EditorDocument doc, string? definition)
    {
        doc.Editor.SyntaxHighlighting = HighlightingService.Get(definition);
        if (doc.Folding != null) { FoldingManager.Uninstall(doc.Folding); doc.Folding = null; }
        doc.FoldingStrategy = definition switch
        {
            "XML" or "HTML" => new XmlFoldingStrategy(),
            "C#" or "C++" or "Java" or "JavaScript" or "Json" or "CSS" or "PowerShell" or "PHP" => new BraceFoldingStrategy(),
            "Python" or "YAML" => new IndentFoldingStrategy(),
            _ => null,
        };
        if (doc.FoldingStrategy != null && doc.Editor.Document.TextLength < 5_000_000)
        {
            doc.Folding = FoldingManager.Install(doc.Editor.TextArea);
            UpdateFoldings(doc);
        }
    }

    private static void UpdateFoldings(EditorDocument? doc)
    {
        if (doc?.Folding == null) return;
        try
        {
            switch (doc.FoldingStrategy)
            {
                case XmlFoldingStrategy x: x.UpdateFoldings(doc.Folding, doc.Editor.Document); break;
                case BraceFoldingStrategy b: doc.Folding.UpdateFoldings(b.CreateNewFoldings(doc.Editor.Document), -1); break;
                case IndentFoldingStrategy i: doc.Folding.UpdateFoldings(i.CreateNewFoldings(doc.Editor.Document), -1); break;
            }
        }
        catch (Exception ex) { Log.Warn("Folding update failed: " + ex.Message); }
    }

    private void Activate(EditorDocument doc)
    {
        if (_active != null) _active.IsActive = false;
        _active = doc;
        doc.IsActive = true;
        EditorHost.Content = doc.Editor;
        Title = $"{doc.Title} · EasyFile editor";
        WrapToggle.IsChecked = doc.Editor.WordWrap;
        WsToggle.IsChecked = doc.Editor.Options.ShowSpaces;
        ReadOnlyText.Visibility = doc.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
        _suppressLanguage = true;
        string name = doc.Editor.SyntaxHighlighting?.Name ?? "";
        int idx = Array.FindIndex(HighlightingService.Languages, l => l.Definition == name);
        LanguageBox.SelectedIndex = Math.Max(0, idx);
        _suppressLanguage = false;
        UpdateStatus();
        UpdateEmpty();
        if (PreviewBorder.Visibility == Visibility.Visible) RenderPreview();
        Dispatcher.BeginInvoke(() => doc.Editor.TextArea.Focus(), DispatcherPriority.Input);
    }

    private void UpdateEmpty() => EmptyText.Visibility = _docs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateStatus()
    {
        if (_active == null) { PosText.Text = SelText.Text = ""; return; }
        var caret = _active.Editor.TextArea.Caret;
        PosText.Text = $"LN {caret.Line}  COL {caret.Column}";
        int sel = _active.Editor.SelectionLength;
        SelText.Text = sel > 0 ? $"{sel} SELECTED" : $"{_active.Editor.Document.LineCount} LINES";
        EncodingButton.Content = TextEncoding.Label(_active.Encoding);
        EolButton.Content = TextEncoding.Label(_active.LineEnding);
    }

    private void Message(string text) => MessageText.Text = text;

    // ---- keyboard -----------------------------------------------------------------------------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift), alt = mods.HasFlag(ModifierKeys.Alt);
        bool handled = true;
        if (ctrl && key == Key.S && shift) SaveAs();
        else if (ctrl && key == Key.S) Save(_active);
        else if (ctrl && key == Key.F && shift) Format();
        else if (ctrl && key == Key.F) ShowFind(replace: false);
        else if (ctrl && key == Key.H) ShowFind(replace: true);
        else if (ctrl && key == Key.G) GoToLinePrompt();
        else if (ctrl && key == Key.W || ctrl && key == Key.F4) { if (_active != null) CloseDoc(_active); }
        else if (ctrl && key == Key.Tab) NextTab(shift ? -1 : 1);
        else if (ctrl && shift && key == Key.V) TogglePreview();
        else if (alt && key == Key.Z) ToggleWrap();
        else if (key == Key.F3) FindNext(!shift);
        else if (key == Key.Escape && FindBar.Visibility == Visibility.Visible) HideFind();
        else handled = false;
        e.Handled = handled;
    }

    private void NextTab(int d)
    {
        if (_docs.Count < 2 || _active == null) return;
        Activate(_docs[(_docs.IndexOf(_active) + d + _docs.Count) % _docs.Count]);
    }

    // ---- tabs ---------------------------------------------------------------------------------

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: EditorDocument d }) Activate(d);
    }

    private void Tab_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { Tag: EditorDocument d }) CloseDoc(d);
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: EditorDocument d }) CloseDoc(d);
        e.Handled = true;
    }

    private bool ConfirmDiscard(EditorDocument d)
    {
        if (!d.Dirty) return true;
        Activate(d);
        int c = Dialogs.Choose(this, "UNSAVED CHANGES", $"Save changes to \"{d.Title}\"?", new[] { "Save", "Don't save", "Cancel" });
        if (c == 0) return Save(d);
        return c == 1;
    }

    private void CloseDoc(EditorDocument d)
    {
        if (!ConfirmDiscard(d)) return;
        int i = _docs.IndexOf(d);
        _docs.Remove(d);
        if (d.Folding != null) FoldingManager.Uninstall(d.Folding);
        if (_docs.Count == 0) { Close(); return; }
        Activate(_docs[Math.Min(i, _docs.Count - 1)]);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (var d in _docs.ToList())
            if (!ConfirmDiscard(d)) { e.Cancel = true; return; }
        ThemeService.ThemeChanged -= ApplyThemeToEditors;
    }

    // ---- save ---------------------------------------------------------------------------------

    private bool Save(EditorDocument? d, string? targetPath = null)
    {
        if (d == null) return false;
        string target = targetPath ?? d.Path;
        if (d.ReadOnly && targetPath == null)
        {
            Message("This file is open read-only. Use Save as to write a copy.");
            return false;
        }
        string text = d.Editor.Text;
        if (d.LineEnding is LineEnding.CRLF or LineEnding.LF or LineEnding.CR && TextEncoding.DetectLineEnding(text) is LineEnding.Mixed)
            text = TextEncoding.ConvertLineEndings(text, d.LineEnding);
        if (!TextEncoding.CanRepresent(text, d.Encoding))
        {
            int c = Dialogs.Choose(this, "ENCODING", $"Some characters cannot be stored as {TextEncoding.Label(d.Encoding)} and would be lost.", new[] { "Save as UTF-8", "Save anyway", "Cancel" });
            if (c == 0) d.Encoding = EncodingKind.Utf8;
            else if (c != 1) return false;
        }
        try
        {
            if (File.Exists(target))
            {
                var attrs = File.GetAttributes(target);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    if (!Dialogs.Confirm(this, "READ-ONLY FILE", $"\"{Path.GetFileName(target)}\" is marked read-only. Clear the read-only flag and save?", "Save")) return false;
                    File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
                }
                if (targetPath == null && File.GetLastWriteTimeUtc(target) != d.LastWriteUtc &&
                    !Dialogs.Confirm(this, "CHANGED ON DISK", "The file was changed by another program since you opened it. Overwrite those changes?", "Overwrite", destructive: true))
                    return false;
                // Hard rule: keep a backup of what is about to be overwritten.
                if (BackupService.Backup(target) == null &&
                    !Dialogs.Confirm(this, "NO BACKUP", "A backup copy could not be made (see the log). Save anyway?", "Save anyway", destructive: true))
                    return false;
            }
            byte[] bytes = TextEncoding.Encode(text, d.Encoding);
            SafeReplace.WriteFile(target, s => s.Write(bytes));
            if (targetPath != null) { d.Path = targetPath; d.RaiseTitle(); d.ReadOnly = false; d.Editor.IsReadOnly = false; Title = $"{d.Title} · EasyFile editor"; }
            d.LastWriteUtc = File.GetLastWriteTimeUtc(target);
            d.Dirty = false;
            Message($"Saved {DateTime.Now:HH:mm:ss} · backup kept in %APPDATA%\\EasyFile\\backups");
            FilesHost.MainWin?.Vm.RefreshFolders(new[] { Path.GetDirectoryName(target)! });
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Save failed", ex);
            Dialogs.Info(this, "SAVE FAILED", Core.ErrorText.Friendly(ex, target), target, error: true);
            return false;
        }
    }

    private void SaveAs()
    {
        if (_active == null) return;
        var dlg = new SaveFileDialog { FileName = _active.Title, InitialDirectory = Path.GetDirectoryName(_active.Path), Filter = "All files|*.*" };
        if (dlg.ShowDialog(this) == true) Save(_active, dlg.FileName);
    }

    private void CheckExternalChanges()
    {
        foreach (var d in _docs.ToList())
        {
            try
            {
                if (!File.Exists(d.Path)) continue;
                var t = File.GetLastWriteTimeUtc(d.Path);
                if (t == d.LastWriteUtc) continue;
                if (d.Dirty && !Dialogs.Confirm(this, "CHANGED ON DISK", $"\"{d.Title}\" changed on disk. Reload it and lose your unsaved edits?", "Reload", destructive: true))
                {
                    d.LastWriteUtc = t; // the user chose to keep their edits
                    continue;
                }
                Reload(d, d.Encoding);
                // Only after a successful reload: on failure the old time stays, so the next activation retries
                // and Save still warns before overwriting the newer file.
                d.LastWriteUtc = t;
                Message($"Reloaded {d.Title} (changed on disk)");
            }
            catch (Exception ex)
            {
                Log.Warn($"Reloading {d.Path} after an outside change failed: {ex.Message}");
                Message($"{d.Title} changed on disk but could not be reloaded: {Core.ErrorText.Friendly(ex, d.Path)}");
            }
        }
    }

    private void Reload(EditorDocument d, EncodingKind enc)
    {
        byte[] bytes = File.ReadAllBytes(d.Path);
        string text = TextEncoding.Decode(bytes, enc);
        int caret = d.Editor.CaretOffset;
        d.Editor.Document.Text = text;
        d.Editor.CaretOffset = Math.Min(caret, text.Length);
        d.Encoding = enc;
        d.Dirty = false;
        UpdateStatus();
    }

    // ---- encoding / line endings ----------------------------------------------------------------

    private void Encoding_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        var m = new ContextMenu();
        FilesHost.UseTheme(m);
        var reopen = new MenuItem { Header = "Reopen with encoding" };
        var saveWith = new MenuItem { Header = "Save with encoding" };
        foreach (EncodingKind k in Enum.GetValues(typeof(EncodingKind)))
        {
            var kk = k;
            var r = new MenuItem { Header = TextEncoding.Label(k) + (k == _active.Encoding ? "  ●" : "") };
            r.Click += (_, _) =>
            {
                if (_active.Dirty && !Dialogs.Confirm(this, "REOPEN", "Reopening discards unsaved edits.", "Reopen", destructive: true)) return;
                Reload(_active, kk);
                Message($"Reopened as {TextEncoding.Label(kk)}");
            };
            reopen.Items.Add(r);
            var s = new MenuItem { Header = TextEncoding.Label(k) + (k == _active.Encoding ? "  ●" : "") };
            s.Click += (_, _) =>
            {
                _active.Encoding = kk;
                _active.Dirty = true;
                UpdateStatus();
                Message($"Will save as {TextEncoding.Label(kk)} (Ctrl+S)");
            };
            saveWith.Items.Add(s);
        }
        m.Items.Add(reopen);
        m.Items.Add(saveWith);
        m.PlacementTarget = EncodingButton;
        m.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        m.IsOpen = true;
    }

    private void Eol_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        var m = new ContextMenu();
        FilesHost.UseTheme(m);
        foreach (var le in new[] { LineEnding.CRLF, LineEnding.LF })
        {
            var mi = new MenuItem { Header = $"Convert to {TextEncoding.Label(le)}" + (le == _active.LineEnding ? "  ●" : "") };
            mi.Click += (_, _) =>
            {
                if (_active.ReadOnly) return;
                string converted = TextEncoding.ConvertLineEndings(_active.Editor.Text, le);
                _active.Editor.Document.Text = converted;
                _active.LineEnding = le;
                _active.Dirty = true;
                UpdateStatus();
            };
            m.Items.Add(mi);
        }
        m.PlacementTarget = EolButton;
        m.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        m.IsOpen = true;
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguage || _active == null || LanguageBox.SelectedIndex < 0) return;
        SetLanguage(_active, HighlightingService.Languages[LanguageBox.SelectedIndex].Definition);
        if (PreviewBorder.Visibility == Visibility.Visible) RenderPreview();
    }

    // ---- find / replace -----------------------------------------------------------------------

    private void ShowFind(bool replace)
    {
        FindBar.Visibility = Visibility.Visible;
        ReplaceBox.IsEnabled = !(_active?.ReadOnly ?? true);
        if (_active != null && _active.Editor.SelectionLength > 0 && !_active.Editor.SelectedText.Contains('\n'))
            FindBox.Text = _active.Editor.SelectedText;
        (replace ? (Control)ReplaceBox : FindBox).Focus();
        if (!replace) FindBox.SelectAll();
        CountMatches();
    }

    private void HideFind()
    {
        FindBar.Visibility = Visibility.Collapsed;
        _active?.Editor.TextArea.Focus();
    }

    private Regex? BuildRegex(bool quiet = false)
    {
        if (FindBox.Text.Length == 0) return null;
        string pattern = FindRegex.IsChecked == true ? FindBox.Text : Regex.Escape(FindBox.Text);
        if (FindWord.IsChecked == true) pattern = $@"\b{pattern}\b";
        try
        {
            return new Regex(pattern, (FindCase.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.Multiline, TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException ex)
        {
            if (!quiet) FindCount.Text = "bad regex";
            Message("Regex error: " + ex.Message);
            return null;
        }
    }

    private void CountMatches()
    {
        var rx = BuildRegex(quiet: false);
        if (rx == null || _active == null) { FindCount.Text = FindBox.Text.Length == 0 ? "" : FindCount.Text; return; }
        try { FindCount.Text = $"{rx.Matches(_active.Editor.Text).Count} found"; }
        catch (RegexMatchTimeoutException) { FindCount.Text = "too slow"; }
    }

    private void FindNext(bool forward)
    {
        if (_active == null) return;
        if (FindBar.Visibility != Visibility.Visible) { ShowFind(false); return; }
        var rx = BuildRegex();
        if (rx == null) return;
        var ed = _active.Editor;
        string text = ed.Text;
        Match? m = null;
        try
        {
            if (forward)
            {
                int start = ed.SelectionStart + ed.SelectionLength;
                m = rx.Match(text, Math.Min(start, text.Length));
                if (!m.Success) m = rx.Match(text, 0); // wrap
            }
            else
            {
                int limit = ed.SelectionStart;
                Match? last = null;
                foreach (Match x in rx.Matches(text)) { if (x.Index < limit) last = x; else break; }
                if (last == null) foreach (Match x in rx.Matches(text)) last = x; // wrap to the end
                m = last;
            }
        }
        catch (RegexMatchTimeoutException) { Message("The search took too long."); return; }
        if (m == null || !m.Success) { Message("No matches"); return; }
        ed.Select(m.Index, m.Length);
        ed.ScrollTo(ed.Document.GetLineByOffset(m.Index).LineNumber, 0);
        Message("");
    }

    private void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null || _active.ReadOnly) return;
        var rx = BuildRegex();
        if (rx == null) return;
        var ed = _active.Editor;
        if (ed.SelectionLength > 0)
        {
            var m = rx.Match(ed.SelectedText);
            if (m.Success && m.Index == 0 && m.Length == ed.SelectionLength)
            {
                string replacement = FindRegex.IsChecked == true ? m.Result(ReplaceBox.Text) : ReplaceBox.Text;
                ed.Document.Replace(ed.SelectionStart, ed.SelectionLength, replacement);
            }
        }
        FindNext(true);
        CountMatches();
    }

    private void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null || _active.ReadOnly) return;
        var rx = BuildRegex();
        if (rx == null) return;
        var ed = _active.Editor;
        try
        {
            int count = rx.Matches(ed.Text).Count;
            if (count == 0) { Message("No matches"); return; }
            string replacement = FindRegex.IsChecked == true ? ReplaceBox.Text : ReplaceBox.Text.Replace("$", "$$");
            string result = rx.Replace(ed.Text, replacement);
            ed.Document.BeginUpdate();
            ed.Document.Replace(0, ed.Document.TextLength, result); // one undo step
            ed.Document.EndUpdate();
            Message($"Replaced {count} occurrence(s). Ctrl+Z undoes it.");
            CountMatches();
        }
        catch (RegexMatchTimeoutException) { Message("The replace took too long."); }
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FindNext(!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; }
    }

    private void ReplaceBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Replace_Click(sender, e); e.Handled = true; }
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e) => CountMatches();
    private void FindOpt_Changed(object sender, RoutedEventArgs e) => CountMatches();
    private void FindPrev_Click(object sender, RoutedEventArgs e) => FindNext(false);
    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext(true);
    private void FindClose_Click(object sender, RoutedEventArgs e) => HideFind();
    private void Find_Click(object sender, RoutedEventArgs e) => ShowFind(false);

    // ---- go to line ---------------------------------------------------------------------------

    private void GoToLinePrompt()
    {
        if (_active == null) return;
        int max = _active.Editor.Document.LineCount;
        string? s = Dialogs.Input(this, "GO TO LINE", $"Line number (1 – {max}), optionally :column", _active.Editor.TextArea.Caret.Line.ToString(), ok: "Go",
            validate: t => int.TryParse(t.Split(':')[0].Trim(), out int n) && n >= 1 && n <= max ? null : $"Enter a number from 1 to {max}.");
        if (s == null) return;
        var parts = s.Split(':');
        int col = parts.Length > 1 && int.TryParse(parts[1], out var c) ? c : 1;
        GoToLine(int.Parse(parts[0].Trim()), col);
    }

    private void GoToLine(int line, int col = 1)
    {
        if (_active == null) return;
        var ed = _active.Editor;
        line = Math.Clamp(line, 1, ed.Document.LineCount);
        var l = ed.Document.GetLineByNumber(line);
        ed.CaretOffset = Math.Min(l.Offset + Math.Max(0, col - 1), l.EndOffset);
        ed.ScrollTo(line, col);
        ed.TextArea.Focus();
    }

    private void GoTo_Click(object sender, RoutedEventArgs e) => GoToLinePrompt();

    // ---- view toggles -------------------------------------------------------------------------

    private void ToggleWrap()
    {
        if (_active == null) return;
        _active.Editor.WordWrap = !_active.Editor.WordWrap;
        WrapToggle.IsChecked = _active.Editor.WordWrap;
    }

    private void Wrap_Click(object sender, RoutedEventArgs e) => ToggleWrap();

    private void Ws_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        bool on = WsToggle.IsChecked == true;
        _active.Editor.Options.ShowSpaces = on;
        _active.Editor.Options.ShowTabs = on;
        _active.Editor.Options.ShowEndOfLine = on;
    }

    // ---- format / validate ----------------------------------------------------------------------

    private string? Kind()
    {
        if (_active == null) return null;
        string name = _active.Editor.SyntaxHighlighting?.Name ?? "";
        if (name == "Json") return "json";
        if (name is "XML" or "HTML") return "xml";
        string t = _active.Editor.Text.TrimStart();
        if (t.StartsWith('{') || t.StartsWith('[')) return "json";
        if (t.StartsWith('<')) return "xml";
        return null;
    }

    private void Format()
    {
        if (_active == null || _active.ReadOnly) return;
        string? kind = Kind();
        if (kind == null) { Message("Format works for JSON and XML."); return; }
        try
        {
            string formatted;
            if (kind == "json")
            {
                using var doc = JsonDocument.Parse(_active.Editor.Text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                    doc.WriteTo(w);
                formatted = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            }
            else
            {
                var x = XDocument.Parse(_active.Editor.Text, LoadOptions.PreserveWhitespace & LoadOptions.None);
                formatted = (x.Declaration != null ? x.Declaration + Environment.NewLine : "") + x.ToString(SaveOptions.None);
            }
            if (_active.LineEnding == LineEnding.CRLF) formatted = TextEncoding.ConvertLineEndings(formatted, LineEnding.CRLF);
            var ed = _active.Editor;
            ed.Document.Replace(0, ed.Document.TextLength, formatted);
            Message($"Formatted {kind.ToUpperInvariant()} (Ctrl+Z undoes it)");
        }
        catch (Exception ex) { ShowParseError(ex); }
    }

    private void Validate()
    {
        if (_active == null) return;
        string? kind = Kind();
        if (kind == null) { Message("Validate works for JSON and XML."); return; }
        try
        {
            if (kind == "json") JsonDocument.Parse(_active.Editor.Text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).Dispose();
            else XDocument.Parse(_active.Editor.Text);
            Message($"✓ Valid {kind.ToUpperInvariant()}");
        }
        catch (Exception ex) { ShowParseError(ex); }
    }

    private void ShowParseError(Exception ex)
    {
        int line = 0, col = 0;
        if (ex is JsonException je) { line = (int)(je.LineNumber ?? 0) + 1; col = (int)(je.BytePositionInLine ?? 0) + 1; }
        if (ex is XmlException xe) { line = xe.LineNumber; col = xe.LinePosition; }
        Message($"✗ {ex.Message.Split('\n')[0]}");
        if (line > 0) GoToLine(line, col);
    }

    private void Format_Click(object sender, RoutedEventArgs e) => Format();
    private void Validate_Click(object sender, RoutedEventArgs e) => Validate();

    // ---- markdown preview ---------------------------------------------------------------------

    private void TogglePreview()
    {
        bool show = PreviewBorder.Visibility != Visibility.Visible;
        PreviewBorder.Visibility = PreviewSplit.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PreviewCol.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PreviewSplitCol.Width = show ? new GridLength(8) : new GridLength(0);
        PreviewToggle.IsChecked = show;
        if (show) RenderPreview();
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => TogglePreview();

    private void RenderPreview()
    {
        if (_active == null) return;
        try
        {
            string body = SafePreviewBody(_active.Editor.Text);
            bool light = ThemeService.IsLight;
            string bg = light ? "#ffffff" : "#000000", fg = light ? "#000000" : "#ffffff", sub = light ? "#6e6e6e" : "#8a8a8a", line = light ? "#e3e3e3" : "#1f1f1f", card = light ? "#f6f6f6" : "#0b0b0b";
            string html = $@"<!doctype html><html><head><meta charset='utf-8'><meta http-equiv='X-UA-Compatible' content='IE=edge'>
<style>body{{background:{bg};color:{fg};font-family:'Segoe UI',sans-serif;font-size:14px;line-height:1.6;margin:18px 22px}}
a{{color:#D71921}} h1,h2,h3{{font-weight:600;border-bottom:1px solid {line};padding-bottom:4px}} code,pre{{font-family:'Cascadia Mono',Consolas,monospace;background:{card};border-radius:6px}}
code{{padding:1px 4px}} pre{{padding:10px;overflow:auto;border:1px solid {line}}} blockquote{{color:{sub};border-left:3px solid {line};margin:0;padding-left:12px}}
table{{border-collapse:collapse}} td,th{{border:1px solid {line};padding:4px 8px}} img{{max-width:100%}} hr{{border:0;border-top:1px solid {line}}}</style></head><body>{body}</body></html>";
            // NavigateToString uses no base URL, so local images/links in the markdown are not loaded (by design: preview only).
            var sb = new System.Text.StringBuilder(html.Length + 64);
            foreach (char ch in html) { if (ch < 128) sb.Append(ch); else sb.Append("&#").Append((int)ch).Append(';'); }
            Preview.NavigateToString(sb.ToString());
        }
        catch (Exception ex) { Message("Preview failed: " + ex.Message); }
    }

    /// <summary>
    /// Markdown to HTML for the preview, which runs in the old IE engine: no raw HTML, no {attribute} blocks
    /// (they could add onerror=…), links only to http(s)/mailto, images only from data: URLs (no remote loads).
    /// </summary>
    internal static string SafePreviewBody(string markdown)
    {
        var builder = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml();
        builder.Extensions.TryRemove<Markdig.Extensions.GenericAttributes.GenericAttributesExtension>();
        var pipeline = builder.Build();
        var doc = Markdown.Parse(markdown, pipeline);
        foreach (var link in Markdig.Syntax.MarkdownObjectExtensions.Descendants<Markdig.Syntax.Inlines.LinkInline>(doc))
        {
            if (link.IsImage) { if (!(link.Url ?? "").StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) link.Url = ""; }
            else if (!IsPreviewLink(link.Url)) link.Url = "";
        }
        foreach (var auto in Markdig.Syntax.MarkdownObjectExtensions.Descendants<Markdig.Syntax.Inlines.AutolinkInline>(doc))
            if (!auto.IsEmail && !IsPreviewLink(auto.Url)) auto.Url = "";
        return Markdown.ToHtml(doc, pipeline);
    }

    private static bool IsPreviewLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeMailto);

    /// <summary>Only the preview's own page loads in the browser control; a clicked web link opens in the user's browser.</summary>
    private void Preview_Navigating(object sender, System.Windows.Navigation.NavigatingCancelEventArgs e)
    {
        if (e.Uri == null) return;   // NavigateToString
        e.Cancel = true;
        if (!IsPreviewLink(e.Uri.OriginalString)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Message("Could not open the link: " + ex.Message); }
    }

    // ---- misc ---------------------------------------------------------------------------------

    private void Save_Click(object sender, RoutedEventArgs e) => Save(_active);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs();
    private void Hex_Click(object sender, RoutedEventArgs e) { if (_active != null) HexWindow.Open(_active.Path); }
}
