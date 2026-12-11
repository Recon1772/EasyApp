using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using EasyFile.Core.IO;
using EasyFile.Core.Text;
using EasyFile.Interop;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>Right-hand panel: Preview (Ctrl+P) and Properties (Alt+Enter).</summary>
public partial class SidePanel : UserControl
{
    private readonly MainViewModel _vm;
    private string _tab = "preview";
    private FileItem? _item;
    private TabViewModel? _paneTab;
    private int _count;
    private CancellationTokenSource? _cts;
    private PreviewHandlerHost? _shellHost;
    private MediaElement? _media;
    private readonly DispatcherTimer _debounce;

    public SidePanel(MainViewModel vm)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        _vm = vm;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Render(); };
        Unloaded += (_, _) => StopMedia();
    }

    public void ShowTab(string tab)
    {
        _tab = tab == "properties" ? "properties" : "preview";
        PreviewTab.IsChecked = _tab == "preview";
        PropsTab.IsChecked = _tab == "properties";
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t } && t != _tab)
        {
            _tab = t;
            ConfigService.Current.SidePanelTab = t;
            Render();
        }
    }

    public void Show(FileItem? item, int count, TabViewModel tab)
    {
        _item = item;
        _count = count;
        _paneTab = tab;
        _debounce.Stop();
        _debounce.Start();
    }

    private void StopMedia()
    {
        if (_media != null) { try { _media.Stop(); _media.Close(); } catch { } _media = null; }
        _shellHost?.Unload();
    }

    private void SetEmpty(string title, string detail = "")
    {
        Host.Content = null;
        Empty.Visibility = Visibility.Visible;
        EmptyTitle.Text = title;
        EmptyDetail.Text = detail;
    }

    private void SetContent(UIElement e)
    {
        Empty.Visibility = Visibility.Collapsed;
        Host.Content = e;
    }

    private async void Render()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        StopMedia();
        var item = _item;
        var paneTab = _paneTab;
        // Folder times on a share would be read on the UI thread; skip them there.
        bool folderProperties = item == null && _tab == "properties" && _count == 0 && paneTab is { IsFileSystem: true } && !NetworkPaths.IsNetwork(paneTab.Path);
        if (item == null && !folderProperties)
        {
            SetEmpty(_count > 1 ? $"{_count} SELECTED" : "NOTHING SELECTED", _count > 1 ? "Select a single item to preview it." : "");
            return;
        }
        try
        {
            // The pane's own folder (nothing selected) may have been deleted meanwhile: read it inside the try.
            item ??= new FileItem(paneTab!.Title, paneTab.Path, true, -1, Directory.GetLastWriteTime(paneTab.Path), Directory.GetCreationTime(paneTab.Path), FileAttributes.Directory);
            if (_tab == "properties") await RenderProperties(item, cts.Token);
            else await RenderPreview(item, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("Side panel: " + ex.Message);
            SetEmpty("NO PREVIEW", Core.ErrorText.Friendly(ex, item?.FullPath ?? paneTab?.Path));
        }
    }

    // ---- preview ------------------------------------------------------------------------------

    private async Task RenderPreview(FileItem item, CancellationToken ct)
    {
        if (item.Source == ItemSource.Archive || item.Source == ItemSource.RecycleBin && item.Recycled == null) { SetEmpty("NO PREVIEW", "Extract the file to preview it."); return; }
        if (item.Source == ItemSource.Remote) { SetEmpty("ON A SERVER", "Download it to a local folder (F5) to preview it."); return; }
        string path = item.FullPath;
        // Reading an online-only cloud file downloads it (and can stall on a big one): don't.
        if (!item.IsContainer && item.Source == ItemSource.FileSystem && CloudFiles.IsOnlineOnly(item.Attributes))
        {
            SetEmpty("ONLINE-ONLY", "This file is not on this device. Previewing it would download it.\nUse \"Always keep on this device\" first.");
            return;
        }
        if (item.IsContainer)
        {
            var info = await Task.Run(() =>
            {
                try
                {
                    var e = new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true }).Take(500).ToList();
                    return $"{e.Count(x => x is DirectoryInfo)} folders · {e.Count(x => x is FileInfo)} files" + (e.Count == 500 ? " (first 500)" : "");
                }
                catch (Exception ex) { return Core.ErrorText.Friendly(ex, path); }
            }, ct);
            ct.ThrowIfCancellationRequested();
            SetEmpty(item.Name.ToUpperInvariant(), info);
            return;
        }
        if (!File.Exists(path)) { SetEmpty("GONE", "The file no longer exists."); return; }

        if (FileTypes.IsImage(path))
        {
            var (bmp, fullW, fullH) = await Task.Run(() =>
            {
                // Read the real size first, then decode no larger than 1200 × 1200 (never upscale):
                // decoding a tall screenshot at a fixed width could otherwise take hundreds of MB.
                int w, h;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var f = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                    w = f.PixelWidth; h = f.PixelHeight;
                }
                var b = new BitmapImage();
                b.BeginInit();
                b.UriSource = new Uri(path);
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (w > 1200 || h > 1200)
                {
                    if (w >= h) b.DecodePixelWidth = 1200;
                    else b.DecodePixelHeight = 1200;
                }
                b.EndInit();
                b.Freeze();
                return (b, w, h);
            }, ct);
            ct.ThrowIfCancellationRequested();
            var panel = new DockPanel();
            var caption = new TextBlock { Text = $"{fullW} × {fullH}", Style = (Style)FindResource("Dim"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(caption, Dock.Bottom);
            panel.Children.Add(caption);
            panel.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
            SetContent(panel);
            return;
        }

        if (FileTypes.IsMedia(path)) { SetContent(MediaPlayer(path)); return; }

        // Office, PDF, fonts…: the Windows preview handler, if one is registered.
        if (!FileTypes.IsKnownText(path) && PreviewHandlerHost.FindHandler(path) != null)
        {
            _shellHost ??= new PreviewHandlerHost();
            SetContent(_shellHost);
            if (!_shellHost.Load(path)) SetEmpty("NO PREVIEW", "Windows has no previewer for this type.");
            return;
        }

        var (text, binary, truncated) = await Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[Math.Min(256 * 1024, fs.Length)];
            int n = fs.Read(buf, 0, buf.Length);
            buf = buf[..n];
            if (TextEncoding.LooksBinary(buf)) return ("", true, false);
            return (TextEncoding.Decode(buf, TextEncoding.Detect(buf, partialSample: fs.Length > n)), false, fs.Length > n);
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (binary) { SetEmpty("BINARY", $"{Format.Size(item.Size)} · open with F3 (hex)"); return; }
        var ed = new TextEditor
        {
            Text = text + (truncated ? "\n\n… (preview shows the first 256 KB)" : ""),
            IsReadOnly = true,
            FontFamily = new FontFamily(ConfigService.Current.Editor.FontFamily),
            FontSize = Math.Max(10, ConfigService.Current.Editor.FontSize - 1),
            ShowLineNumbers = true,
            WordWrap = true,
            Background = Brushes.Transparent,
            Foreground = ThemeService.Brush("FgBrush"),
            LineNumbersForeground = ThemeService.Brush("SubBrush"),
            SyntaxHighlighting = HighlightingService.Get(HighlightingService.DefinitionNameFor(path)),
        };
        SetContent(ed);
    }

    private UIElement MediaPlayer(string path)
    {
        _media = new MediaElement { Source = new Uri(path), LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform, Volume = 0.8 };
        var media = _media;
        var label = new TextBlock { Style = (Style)FindResource("Dim"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var play = new Button { Style = (Style)FindResource("OutlineButton"), Content = "Play", MinWidth = 70, Padding = new Thickness(12, 4, 12, 4) };
        var slider = new Slider { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 10, 0, 6) };
        bool playing = false, dragging = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            if (!media.NaturalDuration.HasTimeSpan) return;
            var d = media.NaturalDuration.TimeSpan;
            if (!dragging) { slider.Maximum = d.TotalSeconds; slider.Value = media.Position.TotalSeconds; }
            label.Text = $"{media.Position:mm\\:ss} / {d:mm\\:ss}";
        };
        slider.PreviewMouseDown += (_, _) => dragging = true;
        slider.PreviewMouseUp += (_, _) => { media.Position = TimeSpan.FromSeconds(slider.Value); dragging = false; };
        play.Click += (_, _) =>
        {
            if (playing) { media.Pause(); play.Content = "Play"; } else { media.Play(); play.Content = "Pause"; timer.Start(); }
            playing = !playing;
        };
        media.MediaEnded += (_, _) => { playing = false; play.Content = "Play"; media.Position = TimeSpan.Zero; };
        media.MediaFailed += (_, e) => label.Text = "Cannot play: " + e.ErrorException.Message;
        media.Unloaded += (_, _) => timer.Stop();
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(play);
        controls.Children.Add(label);
        var dock = new DockPanel();
        var bottom = new StackPanel();
        bottom.Children.Add(slider);
        bottom.Children.Add(controls);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(new Border { Background = Brushes.Black, CornerRadius = EasyApp.Theme.Radius.Control, ClipToBounds = true, Child = media, MinHeight = 60 });
        media.Loaded += (_, _) => { media.Play(); media.Pause(); };
        return dock;
    }

    // ---- properties ---------------------------------------------------------------------------

    private StackPanel _props = new();

    private void Section(string title)
    {
        _props.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Header"), FontSize = 11, Margin = new Thickness(0, 14, 0, 6) });
    }

    private void Row(string label, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Dim") });
        var v = new TextBox { Text = value, Style = (Style)FindResource("BareTextBox"), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        _props.Children.Add(g);
    }

    private async Task RenderProperties(FileItem item, CancellationToken ct)
    {
        _props = new StackPanel();
        var scroll = new ScrollViewer { Content = _props, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(4, 0, 8, 0) };
        _props.Children.Add(new TextBlock { Text = item.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        _props.Children.Add(new TextBlock { Text = item.TypeText, Style = (Style)FindResource("Dim") });
        SetContent(scroll);

        if (item.Source != ItemSource.FileSystem && item.Source != ItemSource.Drive)
        {
            Section("GENERAL");
            Row("Location", item.Source == ItemSource.RecycleBin ? item.Detail : item.FullPath);
            Row("Size", item.SizeText);
            Row(item.Source == ItemSource.RecycleBin ? "Deleted" : "Modified", item.ModifiedText);
            return;
        }

        string path = item.FullPath;
        bool isDir = Directory.Exists(path);
        FileSystemInfo fi = isDir ? new DirectoryInfo(path) : new FileInfo(path);
        if (!fi.Exists) { Row("", "It no longer exists."); return; }

        Section("GENERAL");
        Row("Location", Path.GetDirectoryName(path) ?? path);
        if (isDir)
        {
            Row("Size", "calculating…");
            var sizeBox = (TextBox)((Grid)_props.Children[^1]).Children[1];
            _ = Task.Run(() => Core.Operations.DeleteJobs.Measure(new[] { path }, ct), ct).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) sizeBox.Text = $"{Format.Size(t.Result.Bytes)} ({t.Result.Bytes:N0} bytes) · {t.Result.Items - 1:N0} items";
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        else Row("Size", $"{Format.Size(((FileInfo)fi).Length)} ({((FileInfo)fi).Length:N0} bytes)");
        Row("Created", fi.CreationTime.ToString("yyyy-MM-dd HH:mm:ss"));
        Row("Modified", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
        Row("Accessed", fi.LastAccessTime.ToString("yyyy-MM-dd HH:mm:ss"));
        if (fi.LinkTarget != null) Row("Link to", fi.LinkTarget);

        // Attributes (editable)
        Section("ATTRIBUTES");
        var boxes = new Dictionary<FileAttributes, CheckBox>();
        var wrap = new WrapPanel();
        foreach (var (a, label) in new[] { (FileAttributes.ReadOnly, "Read-only"), (FileAttributes.Hidden, "Hidden"), (FileAttributes.System, "System"), (FileAttributes.Archive, "Archive") })
        {
            var cb = new CheckBox { Content = label, IsChecked = (fi.Attributes & a) != 0, Margin = new Thickness(0, 2, 14, 2) };
            boxes[a] = cb;
            wrap.Children.Add(cb);
        }
        _props.Children.Add(wrap);
        var apply = new Button { Content = "Apply attributes", Style = (Style)FindResource("OutlineButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
        apply.Click += (_, _) =>
        {
            try
            {
                var attrs = File.GetAttributes(path);
                foreach (var (a, cb) in boxes) attrs = cb.IsChecked == true ? attrs | a : attrs & ~a;
                File.SetAttributes(path, attrs);
                _vm.Toast("Attributes updated");
                _ = _vm.Active.Active.RefreshAsync();
            }
            catch (Exception ex) { _vm.Toast(Core.ErrorText.Friendly(ex, path), error: true); }
        };
        _props.Children.Add(apply);

        // Version info / image / media (background)
        var details = await Task.Run(() => Details(path, isDir), ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (section, rows) in details)
        {
            Section(section);
            foreach (var (k, v) in rows) Row(k, v);
        }

        // Owner + NTFS permissions (read-only view)
        Section("SECURITY");
        var sec = await Task.Run(() => Security(path, isDir), ct);
        ct.ThrowIfCancellationRequested();
        Row("Owner", sec.Owner);
        foreach (var (who, what) in sec.Rules) Row(who, what);
        var adv = new Button { Content = "Windows security dialog…", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        adv.Click += (_, _) => ShellService.ShowProperties(Window.GetWindow(this), path);
        _props.Children.Add(adv);
    }

    private static List<(string, List<(string, string?)>)> Details(string path, bool isDir)
    {
        var result = new List<(string, List<(string, string?)>)>();
        if (isDir) return result;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".exe" or ".dll" or ".sys" or ".ocx" or ".msi" or ".cpl" or ".scr")
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                result.Add(("VERSION", new List<(string, string?)>
                {
                    ("Description", v.FileDescription), ("Product", v.ProductName), ("File version", v.FileVersion),
                    ("Product ver.", v.ProductVersion), ("Company", v.CompanyName), ("Copyright", v.LegalCopyright), ("Original name", v.OriginalFilename),
                }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Info($"Version info unreadable for {path}: {ex.Message}");
            }
        }
        if (FileTypes.IsImage(path))
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                var f = dec.Frames[0];
                var rows = new List<(string, string?)> { ("Dimensions", $"{f.PixelWidth} × {f.PixelHeight} px"), ("DPI", $"{f.DpiX:0} × {f.DpiY:0}"), ("Format", f.Format.ToString()) };
                if (f.Metadata is BitmapMetadata m)
                {
                    string? Safe(Func<string?> g) { try { return g(); } catch { return null; } }
                    rows.Add(("Camera", Safe(() => string.Join(" ", new[] { m.CameraManufacturer, m.CameraModel }.Where(s => !string.IsNullOrEmpty(s))))));
                    rows.Add(("Taken", Safe(() => m.DateTaken)));
                    rows.Add(("Software", Safe(() => m.ApplicationName)));
                    rows.Add(("Title", Safe(() => m.Title)));
                    rows.Add(("Exposure", Safe(() => m.GetQuery("System.Photo.ExposureTime")?.ToString())));
                    rows.Add(("ISO", Safe(() => m.GetQuery("System.Photo.ISOSpeed")?.ToString())));
                    rows.Add(("F-number", Safe(() => m.GetQuery("System.Photo.FNumber")?.ToString())));
                }
                result.Add(("IMAGE", rows));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                // Damaged or unsupported image: the panel just leaves the IMAGE section out.
                Log.Info($"Image details unreadable for {path}: {ex.Message}");
            }
        }
        if (FileTypes.IsMedia(path))
        {
            var rows = new List<(string, string?)>();
            if (ShellProperties.GetUInt(path, ShellProperties.Duration) is ulong d) rows.Add(("Duration", TimeSpan.FromTicks((long)d).ToString(@"h\:mm\:ss")));
            if (ShellProperties.GetUInt(path, ShellProperties.FrameWidth) is ulong w && ShellProperties.GetUInt(path, ShellProperties.FrameHeight) is ulong h) rows.Add(("Video", $"{w} × {h}"));
            if (ShellProperties.GetUInt(path, ShellProperties.BitRate) is ulong br) rows.Add(("Bit rate", $"{br / 1000} kbps"));
            if (rows.Count > 0) result.Add(("MEDIA", rows));
        }
        if (Core.Tools.TextTools.IsBlocked(path)) result.Add(("DOWNLOADED", new List<(string, string?)> { ("Mark", "Downloaded from the internet (use Tools > Unblock to remove the mark)") }));
        return result;
    }

    private static (string Owner, List<(string, string)> Rules) Security(string path, bool isDir)
    {
        try
        {
            FileSystemSecurity s = isDir ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            string owner = AccountName(s.GetOwner(typeof(SecurityIdentifier)));
            var rules = new List<(string, string)>();
            foreach (FileSystemAccessRule r in s.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                rules.Add((AccountName(r.IdentityReference), $"{(r.AccessControlType == AccessControlType.Deny ? "DENY " : "")}{Rights(r.FileSystemRights)}{(r.IsInherited ? " (inherited)" : "")}"));
            return (owner, rules.Take(16).ToList());
        }
        catch (Exception ex) { return (Core.ErrorText.Friendly(ex, path), new List<(string, string)>()); }
    }

    private static string AccountName(IdentityReference? id)
    {
        if (id == null) return "?";
        try { return id.Translate(typeof(NTAccount)).Value; } catch { return id.Value; }
    }

    private static string Rights(FileSystemRights r)
    {
        if ((r & FileSystemRights.FullControl) == FileSystemRights.FullControl) return "Full control";
        if ((r & FileSystemRights.Modify) == FileSystemRights.Modify) return "Modify";
        if ((r & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute) return (r & FileSystemRights.Write) != 0 ? "Read, execute, write" : "Read & execute";
        if ((r & FileSystemRights.Read) == FileSystemRights.Read) return (r & FileSystemRights.Write) != 0 ? "Read & write" : "Read";
        return r.ToString();
    }
}
