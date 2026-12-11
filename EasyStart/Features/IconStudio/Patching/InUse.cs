using System.IO;
using System.Runtime.InteropServices;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// Writes to a file another program has open (Explorer reading desktop.ini, an indexer, an editor) are tried again
/// for about a second before giving up with a message that names the file.
/// </summary>
public static class InUse
{
    public static int Attempts { get; set; } = 6;
    public static TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(200);

    public static void Retry(string path, Action write)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                write();
                return;
            }
            catch (Exception ex) when (IsInUse(ex))
            {
                if (attempt >= Attempts)
                    throw new IOException($"'{path}' is in use by another program. Close the program using it and try again.", ex);
                Thread.Sleep(Delay);
            }
        }
    }

    public static bool IsInUse(Exception ex)
    {
        // .url files are written with WritePrivateProfileString, which reports the Win32 error code.
        if (ex is System.ComponentModel.Win32Exception w32) return w32.NativeErrorCode is 32 or 33;
        if (ex is not (IOException or COMException)) return false;
        uint hr = unchecked((uint)ex.HResult);
        return hr is 0x80070020  // ERROR_SHARING_VIOLATION
                  or 0x80070021  // ERROR_LOCK_VIOLATION
                  or 0x80030020  // STG_E_SHAREVIOLATION (IPersistFile.Save of a .lnk)
                  or 0x80030021; // STG_E_LOCKVIOLATION
    }
}
