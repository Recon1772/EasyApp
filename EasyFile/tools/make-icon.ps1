# Generates Assets\EasyFile.ico: a black rounded square with a white dot-matrix "F"
# and a single red dot. Frames 16-48 are stored as 32-bit DIBs (best compatibility with
# System.Drawing.Icon for the tray); the 256 px frame is PNG-compressed.
param([string]$Out = (Join-Path $PSScriptRoot '..\..\Shared\EasyFile.Core\Assets\EasyFile.ico'))

Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

public static class NfIcon
{
    static readonly string[] N = { "XXXXX", "X....", "XXXX.", "X....", "X...." };

    static Bitmap Draw(int s)
    {
        var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float r = s * 0.24f;
            using (var path = new GraphicsPath())
            {
                path.AddArc(0, 0, r * 2, r * 2, 180, 90);
                path.AddArc(s - r * 2 - 1, 0, r * 2, r * 2, 270, 90);
                path.AddArc(s - r * 2 - 1, s - r * 2 - 1, r * 2, r * 2, 0, 90);
                path.AddArc(0, s - r * 2 - 1, r * 2, r * 2, 90, 90);
                path.CloseFigure();
                using (var b = new SolidBrush(Color.Black)) g.FillPath(b, path);
                if (s >= 32) using (var p = new Pen(Color.FromArgb(255, 48, 48, 48), Math.Max(1f, s / 64f))) g.DrawPath(p, path);
            }
            float pad = s * 0.2f, area = s - pad * 2, pitch = area / 5f, d = pitch * 0.78f;
            using (var w = new SolidBrush(Color.White))
                for (int y = 0; y < 5; y++)
                    for (int x = 0; x < 5; x++)
                        if (N[y][x] == 'X')
                            g.FillEllipse(w, pad + x * pitch + (pitch - d) / 2, pad + y * pitch + (pitch - d) / 2, d, d);
            float rd = Math.Max(2.5f, s * 0.13f);
            using (var red = new SolidBrush(Color.FromArgb(255, 0xD7, 0x19, 0x21)))
                g.FillEllipse(red, s - pad * 0.55f - rd, pad * 0.55f, rd, rd);
        }
        return bmp;
    }

    static byte[] Dib(Bitmap bmp)
    {
        int s = bmp.Width; var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        int maskRow = ((s + 31) / 32) * 4;
        w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(s * s * 4 + maskRow * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = s - 1; y >= 0; y--)
            for (int x = 0; x < s; x++) { var c = bmp.GetPixel(x, y); w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A); }
        w.Write(new byte[maskRow * s]);
        return ms.ToArray();
    }

    public static void Write(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var frames = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (var b = Draw(sizes[i]))
            {
                if (sizes[i] >= 256) { var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png); frames[i] = ms.ToArray(); }
                else frames[i] = Dib(b);
            }
        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset); offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
        }
    }
}
'@
$full = [IO.Path]::GetFullPath($Out)
[NfIcon]::Write($full)
Write-Host "Wrote $full"

