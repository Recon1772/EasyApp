using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Core.Tools;
using EasyFile.Core.Undo;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>Resize and/or convert images to JPG, PNG, BMP or TIFF. Originals are never touched.</summary>
public sealed class ImageToolsWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<string> _files;
    private readonly RadioButton _jpg = new() { Content = "JPG", GroupName = "fmt", IsChecked = true };
    private readonly RadioButton _png = new() { Content = "PNG", GroupName = "fmt" };
    private readonly RadioButton _bmp = new() { Content = "BMP", GroupName = "fmt" };
    private readonly RadioButton _tif = new() { Content = "TIFF", GroupName = "fmt" };
    private readonly RadioButton _webp = new() { Content = "WebP", GroupName = "fmt", IsEnabled = false, ToolTip = "Windows has no WebP encoder; WebP files can be read and converted to other formats." };
    private readonly RadioButton _keep = new() { Content = "Same as original", GroupName = "fmt" };
    private readonly TextBox _maxW = new() { Text = "1920", Width = 90 };
    private readonly TextBox _maxH = new() { Text = "1920", Width = 90 };
    private readonly CheckBox _resize = new() { Content = "Fit within (px)", IsChecked = true, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _quality = new() { Minimum = 40, Maximum = 100, Value = 88, Width = 240, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly TextBlock _qText = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly RadioButton _outSub = new() { Content = $"\"{ImageOutput.SubfolderName}\" subfolder", GroupName = "out", IsChecked = true };
    private readonly RadioButton _outSame = new() { Content = "Same folder", GroupName = "out" };
    private readonly RadioButton _outOther = new() { Content = "Other pane's folder", GroupName = "out" };
    private readonly RadioButton _outPick = new() { Content = "Choose…", GroupName = "out" };
    private string? _picked;

    public ImageToolsWindow(MainViewModel vm, IReadOnlyList<string> files) : base("Resize / convert", 640, 560)
    {
        _vm = vm;
        _files = files;
        Subtitle.Text = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} images";
        var s = new StackPanel();
        s.Children.Add(Header("OUTPUT FORMAT", 0));
        var fmts = new WrapPanel();
        foreach (var r in new[] { _jpg, _png, _bmp, _tif, _webp, _keep }) fmts.Children.Add(r);
        s.Children.Add(fmts);
        s.Children.Add(Header("SIZE"));
        var size = new StackPanel { Orientation = Orientation.Horizontal };
        size.Children.Add(_resize);
        EasyApp.Theme.AccessibleName.Label(_maxW, "Maximum width in pixels");
        EasyApp.Theme.AccessibleName.Label(_maxH, "Maximum height in pixels");
        EasyApp.Theme.AccessibleName.Label(_quality, "JPG quality");
        size.Children.Add(_maxW);
        size.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        size.Children.Add(_maxH);
        s.Children.Add(size);
        s.Children.Add(new TextBlock { Text = "Keeps the aspect ratio. Smaller images are never enlarged.", Style = (Style)FindResource("Dim"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
        s.Children.Add(Header("JPG QUALITY"));
        var q = new StackPanel { Orientation = Orientation.Horizontal };
        q.Children.Add(_quality);
        q.Children.Add(_qText);
        _quality.ValueChanged += (_, _) => _qText.Text = ((int)_quality.Value).ToString();
        _qText.Text = "88";
        s.Children.Add(q);
        s.Children.Add(Header("SAVE TO"));
        _outOther.IsEnabled = vm.Other != vm.Active && vm.Other.Folder != null;
        _outPick.Click += (_, _) => PickFolder();
        var outs = new WrapPanel();
        foreach (var r in new[] { _outSub, _outSame, _outOther, _outPick }) outs.Children.Add(r);
        s.Children.Add(outs);
        s.Children.Add(new TextBlock { Text = "New files always get a new name (\"-resized\", \" (2)\"…); originals and existing files are never overwritten.", Style = (Style)FindResource("Dim"), FontSize = 11, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(Btn("Cancel", (_, _) => Close()));
        buttons.Children.Add(Btn("Convert", (_, _) => Start(), primary: true));
        s.Children.Add(buttons);
        SetBody(s);
    }

    private void Start()
    {
        int maxW = 0, maxH = 0;
        if (_resize.IsChecked == true && (!int.TryParse(_maxW.Text, out maxW) || !int.TryParse(_maxH.Text, out maxH) || maxW < 1 || maxH < 1))
        {
            Subtitle.Text = "Enter a width and height in pixels.";
            return;
        }
        string fmt = _jpg.IsChecked == true ? ".jpg" : _png.IsChecked == true ? ".png" : _bmp.IsChecked == true ? ".bmp" : _tif.IsChecked == true ? ".tif" : "";
        int quality = (int)_quality.Value;
        if (_outPick.IsChecked == true && _picked == null) { Subtitle.Text = "Choose an output folder."; return; }
        var mode = _outSub.IsChecked == true ? ImageOutputMode.Subfolder : _outSame.IsChecked == true ? ImageOutputMode.SameFolder : ImageOutputMode.Folder;
        string? chosen = _outOther.IsChecked == true ? _vm.Other.Folder : _picked;
        bool resize = _resize.IsChecked == true;
        var files = _files.ToList();
        _vm.Enqueue(new FileJob($"Convert {files.Count} image(s)", job =>
        {
            job.TotalItems = files.Count;
            var created = new List<string>();
            foreach (var f in files)
            {
                job.Checkpoint();
                job.CurrentItem = f;
                try
                {
                    string ext = fmt.Length > 0 ? fmt : Path.GetExtension(f).ToLowerInvariant();
                    if (ext is ".webp" or ".heic" or ".avif" or ".gif" or ".ico") ext = ".png"; // formats WPF cannot write
                    string dir = ImageOutput.FolderFor(f, mode, chosen);
                    Directory.CreateDirectory(dir);
                    string target = ImageOutput.Target(f, dir, ext, resize);
                    Convert(f, target, ext, resize ? maxW : 0, resize ? maxH : 0, quality);
                    created.Add(target);
                    job.AffectedFolders.Add(dir);
                    job.Outputs.Add(target);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { job.AddError(f, Core.ErrorText.Friendly(ex, f)); }
                job.ItemDone();
            }
            if (created.Count > 0) job.UndoEntry = new CopyUndo(created);
            job.Summary = $"{created.Count} image(s) written";
        }, "convert"));
        Close();
    }

    private void PickFolder()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Save converted images to", InitialDirectory = Path.GetDirectoryName(_files[0]) };
        if (d.ShowDialog(this) == true) _picked = d.FolderName;
        _outPick.Content = _picked == null ? "Choose…" : "Folder: " + _picked;
        if (_picked == null) _outSub.IsChecked = true;
    }

    private static void Convert(string src, string target, string ext, int maxW, int maxH, int quality)
    {
        BitmapSource frame;
        using (var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            frame = dec.Frames[0];
            // Respect EXIF orientation so photos are not saved sideways.
            if (frame.Metadata is BitmapMetadata md)
            {
                try
                {
                    if (md.GetQuery("System.Photo.Orientation") is ushort o && o is 3 or 6 or 8)
                        frame = new TransformedBitmap(frame, new RotateTransform(o == 3 ? 180 : o == 6 ? 90 : 270));
                }
                catch { }
            }
        }
        if (maxW > 0 && maxH > 0)
        {
            double scale = Math.Min(1, Math.Min((double)maxW / frame.PixelWidth, (double)maxH / frame.PixelHeight));
            if (scale < 1) frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        }
        BitmapEncoder enc = ext switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = quality },
            ".bmp" => new BmpBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
        if (enc is JpegBitmapEncoder && frame.Format.BitsPerPixel == 32)
            frame = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0); // JPEG has no alpha
        enc.Frames.Add(BitmapFrame.Create(frame));
        WriteViaTemp(target, enc.Save);
    }

    /// <summary>Writes a new file under a fresh temp name, then renames it to <paramref name="target"/> (never over an
    /// existing file). If anything fails the temp file is removed.</summary>
    internal static void WriteViaTemp(string target, Action<Stream> write)
    {
        string part = Core.IO.SafeReplace.NewTempPath(target);
        try
        {
            using (var outFs = new FileStream(part, FileMode.CreateNew, FileAccess.Write)) write(outFs);
            File.Move(part, target);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }
}
