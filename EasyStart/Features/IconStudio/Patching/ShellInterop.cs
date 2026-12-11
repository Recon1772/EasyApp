using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EasyStart.IconStudio.Patching;

public static class ShellInterop
{
    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNE_UPDATEDIR = 0x00001000;
    private const uint SHCNE_UPDATEITEM = 0x00002000;
    private const uint SHCNF_IDLIST = 0x0000;
    private const uint SHCNF_PATHW = 0x0005;
    private const uint SHCNF_FLUSH = 0x1000;

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFO psfi,
        uint cbSizeFileInfo,
        uint uFlags);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    private static extern void SHChangeNotifyPath(
        uint wEventId,
        uint uFlags,
        [MarshalAs(UnmanagedType.LPWStr)] string? dwItem1,
        IntPtr dwItem2);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(
        string lpszFile,
        int nIconIndex,
        out IntPtr phiconLarge,
        out IntPtr phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint Msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", EntryPoint = "#62", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int PickIconDlg(IntPtr hwnd, StringBuilder pszIconPath, int cchIconPath, ref int piIconIndex);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPrivateProfileString(string section, string key, string? defaultValue, StringBuilder result, int size, string filePath);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WritePrivateProfileString(string section, string key, string? value, string filePath);

    /// <summary>True if any drive's Recycle Bin has items (so Windows shows the "full" icon).</summary>
    public static bool IsRecycleBinFull()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 && info.i64NumItems > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Shows Windows' own "Change Icon" picker. Returns false if cancelled.</summary>
    public static bool ShowPickIconDialog(IntPtr owner, ref string path, ref int index)
    {
        var sb = new StringBuilder(path, 1024);
        int idx = index;
        if (PickIconDlg(owner, sb, sb.Capacity, ref idx) == 0) return false;
        path = Environment.ExpandEnvironmentVariables(sb.ToString());
        index = idx;
        return true;
    }

    // ---- Internet shortcuts (.url): plain INI files with IconFile / IconIndex ----
    private const string UrlSection = "InternetShortcut";

    public static ShortcutInfo ReadUrlShortcut(string urlPath)
    {
        string url = ReadIni(urlPath, "URL");
        string iconFile = ReadIni(urlPath, "IconFile");
        int.TryParse(ReadIni(urlPath, "IconIndex"), out int iconIndex);
        return new ShortcutInfo(url, iconFile, iconIndex);
    }

    /// <summary>Sets the .url icon. An empty iconPath removes the IconFile/IconIndex keys.</summary>
    public static void SetUrlShortcutIcon(string urlPath, string iconPath, int iconIndex)
    {
        bool empty = string.IsNullOrEmpty(iconPath);
        if (!WritePrivateProfileString(UrlSection, "IconFile", empty ? null : iconPath, urlPath) ||
            !WritePrivateProfileString(UrlSection, "IconIndex", empty ? null : iconIndex.ToString(), urlPath))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static string ReadIni(string path, string key)
    {
        var sb = new StringBuilder(2048);
        GetPrivateProfileString(UrlSection, key, "", sb, sb.Capacity, path);
        return sb.ToString();
    }

    public static void NotifyDirectoryUpdated(string folderPath)
    {
        try
        {
            SHChangeNotifyPath(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSH, folderPath, IntPtr.Zero);
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    public static void NotifyItemUpdated(string itemPath)
    {
        try
        {
            SHChangeNotifyPath(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, itemPath, IntPtr.Zero);
        }
        catch { }
    }

    public static void NotifyShellAssociationsChanged()
    {
        try
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST | SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
            SendMessageTimeout(new IntPtr(0xffff), 0x001A, UIntPtr.Zero, "ShellState", 0x0002, 500, out _);
        }
        catch { }
    }

    public static ImageSource? ExtractIconFromPath(string path, bool isDirectory = false, bool useAttributes = false)
    {
        try
        {
            var shinfo = new SHFILEINFO();
            uint flags = SHGFI_ICON | SHGFI_LARGEICON;
            if (useAttributes) flags |= SHGFI_USEFILEATTRIBUTES;
            uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;

            IntPtr res = SHGetFileInfo(path, attrs, ref shinfo, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (res == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero) return null;

            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    shinfo.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DestroyIcon(shinfo.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? ExtractIconFromResourceString(string? resourceLocation)
    {
        if (string.IsNullOrWhiteSpace(resourceLocation)) return null;
        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(resourceLocation.Trim());
            string file = expanded;
            int index = 0;

            int commaIdx = expanded.LastIndexOf(',');
            if (commaIdx > 0 && int.TryParse(expanded[(commaIdx + 1)..].Trim(), out int parsedIdx))
            {
                file = expanded[..commaIdx].Trim().Trim('"');
                index = parsedIdx;
            }
            else
            {
                file = file.Trim('"');
            }

            if (string.IsNullOrWhiteSpace(file)) return null;
            if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(file))
            {
                return ExtractIconFromPath(file);
            }

            int count = ExtractIconEx(file, index, out IntPtr hLarge, out IntPtr hSmall, 1);
            if (count > 0 && hLarge != IntPtr.Zero)
            {
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(hLarge, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                finally
                {
                    if (hLarge != IntPtr.Zero) DestroyIcon(hLarge);
                    if (hSmall != IntPtr.Zero) DestroyIcon(hSmall);
                }
            }
            else
            {
                if (hLarge != IntPtr.Zero) DestroyIcon(hLarge);
                if (hSmall != IntPtr.Zero) DestroyIcon(hSmall);
            }
        }
        catch { }
        return null;
    }

    public sealed record ShortcutInfo(string TargetPath, string IconPath, int IconIndex);

    public static ShortcutInfo ReadShortcut(string lnkPath)
    {
        var link = (IShellLinkW)new ShellLink();
        var persist = (IPersistFile)link;
        persist.Load(lnkPath, 0); // STGM_READ

        var targetSb = new StringBuilder(1024);
        link.GetPath(targetSb, targetSb.Capacity, IntPtr.Zero, 0);

        var iconSb = new StringBuilder(1024);
        link.GetIconLocation(iconSb, iconSb.Capacity, out int iconIndex);

        Marshal.FinalReleaseComObject(persist);
        return new ShortcutInfo(targetSb.ToString(), iconSb.ToString(), iconIndex);
    }

    public static void SetShortcutIcon(string lnkPath, string iconPath, int iconIndex)
    {
        var link = (IShellLinkW)new ShellLink();
        var persist = (IPersistFile)link;
        try
        {
            persist.Load(lnkPath, 2); // STGM_READWRITE
            link.SetIconLocation(iconPath, iconIndex);
            persist.Save(lnkPath, true);
        }
        finally
        {
            // Released at once, also when the file is in use, so a retry doesn't stack open handles.
            Marshal.FinalReleaseComObject(persist);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
