using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using EasyFile.Services;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace EasyFile.Core.IO;

/// <summary>
/// "Virtual" files: items that exist only inside another program (a file inside a zip in Explorer, Outlook
/// attachments, some browser downloads). They come as FileGroupDescriptorW (names) + FileContents (one per index).
/// Read while the data object is valid (during the drop or paste), on the UI thread that got it.
/// </summary>
public static class VirtualFiles
{
    public const string DescriptorFormat = "FileGroupDescriptorW";
    private const string ContentsFormat = "FileContents";

    public sealed record Entry(string RelativePath, bool IsDirectory, long Size, DateTime? Modified);

    public static bool IsPresent(System.Windows.IDataObject data) => data.GetDataPresent(DescriptorFormat);

    /// <summary>The clipboard's data object as COM sees it (WPF's wrapper hides the per-file index).</summary>
    public static ComDataObject? Clipboard() => OleGetClipboard(out var d) == 0 ? d : null;

    // FILEGROUPDESCRIPTORW: UINT count, then FILEDESCRIPTORW[count], 592 bytes each.
    private const int DescriptorSize = 592;
    private const uint FD_ATTRIBUTES = 0x4, FD_WRITESTIME = 0x20, FD_FILESIZE = 0x40;

    /// <summary>Parses the descriptor bytes. Names are made safe: no "..", no drive or root, no invalid characters.</summary>
    internal static List<Entry> Parse(byte[] b)
    {
        var list = new List<Entry>();
        if (b.Length < 4) return list;
        int count = BitConverter.ToInt32(b, 0);
        for (int i = 0; i < count && 4 + (i + 1) * DescriptorSize <= b.Length; i++)
        {
            int o = 4 + i * DescriptorSize;
            uint flags = BitConverter.ToUInt32(b, o);
            uint attrs = BitConverter.ToUInt32(b, o + 36);
            long write = BitConverter.ToInt64(b, o + 56);
            long size = ((long)BitConverter.ToUInt32(b, o + 64) << 32) | BitConverter.ToUInt32(b, o + 68);
            string name = Encoding.Unicode.GetString(b, o + 72, 520).Split('\0')[0];
            list.Add(new Entry(SafeRelative(name),
                (flags & FD_ATTRIBUTES) != 0 && (attrs & (uint)FileAttributes.Directory) != 0,
                (flags & FD_FILESIZE) != 0 ? size : -1,
                (flags & FD_WRITESTIME) != 0 && write > 0 ? DateTime.FromFileTimeUtc(write) : null));
        }
        return list;
    }

    internal static string SafeRelative(string name)
    {
        var parts = name.Split('\\', '/')
            .Select(p => string.Concat(p.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.'))
            .Where(p => p.Length > 0)
            .ToList();
        return parts.Count == 0 ? "download" : string.Join('\\', parts);
    }

    /// <summary>
    /// Writes every virtual item into <paramref name="folder"/>. A top-level name that already exists gets " (2)" etc.;
    /// items inside it follow. Returns the top-level names written (to select them). Throws on the first failure.
    /// </summary>
    public static List<string> WriteAll(ComDataObject data, string folder)
    {
        var fmt = new FORMATETC { cfFormat = Format(DescriptorFormat), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        data.GetData(ref fmt, out var medium);
        List<Entry> entries;
        try { entries = Parse(ReadHGlobal(medium.unionmember, -1)); }
        finally { ReleaseStgMedium(ref medium); }

        var topNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // as sent -> as written
        var written = new List<string>();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            string top = e.RelativePath.Split('\\')[0];
            if (!topNames.TryGetValue(top, out var newTop))
            {
                newTop = Path.GetFileName(PathParser.MakeUnique(folder, top));
                topNames[top] = newTop;
                written.Add(newTop);
            }
            string target = Path.Combine(folder, newTop + e.RelativePath[top.Length..]);
            if (e.IsDirectory) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            WriteContents(data, i, target, e.Size);
            if (e.Modified is { } m) File.SetLastWriteTimeUtc(target, m);
        }
        return written;
    }

    private static void WriteContents(ComDataObject data, int index, string target, long size)
    {
        var fmt = new FORMATETC { cfFormat = Format(ContentsFormat), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index,
            tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL };
        data.GetData(ref fmt, out var medium);
        try
        {
            using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            if (medium.tymed == TYMED.TYMED_HGLOBAL) { file.Write(ReadHGlobal(medium.unionmember, size)); return; }
            if (medium.tymed != TYMED.TYMED_ISTREAM) throw new IOException($"{Path.GetFileName(target)} came in a form Files can't read.");
            var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
            try
            {
                var buf = new byte[81920];
                IntPtr readPtr = Marshal.AllocCoTaskMem(sizeof(int));
                try
                {
                    while (true)
                    {
                        stream.Read(buf, buf.Length, readPtr);
                        int n = Marshal.ReadInt32(readPtr);
                        if (n <= 0) break;
                        file.Write(buf, 0, n);
                    }
                }
                finally { Marshal.FreeCoTaskMem(readPtr); }
            }
            finally { Marshal.ReleaseComObject(stream); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    /// <summary>Bytes of an HGLOBAL; <paramref name="size"/> trims the padding some programs leave (−1 = all).</summary>
    private static byte[] ReadHGlobal(IntPtr h, long size)
    {
        IntPtr p = GlobalLock(h);
        if (p == IntPtr.Zero) throw new IOException("The other program's data could not be read.");
        try
        {
            long n = (long)GlobalSize(h);
            if (size >= 0 && size < n) n = size;
            var b = new byte[n];
            Marshal.Copy(p, b, 0, (int)n);
            return b;
        }
        finally { GlobalUnlock(h); }
    }

    private static short Format(string name) => (short)System.Windows.DataFormats.GetDataFormat(name).Id;

    /// <summary>The drop's data object as COM sees it; WPF's DataObject passes per-index requests on to the source.</summary>
    public static ComDataObject? FromDrop(System.Windows.IDataObject data)
    {
        if (data is ComDataObject com) return com;
        Log.Info("Dropped data has no COM data object; virtual files skipped.");
        return null;
    }

    [DllImport("ole32.dll")] private static extern int OleGetClipboard(out ComDataObject data);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
}
