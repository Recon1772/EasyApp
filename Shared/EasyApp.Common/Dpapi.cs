using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace EasyApp.Common;

/// <summary>
/// Windows DPAPI, current-user scope: the bytes can be read back only by this Windows account on this PC (a roaming
/// or copied file is useless elsewhere). A program running as the same user can still decrypt them, so this keeps
/// files from being read or written as plain text; it is not a barrier against that user's own programs.
/// </summary>
public static class Dpapi
{
    /// <summary>Encrypts. Throws on failure.</summary>
    public static byte[] Protect(byte[] data, string purpose) => Run(data, purpose, protect: true);

    /// <summary>Decrypts. Throws on failure (wrong user, wrong purpose, damaged data).</summary>
    public static byte[] Unprotect(byte[] data, string purpose) => Run(data, purpose, protect: false);

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DATA_BLOB data, string? desc, ref DATA_BLOB entropy, IntPtr reserved, IntPtr prompt, int flags, out DATA_BLOB result);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB data, IntPtr desc, ref DATA_BLOB entropy, IntPtr reserved, IntPtr prompt, int flags, out DATA_BLOB result);

    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);

    private static DATA_BLOB Blob(byte[] bytes)
    {
        var b = new DATA_BLOB { cbData = bytes.Length, pbData = Marshal.AllocHGlobal(Math.Max(1, bytes.Length)) };
        Marshal.Copy(bytes, 0, b.pbData, bytes.Length);
        return b;
    }

    private static byte[] Run(byte[] input, string purpose, bool protect)
    {
        // The purpose is the "entropy": data written for one file can't be passed off as another's.
        var inBlob = Blob(input);
        var entropy = Blob(Encoding.UTF8.GetBytes("Nothing:" + purpose));
        try
        {
            const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
            bool ok = protect
                ? CryptProtectData(ref inBlob, "Nothing " + purpose, ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob);
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally { LocalFree(outBlob.pbData); }
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.pbData);
            Marshal.FreeHGlobal(entropy.pbData);
        }
    }
}
