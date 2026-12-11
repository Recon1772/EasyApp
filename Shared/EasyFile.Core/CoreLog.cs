namespace EasyFile.Core;

/// <summary>
/// Core has no file logger of its own; the app plugs its logger in here so errors deep in the
/// engine still land in %LOCALAPPDATA%\EasyApp\logs\EasyFile.log.
/// </summary>
public static class CoreLog
{
    public static Action<string, Exception?>? ErrorSink { get; set; }
    public static Action<string>? InfoSink { get; set; }

    public static void Error(string context, Exception? ex = null)
    {
        try { ErrorSink?.Invoke(context, ex); } catch { }
    }

    public static void Info(string message)
    {
        try { InfoSink?.Invoke(message); } catch { }
    }
}

/// <summary>Turns exceptions into short messages a person can act on.</summary>
public static class ErrorText
{
    public static string Friendly(Exception ex, string? path = null)
    {
        string where = path != null ? $" ({Path.GetFileName(path.TrimEnd('\\'))})" : "";
        return ex switch
        {
            UnauthorizedAccessException => "Access denied" + where + ". You may need administrator rights, or the item is read-only.",
            FileNotFoundException => "The file no longer exists" + where + ".",
            DirectoryNotFoundException => "The folder no longer exists" + where + ".",
            PathTooLongException => "The path is too long" + where + ".",
            IOException io when IsSharingViolation(io) => "The file is in use by another program" + where + ". Close it and try again.",
            IOException io when IsDiskFull(io) => "There is not enough free space on the target drive.",
            IOException io when Known(io.HResult) => FromHResult(io.HResult, path),
            IOException io => io.Message,
            System.Runtime.InteropServices.COMException com => FromHResult(com.HResult, path),
            OperationCanceledException => "Cancelled.",
            _ => ex.Message,
        };
    }

    /// <summary>
    /// A readable message for an error code from Windows (file APIs and the shell's file operation engine), naming
    /// the item. Codes it doesn't know get Windows' own text plus the code.
    /// </summary>
    public static string FromHResult(int hr, string? path)
    {
        string name = path != null ? Path.GetFileName(path.TrimEnd('\\')) : "";
        if (name.Length == 0) name = path ?? "";
        string where = name.Length > 0 ? $" ({name})" : "";
        string? text = Describe(hr, where);
        if (text != null) return text;
        string windows = new System.ComponentModel.Win32Exception(hr).Message;
        return $"Windows could not finish this{where}: {windows} (code 0x{hr:X8}).";
    }

    private static bool Known(int hr) => Describe(hr, "") != null;

    private static string? Describe(int hr, string where)
    {
        // Win32 errors arrive as HRESULT_FROM_WIN32 (0x8007xxxx); the copy engine has its own 0x8027xxxx codes.
        int win32 = (hr & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000) ? hr & 0xFFFF : -1;
        return (uint)hr switch
        {
            0x80270000 or 0x80270001 => "Cancelled.",
            0x80270002 => "Administrator permission is needed" + where + ".",
            0x80270003 => "The source and the target are the same item" + where + ".",
            0x8027000D => "The file is too large for the target drive's file system" + where + " (FAT32 takes files up to 4 GB).",
            0x80270021 or 0x80270022 => "Access denied" + where + ". You may need administrator rights, or the item is read-only or protected.",
            0x80270023 or 0x80270024 => "The path is too long" + where + ". Shorten a folder or file name and try again.",
            0x80270027 or 0x80270028 => "The file is in use by another program" + where + ". Close it and try again.",
            0x80270033 => "The item is too large for the Recycle Bin" + where + ". Use Shift+Delete to delete it permanently.",
            0x80270034 => "The path is too long for the Recycle Bin" + where + ". Shorten it, or use Shift+Delete to delete it permanently.",
            0x80270035 => "This drive has no Recycle Bin" + where + ".",
            _ => win32 switch
            {
                2 => "The file no longer exists" + where + ".",
                3 => "The folder no longer exists" + where + ".",
                5 => "Access denied" + where + ". You may need administrator rights, or the item is read-only or protected.",
                19 => "The drive is write-protected" + where + ".",
                32 or 33 => "The file is in use by another program" + where + ". Close it and try again.",
                39 or 112 => "There is not enough free space on the target drive.",
                80 or 183 => "An item with this name already exists" + where + ".",
                123 => "The name is not valid" + where + ". Names can't contain \\ / : * ? \" < > |.",
                206 => "The path or name is too long" + where + ". Shorten a folder or file name and try again.",
                1223 => "Cancelled.",
                362 or 404 => "OneDrive (or your cloud sync app) is not running" + where + ". Start it and try again; online-only files need it.",
                388 => "This online-only file can't be downloaded: no network" + where + ". Go online, or make it available offline first.",
                386 => "Your cloud sync app needs you to sign in again" + where + ".",
                391 => "Your cloud sync app is using this file right now" + where + ". Wait for the sync to finish and try again.",
                392 => "This cloud file is pinned (always keep on this device)" + where + "; unpin it first.",
                393 or 398 => "The cloud download was cancelled" + where + ".",
                395 => "Your cloud sync app denied access to this file" + where + ".",
                381 => "The cloud drive is read-only" + where + ".",
                358 or 363 or 389 or 426 => "Your cloud sync app could not get this file" + where + ". Check that it is running and online, then try again.",
                _ => null,
            },
        };
    }

    public static bool IsSharingViolation(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code is 32 or 33; // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
    }

    public static bool IsDiskFull(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code is 112 or 39; // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
    }
}
