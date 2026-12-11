using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;

namespace EasyStart.Services;

public enum PreviewKind { Image, Text, Handler, Info }

/// <summary>What the preview panel shows for one file. <see cref="Image"/> is frozen (made off the UI thread).</summary>
public sealed record PreviewContent(PreviewKind Kind, string Path, string Details)
{
    public BitmapSource? Image { get; init; }
    public string? Text { get; init; }
    /// <summary>The Windows preview handler to host (Kind Handler).</summary>
    public Guid Handler { get; init; }
    /// <summary>A short note under the picture (Kind Info), e.g. why there is no preview.</summary>
    public string? Message { get; init; }
}

/// <summary>
/// Loads quick previews off the UI thread: pictures and PDFs (page 1, Windows.Data.Pdf) are decoded to a
/// frozen bitmap, text files read up to <see cref="TextBytes"/>, other types use their Windows preview
/// handler where one is registered, else a shell thumbnail. Online-only cloud files are never downloaded.
/// </summary>
public static class PreviewService
{
    public const int TextBytes = 64 * 1024;
    private const long MaxImageBytes = 80L * 1024 * 1024;

    private static readonly HashSet<string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    { ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif" };

    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".conf", ".toml",
        ".cs", ".xaml", ".csproj", ".sln", ".props", ".py", ".js", ".ts", ".tsx", ".jsx", ".css", ".scss", ".html", ".htm",
        ".c", ".h", ".cpp", ".hpp", ".java", ".go", ".rs", ".rb", ".php", ".sql", ".ps1", ".psm1", ".bat", ".cmd", ".sh",
        ".reg", ".gitignore", ".editorconfig", ".srt", ".tex", ".bib",
    };

    /// <summary>The preview handler interface id; a type's handler is registered under ShellEx\{this}.</summary>
    private const string PreviewHandlerIid = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";

    public static Task<PreviewContent> LoadAsync(string path, bool folder, int pixelWidth, CancellationToken ct) =>
        Task.Run(() => LoadCore(path, folder, Math.Max(64, pixelWidth), ct), ct);

    private static async Task<PreviewContent> LoadCore(string path, bool folder, int pixelWidth, CancellationToken ct)
    {
        if (folder)
            return new PreviewContent(PreviewKind.Info, path, "Folder") { Image = await Thumb(path, pixelWidth), Message = "Enter opens it in Files." };

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists) return new PreviewContent(PreviewKind.Info, path, "") { Message = "This file isn't there any more." };
        }
        catch (Exception ex) { return new PreviewContent(PreviewKind.Info, path, "") { Message = "Can't read this file: " + ex.Message }; }

        string details = $"{Size(info.Length)}  ·  {info.LastWriteTime:g}";
        if (IsOnlineOnly(info.Attributes))
            return new PreviewContent(PreviewKind.Info, path, details) { Message = "Online-only file: it isn't downloaded just to preview it." };

        string ext = info.Extension;
        ct.ThrowIfCancellationRequested();
        try
        {
            if (ImageTypes.Contains(ext) && info.Length <= MaxImageBytes && DecodeImage(path, pixelWidth) is { } img)
                return new PreviewContent(PreviewKind.Image, path, $"{details}  ·  {img.PixelWidth}×{img.PixelHeight}") { Image = img.Bitmap };
            if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && await RenderPdf(path, pixelWidth) is { } pdf)
                return new PreviewContent(PreviewKind.Image, path, $"{details}  ·  {pdf.Pages} page{(pdf.Pages == 1 ? "" : "s")}") { Image = pdf.Page };
            if (TextTypes.Contains(ext) || (HandlerFor(ext) == null && LooksLikeText(path)))
                return new PreviewContent(PreviewKind.Text, path, details) { Text = ReadText(path, info.Length) };
            if (HandlerFor(ext) is { } clsid)
                return new PreviewContent(PreviewKind.Handler, path, details) { Handler = clsid };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Warn($"Preview of {path} failed: {ex.Message}"); }
        ct.ThrowIfCancellationRequested();
        return new PreviewContent(PreviewKind.Info, path, details) { Image = await Thumb(path, pixelWidth), Message = "No preview for this type." };
    }

    /// <summary>A shell thumbnail, as the fallback picture.</summary>
    public static async Task<BitmapSource?> Thumb(string path, int pixelWidth)
    {
        try { return await IconService.ThumbnailAsync(path, Math.Min(256, pixelWidth)); }
        catch { return null; }
    }

    /// <summary>Recall-on-access / offline attributes: reading the contents would download the file.</summary>
    public static bool IsOnlineOnly(FileAttributes a) =>
        ((int)a & (0x400000 /* RECALL_ON_DATA_ACCESS */ | 0x40000 /* RECALL_ON_OPEN */)) != 0 || a.HasFlag(FileAttributes.Offline);

    public static string Size(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes:N0} bytes" : $"{v:0.#} {units[u]}";
    }

    private static (BitmapSource Bitmap, int PixelWidth, int PixelHeight)? DecodeImage(string path, int pixelWidth)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        fs.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = fs;
        if (w > pixelWidth) bmp.DecodePixelWidth = pixelWidth; // never decode a 40-megapixel photo at full size
        bmp.EndInit();
        bmp.Freeze();
        return (bmp, w, h);
    }

    private static async Task<(BitmapSource Page, uint Pages)?> RenderPdf(string path, int pixelWidth)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        if (doc.PageCount == 0) return null;
        using var page = doc.GetPage(0);
        using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ras, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)pixelWidth });
        using var stream = ras.AsStreamForRead();
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = stream;
        bmp.DecodePixelWidth = pixelWidth; // DestinationWidth is scaled by the display scale, so it can come out larger
        bmp.EndInit();
        bmp.Freeze();
        return (bmp, doc.PageCount);
    }

    /// <summary>No NUL bytes in the first 4 KB (and not empty): shown as text.</summary>
    private static bool LooksLikeText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[4096];
        int n = fs.Read(buf, 0, buf.Length);
        if (n == 0) return false;
        // UTF-16 text has NULs; its BOM says so.
        if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return true;
        return Array.IndexOf(buf, (byte)0, 0, n) < 0;
    }

    private static string ReadText(string path, long length)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buf = new char[TextBytes];
        int n = reader.ReadBlock(buf, 0, buf.Length);
        string text = new string(buf, 0, n);
        return length > TextBytes ? text + "\n…" : text;
    }

    /// <summary>The CLSID of the preview handler registered for a file type, or null (AssocQueryString, built into Windows).</summary>
    public static Guid? HandlerFor(string ext)
    {
        if (string.IsNullOrEmpty(ext)) return null;
        uint len = 64;
        var sb = new StringBuilder((int)len);
        int hr = AssocQueryString(ASSOCF_INIT_DEFAULTTOSTAR, ASSOCSTR_SHELLEXTENSION, ext, PreviewHandlerIid, sb, ref len);
        return hr == 0 && Guid.TryParse(sb.ToString(), out var g) ? g : null;
    }

    private const int ASSOCF_INIT_DEFAULTTOSTAR = 0x4, ASSOCSTR_SHELLEXTENSION = 16;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string pszAssoc, string pszExtra, StringBuilder pszOut, ref uint pcchOut);
}
