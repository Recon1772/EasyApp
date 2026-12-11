using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyStart.IconStudio.Models;

namespace EasyStart.IconStudio.Rendering;

public static class IcoEncoder
{
    private static readonly int[] IconSizes = [16, 24, 32, 48, 64, 128, 256];

    public static void SaveIco(
        string outputPath,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage = null,
        bool tintCustomImage = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var bytes = EncodeIcoBytes(icon, look, customImage, tintCustomImage);
        File.WriteAllBytes(outputPath, bytes);
    }

    public static void SavePng(
        string outputPath,
        IconDefinition icon,
        IconLookOptions look,
        int pixelSize = 512,
        ImageSource? customImage = null,
        bool tintCustomImage = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var bmp = IconRenderer.RenderToBitmap(icon, look, pixelSize, customImage, tintCustomImage);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);
    }

    public static byte[] EncodeIcoBytes(
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage = null,
        bool tintCustomImage = false)
    {
        var frames = new List<(int size, byte[] payload)>(IconSizes.Length);

        foreach (int size in IconSizes)
        {
            var rtb = IconRenderer.RenderToBitmap(icon, look, size, customImage, tintCustomImage);
            byte[] payload = size >= 128
                ? EncodePngFrame(rtb)
                : EncodeDibFrame(rtb, size);
            frames.Add((size, payload));
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        // ICONDIR header (6 bytes)
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // type = 1 (ICO)
        bw.Write((ushort)frames.Count);

        int offset = 6 + frames.Count * 16;

        // ICONDIRENTRY list
        foreach (var (size, payload) in frames)
        {
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0); // color count
            bw.Write((byte)0); // reserved
            bw.Write((ushort)1); // planes
            bw.Write((ushort)32); // bpp
            bw.Write((uint)payload.Length);
            bw.Write((uint)offset);
            offset += payload.Length;
        }

        // Image payloads
        foreach (var (_, payload) in frames)
        {
            bw.Write(payload);
        }

        bw.Flush();
        return ms.ToArray();
    }

    private static byte[] EncodePngFrame(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static byte[] EncodeDibFrame(BitmapSource source, int size)
    {
        // Convert Pbgra32 -> straight alpha Bgra32 so DIB renders cleanly without dark fringe
        var straight = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = size * 4;
        var topDown = new byte[stride * size];
        straight.CopyPixels(topDown, stride, 0);

        int andRowBytes = ((size + 31) / 32) * 4;
        int xorSize = stride * size;
        int andSize = andRowBytes * size;

        using var ms = new MemoryStream(40 + xorSize + andSize);
        using var bw = new BinaryWriter(ms);

        // BITMAPINFOHEADER (40 bytes)
        bw.Write((uint)40);              // biSize
        bw.Write(size);                  // biWidth
        bw.Write(size * 2);              // biHeight (XOR + AND)
        bw.Write((ushort)1);             // biPlanes
        bw.Write((ushort)32);            // biBitCount
        bw.Write((uint)0);               // biCompression = BI_RGB
        bw.Write((uint)(xorSize + andSize)); // biSizeImage
        bw.Write(0);                     // biXPelsPerMeter
        bw.Write(0);                     // biYPelsPerMeter
        bw.Write((uint)0);               // biClrUsed
        bw.Write((uint)0);               // biClrImportant

        // XOR mask: bottom-up BGRA
        for (int y = size - 1; y >= 0; y--)
        {
            bw.Write(topDown, y * stride, stride);
        }

        // AND mask: bottom-up 1bpp (1 = transparent where alpha == 0)
        var andRow = new byte[andRowBytes];
        for (int y = size - 1; y >= 0; y--)
        {
            Array.Clear(andRow);
            int rowStart = y * stride;
            for (int x = 0; x < size; x++)
            {
                byte alpha = topDown[rowStart + x * 4 + 3];
                if (alpha == 0)
                {
                    andRow[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }
            bw.Write(andRow);
        }

        bw.Flush();
        return ms.ToArray();
    }
}
