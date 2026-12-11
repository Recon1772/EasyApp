using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using EasyFile.Core.Hashing;
using EasyFile.Core.IO;
using EasyFile.Core.Text;
using EasyFile.Services;

namespace EasyFile.Views;

public sealed record DiffRow(string LeftNo, string LeftText, Brush LeftBrush, string RightNo, string RightText, Brush RightBrush, bool Changed);

/// <summary>Side-by-side text diff (DiffPlex). Binary files get a byte comparison instead.</summary>
public partial class CompareFilesWindow : Window
{
    private readonly string _left, _right;
    private List<DiffRow> _rows = new();

    public CompareFilesWindow(string left, string right)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        _left = left;
        _right = right;
        LeftPath.Text = left;
        RightPath.Text = right;
        Title = $"Compare · {Path.GetFileName(left)} ↔ {Path.GetFileName(right)}";
        ThemeService.ApplyTitleBar(this);
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); // keyboard users start on the first control
        Loaded += async (_, _) => await BuildAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F7) { Jump(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); e.Handled = true; }
            if (e.Key == Key.Escape) Close();
        };
    }

    private async Task BuildAsync()
    {
        Summary.Text = "Comparing…";
        bool ignoreWs = IgnoreWs.IsChecked == true, only = OnlyDiffs.IsChecked == true;
        Brush add = ThemeService.Brush("DiffAddBrush"), del = ThemeService.Brush("DiffDelBrush"), mod = ThemeService.Brush("DiffModBrush");
        Brush none = Brushes.Transparent, imaginary = ThemeService.Brush("HoverBrush");
        try
        {
            var result = await Task.Run(() =>
            {
                byte[] a = ReadHead(_left), b = ReadHead(_right);
                if (TextEncoding.LooksBinary(a) || TextEncoding.LooksBinary(b) || new FileInfo(_left).Length > 30_000_000 || new FileInfo(_right).Length > 30_000_000)
                    return (Binary: BinaryReport(), Rows: (List<DiffRow>?)null, Changes: 0);
                byte[] fa = File.ReadAllBytes(_left), fb = File.ReadAllBytes(_right);
                string ta = TextEncoding.Decode(fa, TextEncoding.Detect(fa));
                string tb = TextEncoding.Decode(fb, TextEncoding.Detect(fb));
                var model = SideBySideDiffBuilder.Diff(ta, tb, ignoreWs, false);
                var rows = new List<DiffRow>(model.OldText.Lines.Count);
                int changes = 0;
                bool inChange = false;
                for (int i = 0; i < model.OldText.Lines.Count; i++)
                {
                    var l = model.OldText.Lines[i];
                    var r = model.NewText.Lines[i];
                    bool changed = l.Type != ChangeType.Unchanged || r.Type != ChangeType.Unchanged;
                    if (changed && !inChange) changes++;
                    inChange = changed;
                    if (only && !changed) continue;
                    rows.Add(new DiffRow(l.Position?.ToString() ?? "", Clean(l.Text), BrushFor(l.Type),
                        r.Position?.ToString() ?? "", Clean(r.Text), BrushFor(r.Type), changed));
                }
                return (Binary: (string?)null, Rows: rows, Changes: changes);
            });

            Brush BrushFor(ChangeType t) => t switch
            {
                ChangeType.Deleted => del,
                ChangeType.Inserted => add,
                ChangeType.Modified => mod,
                ChangeType.Imaginary => imaginary,
                _ => none,
            };

            if (result.Binary != null)
            {
                Rows.Visibility = Visibility.Collapsed;
                BinaryText.Visibility = Visibility.Visible;
                BinaryText.Text = result.Binary;
                Summary.Text = "Binary comparison";
                return;
            }
            _rows = result.Rows!;
            Rows.ItemsSource = _rows;
            Summary.Text = result.Changes == 0 ? "Identical" : $"{result.Changes} change block(s)";
            Jump(1);
        }
        catch (Exception ex)
        {
            Log.Error("Compare failed", ex);
            Summary.Text = Core.ErrorText.Friendly(ex);
        }
    }

    private static string Clean(string? s) => (s ?? "").Replace("\t", "    ");

    private static byte[] ReadHead(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buf = new byte[Math.Min(8192, fs.Length)];
        int n = fs.Read(buf, 0, buf.Length);
        return buf[..n];
    }

    private string BinaryReport()
    {
        var a = new FileInfo(_left);
        var b = new FileInfo(_right);
        long firstDiff = -1;
        using (var fa = a.OpenRead())
        using (var fb = b.OpenRead())
        {
            var ba = new byte[1 << 16];
            var bb = new byte[1 << 16];
            long pos = 0;
            while (true)
            {
                int na = fa.Read(ba, 0, ba.Length), nb = fb.Read(bb, 0, bb.Length);
                int n = Math.Min(na, nb);
                for (int i = 0; i < n; i++) if (ba[i] != bb[i]) { firstDiff = pos + i; break; }
                if (firstDiff >= 0 || na == 0 || nb == 0) { if (firstDiff < 0 && na != nb) firstDiff = pos + n; break; }
                if (na != nb) { firstDiff = pos + n; break; }
                pos += n;
            }
        }
        string sizes = $"Left: {Format.Size(a.Length)} ({a.Length:N0} bytes)\nRight: {Format.Size(b.Length)} ({b.Length:N0} bytes)\n\n";
        if (firstDiff < 0) return sizes + "The files are byte-for-byte identical.\nSHA-256: " + HashService.Compute(_left, HashAlgo.SHA256);
        return sizes + $"The files differ. First difference at offset 0x{firstDiff:X} ({firstDiff:N0}).\nOpen both in the hex viewer to inspect.";
    }

    private void Jump(int dir)
    {
        if (_rows.Count == 0) return;
        int start = Rows.SelectedIndex < 0 ? (dir > 0 ? -1 : _rows.Count) : Rows.SelectedIndex;
        int i = start + dir;
        // skip the rest of the current block
        while (i >= 0 && i < _rows.Count && _rows[i].Changed && start >= 0 && start < _rows.Count && _rows[start].Changed) i += dir;
        while (i >= 0 && i < _rows.Count && !_rows[i].Changed) i += dir;
        if (i < 0 || i >= _rows.Count) return;
        Rows.SelectedIndex = i;
        Rows.ScrollIntoView(_rows[i]);
    }

    private async void Option_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) await BuildAsync(); }
    private void Next_Click(object sender, RoutedEventArgs e) => Jump(1);
    private void Prev_Click(object sender, RoutedEventArgs e) => Jump(-1);
}
