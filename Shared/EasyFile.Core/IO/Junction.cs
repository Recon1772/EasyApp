using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EasyFile.Core.IO;

/// <summary>
/// Creates a directory junction (mount point) with FSCTL_SET_REPARSE_POINT, like <c>mklink /J</c> but without
/// building a cmd command line (where <c>%name%</c> in a path would expand). No admin rights needed.
/// </summary>
public static class Junction
{
    public static void Create(string link, string target)
    {
        target = Path.GetFullPath(target);
        if (target.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("A junction can only point to a folder on a local drive.");
        if (!Directory.Exists(target)) throw new DirectoryNotFoundException($"The folder \"{target}\" does not exist.");
        if (Directory.Exists(link) || File.Exists(link)) throw new IOException($"\"{link}\" already exists.");

        Directory.CreateDirectory(link);
        try
        {
            using var handle = CreateFile(link, GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            byte[] buffer = MountPointBuffer(target);
            if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            Directory.Delete(link); // the empty folder made above, never anything else
            throw;
        }
    }

    /// <summary>REPARSE_DATA_BUFFER for IO_REPARSE_TAG_MOUNT_POINT: "\??\C:\target" as the substitute name, the path as the print name.</summary>
    internal static byte[] MountPointBuffer(string target)
    {
        byte[] sub = Encoding.Unicode.GetBytes(@"\??\" + target.TrimEnd('\\') + (target.Length <= 3 ? "\\" : ""));
        byte[] print = Encoding.Unicode.GetBytes(target);
        // PathBuffer: substitute name + NUL, then print name + NUL.
        int pathBytes = sub.Length + 2 + print.Length + 2;
        int dataLength = 8 + pathBytes; // four USHORT offsets/lengths, then the path buffer
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(IO_REPARSE_TAG_MOUNT_POINT);
        w.Write((ushort)dataLength);
        w.Write((ushort)0); // reserved
        w.Write((ushort)0); // SubstituteNameOffset
        w.Write((ushort)sub.Length);
        w.Write((ushort)(sub.Length + 2)); // PrintNameOffset
        w.Write((ushort)print.Length);
        w.Write(sub); w.Write((ushort)0);
        w.Write(print); w.Write((ushort)0);
        return ms.ToArray();
    }

    private const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
    private const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, int inSize, IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);
}
