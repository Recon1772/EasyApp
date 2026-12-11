using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.Interop;

/// <summary>
/// The real Windows context menu (what Explorer shows under "Show more options"), so nothing
/// from Explorer or installed shell extensions is lost. Hosted with IContextMenu / 2 / 3.
/// </summary>
public static class ShellContextMenu
{
    private const uint CMF_NORMAL = 0x0, CMF_EXPLORE = 0x4, CMF_CANRENAME = 0x10, CMF_EXTENDEDVERBS = 0x100;
    private const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_SHIFT_DOWN = 0x10000000, CMIC_MASK_CONTROL_DOWN = 0x40000000;
    private const uint GCS_VERBW = 4;
    private const int FirstId = 1, LastId = 0x7FFF;

    private static IContextMenu2? _cm2;
    private static IContextMenu3? _cm3;

    /// <summary>Menu for items at the cursor (from one folder or several, e.g. search results). Returns true if a command ran.</summary>
    /// <summary>
    /// EasyFile's own entries for the top of the Windows menu: <see cref="Top"/> as they are, <see cref="More"/> under one
    /// sub-menu. WPF MenuItems (from ContextMenus); picking one raises its Click. Separators are kept.
    /// </summary>
    public sealed record OwnItems(IReadOnlyList<object> Top, IReadOnlyList<object> More, string MoreTitle);

    /// <summary>
    /// Windows verbs that Files does itself, so they get Files' undo, conflict questions and progress; null for the rest.
    /// </summary>
    internal static string? FilesCommandFor(string verb) => verb switch
    {
        "delete" => "file.delete",
        "rename" => "file.rename",
        "cut" => "edit.cut",
        "copy" => "edit.copy",
        "paste" => "edit.paste",
        "windows.modernshare" => "file.share", // Windows' own Share command fails from our window
        _ => null,
    };

    public static bool ShowForItems(Window owner, IReadOnlyList<string> paths, Point screen, bool extended,
        OwnItems? own = null, Action<string>? runFilesCommand = null)
    {
        if (paths.Count == 0) return false;
        var pidls = new List<IntPtr>();
        IntPtr cmPtr = IntPtr.Zero;
        try
        {
            foreach (var p in paths)
            {
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) == 0) pidls.Add(pidl);
                else
                {
                    // Never let a verb act on only part of the selection.
                    Views.Dialogs.Info(owner, "SHOW MORE OPTIONS", $"\"{p}\" could not be read, so the Windows menu was not opened.", error: true);
                    return false;
                }
            }
            cmPtr = CreateItemsMenu(owner, paths, pidls);
            if (cmPtr == IntPtr.Zero)
            {
                Views.Dialogs.Info(owner, "SHOW MORE OPTIONS", "Windows could not make one menu for these items. Select items from one folder and try again.", error: true);
                return false;
            }
            return Run(owner, cmPtr, screen, extended, paths, Path.GetDirectoryName(paths[0]) ?? "", own, runFilesCommand);
        }
        catch (Exception ex)
        {
            Log.Error("Shell context menu failed", ex);
            return false;
        }
        finally
        {
            if (cmPtr != IntPtr.Zero) Marshal.Release(cmPtr);
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        }
    }

    /// <summary>
    /// IContextMenu for the items (pidls in the same order as paths), or zero. One folder: asked from that folder, as Explorer
    /// does. Several folders: asked from the desktop folder with full pidls, which gives one menu acting on all of them.
    /// </summary>
    internal static IntPtr CreateItemsMenu(Window? owner, IReadOnlyList<string> paths, IReadOnlyList<IntPtr> pidls)
    {
        string parentDir = Path.GetDirectoryName(paths[0].TrimEnd('\\')) ?? "";
        bool oneFolder = paths.All(p => string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')) ?? "", parentDir, StringComparison.OrdinalIgnoreCase));
        IntPtr folderPtr = IntPtr.Zero;
        IShellFolder? folder = null;
        try
        {
            Guid iidFolder = typeof(IShellFolder).GUID;
            IntPtr[] children;
            if (oneFolder)
            {
                if (SHBindToParent(pidls[0], ref iidFolder, out folderPtr, out _) != 0) return IntPtr.Zero;
                children = pidls.Select(ILFindLastID).ToArray();
            }
            else
            {
                if (SHGetDesktopFolder(out folderPtr) != 0) return IntPtr.Zero;
                children = pidls.ToArray();
            }
            folder = (IShellFolder)Marshal.GetObjectForIUnknown(folderPtr);
            Guid iidCm = typeof(IContextMenu).GUID;
            IntPtr hwnd = owner != null ? Hwnd(owner) : IntPtr.Zero;
            return folder.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iidCm, IntPtr.Zero, out var cmPtr) == 0 ? cmPtr : IntPtr.Zero;
        }
        finally
        {
            if (folder != null) Marshal.ReleaseComObject(folder);
            if (folderPtr != IntPtr.Zero) Marshal.Release(folderPtr);
        }
    }

    /// <summary>Menu for the empty background of a folder (New, Paste, View…).</summary>
    public static bool ShowForFolderBackground(Window owner, string folder, Point screen, bool extended,
        OwnItems? own = null, Action<string>? runFilesCommand = null)
    {
        IntPtr pidl = IntPtr.Zero, parentPtr = IntPtr.Zero, folderPtr = IntPtr.Zero, cmPtr = IntPtr.Zero;
        IShellFolder? parent = null, shellFolder = null;
        try
        {
            if (SHParseDisplayName(folder, IntPtr.Zero, out pidl, 0, out _) != 0) return false;
            Guid iidFolder = typeof(IShellFolder).GUID;
            if (SHBindToParent(pidl, ref iidFolder, out parentPtr, out var child) != 0) return false;
            parent = (IShellFolder)Marshal.GetObjectForIUnknown(parentPtr);
            if (parent.BindToObject(child, IntPtr.Zero, ref iidFolder, out folderPtr) != 0) return false;
            shellFolder = (IShellFolder)Marshal.GetObjectForIUnknown(folderPtr);
            Guid iidCm = typeof(IContextMenu).GUID;
            if (shellFolder.CreateViewObject(Hwnd(owner), ref iidCm, out cmPtr) != 0) return false;
            return Run(owner, cmPtr, screen, extended, Array.Empty<string>(), folder, own, runFilesCommand);
        }
        catch (Exception ex)
        {
            Log.Error("Shell background menu failed", ex);
            return false;
        }
        finally
        {
            // Release the wrappers now so shell extensions unload without waiting for the GC.
            if (shellFolder != null) Marshal.ReleaseComObject(shellFolder);
            if (parent != null) Marshal.ReleaseComObject(parent);
            if (cmPtr != IntPtr.Zero) Marshal.Release(cmPtr);
            if (folderPtr != IntPtr.Zero) Marshal.Release(folderPtr);
            if (parentPtr != IntPtr.Zero) Marshal.Release(parentPtr);
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static IntPtr Hwnd(Window w) => new WindowInteropHelper(w).Handle;

    private static bool Run(Window owner, IntPtr cmPtr, Point screen, bool extended, IReadOnlyList<string> paths, string directory,
        OwnItems? own, Action<string>? runFilesCommand)
    {
        var cm = (IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
        _cm2 = cm as IContextMenu2;
        _cm3 = cm as IContextMenu3;
        IntPtr menu = NativeMethods.CreatePopupMenu();
        var source = HwndSource.FromHwnd(Hwnd(owner));
        source?.AddHook(Hook);
        try
        {
            uint flags = CMF_NORMAL | CMF_EXPLORE | CMF_CANRENAME | (extended ? CMF_EXTENDEDVERBS : 0);
            if (cm.QueryContextMenu(menu, 0, FirstId, LastId, flags) < 0) return false;
            var ownIds = new List<System.Windows.Controls.MenuItem>();
            if (own != null) InsertOwn(menu, own, ownIds);
            int cmd = NativeMethods.TrackPopupMenuEx(menu, NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON, (int)screen.X, (int)screen.Y, Hwnd(owner), IntPtr.Zero);
            if (cmd <= 0) return false;
            // Files' own entries and verbs run after the menu and the shell objects are gone (they may open dialogs).
            if (cmd >= OwnFirstId)
            {
                if (cmd - OwnFirstId < ownIds.Count)
                {
                    var mi = ownIds[cmd - OwnFirstId];
                    owner.Dispatcher.BeginInvoke(() => mi.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, mi)));
                }
                return false;
            }

            string verb = Verb(cm, (uint)(cmd - FirstId));
            if (runFilesCommand != null && FilesCommandFor(verb) is { } filesCommand)
            {
                owner.Dispatcher.BeginInvoke(() => runFilesCommand(filesCommand));
                return false;
            }
            // Hard rule: executables and scripts never start without the confirmation showing the full path.
            if (verb is "open" or "runas" or "runasuser" && paths.Count == 1 && FileTypes.IsExecutableOrScript(paths[0]) && File.Exists(paths[0]))
            {
                var r = ShellService.ConfirmRun(owner, paths[0]);
                if (r == "edit") FilesHost.OpenEditor(paths[0]);
                return r != null;
            }
            // Same rule for a multi-selection: one confirmation listing every program or script before the shell runs them.
            if (verb is "open" or "runas" or "runasuser" && paths.Count > 1)
            {
                var runnable = paths.Where(p => FileTypes.IsExecutableOrScript(p) && File.Exists(p)).ToList();
                if (runnable.Count > 0 && !Views.Dialogs.Confirm(owner, "RUN THESE?",
                        $"{runnable.Count} of the selected files run code on your PC. Only continue if you trust where they came from.",
                        $"Run {paths.Count} items", destructive: true, detail: string.Join("\n", runnable)))
                    return false;
            }

            var info = new CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE,
                hwnd = Hwnd(owner),
                lpVerb = (IntPtr)(cmd - FirstId),
                lpVerbW = (IntPtr)(cmd - FirstId),
                lpDirectory = directory,
                lpDirectoryW = directory,
                nShow = 1,
                ptInvoke = new NativeMethods.POINT { X = (int)screen.X, Y = (int)screen.Y },
            };
            int hr = cm.InvokeCommand(ref info);
            if (hr < 0) Log.Warn($"Shell verb '{verb}' failed: 0x{hr:X8}");
            return hr >= 0;
        }
        finally
        {
            source?.RemoveHook(Hook);
            NativeMethods.DestroyMenu(menu);
            _cm2 = null;
            _cm3 = null;
            Marshal.ReleaseComObject(cm); // _cm2/_cm3 were the same wrapper
        }
    }

    // ---- EasyFile's own entries ------------------------------------------------------------

    private const int OwnFirstId = 0x8000; // above the shell's range (FirstId..LastId)
    private const uint MF_BYPOSITION = 0x400, MF_STRING = 0x0, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;

    /// <summary>Puts Files' entries at the top of the shell's menu, then a separator.</summary>
    private static void InsertOwn(IntPtr menu, OwnItems own, List<System.Windows.Controls.MenuItem> ids)
    {
        uint pos = 0;
        foreach (var o in own.Top) pos = InsertOne(menu, pos, o, ids);
        if (own.More.Count > 0)
        {
            IntPtr sub = NativeMethods.CreatePopupMenu();
            uint p = 0;
            foreach (var o in own.More) p = InsertOne(sub, p, o, ids);
            InsertMenu(menu, pos++, MF_BYPOSITION | MF_STRING | MF_POPUP, sub, MenuText(own.MoreTitle, ""));
        }
        if (pos > 0) InsertMenu(menu, pos, MF_BYPOSITION | MF_SEPARATOR, IntPtr.Zero, null);
    }

    private static uint InsertOne(IntPtr menu, uint pos, object o, List<System.Windows.Controls.MenuItem> ids)
    {
        if (o is System.Windows.Controls.Separator)
        {
            if (pos > 0) InsertMenu(menu, pos++, MF_BYPOSITION | MF_SEPARATOR, IntPtr.Zero, null);
            return pos;
        }
        if (o is not System.Windows.Controls.MenuItem mi) return pos;
        uint flags = MF_BYPOSITION | MF_STRING | (mi.IsEnabled ? 0 : MF_GRAYED) | (mi.IsChecked ? MF_CHECKED : 0);
        string text = MenuText(mi.Header as string ?? mi.Header?.ToString() ?? "", mi.InputGestureText);
        if (mi.Items.Count > 0)
        {
            IntPtr sub = NativeMethods.CreatePopupMenu();
            uint p = 0;
            foreach (var child in mi.Items) p = InsertOne(sub, p, child, ids);
            InsertMenu(menu, pos, flags | MF_POPUP, sub, text);
        }
        else
        {
            ids.Add(mi);
            InsertMenu(menu, pos, flags, (IntPtr)(OwnFirstId + ids.Count - 1), text);
        }
        return pos + 1;
    }

    /// <summary>"&amp;" shows as an underline in Win32 menus, so it is doubled; the shortcut goes after a tab.</summary>
    internal static string MenuText(string header, string? gesture) =>
        header.Replace("&", "&&") + (string.IsNullOrEmpty(gesture) ? "" : "\t" + gesture);

    [DllImport("user32.dll", EntryPoint = "InsertMenuW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InsertMenu(IntPtr menu, uint position, uint flags, IntPtr idOrSubMenu, string? text);

    private static string Verb(IContextMenu cm, uint id)
    {
        IntPtr buf = Marshal.AllocHGlobal(512);
        try
        {
            if (cm.GetCommandString((UIntPtr)id, GCS_VERBW, IntPtr.Zero, buf, 256) >= 0)
                return (Marshal.PtrToStringUni(buf) ?? "").ToLowerInvariant();
        }
        catch { }
        finally { Marshal.FreeHGlobal(buf); }
        return "";
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_INITMENUPOPUP = 0x117, WM_DRAWITEM = 0x2B, WM_MEASUREITEM = 0x2C, WM_MENUCHAR = 0x120;
        if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)
        {
            try
            {
                if (_cm3 != null && _cm3.HandleMenuMsg2((uint)msg, wParam, lParam, out var result) == 0) { handled = true; return result; }
                if (_cm2 != null && _cm2.HandleMenuMsg((uint)msg, wParam, lParam) == 0) { handled = true; return IntPtr.Zero; }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    // ---- Send to ---------------------------------------------------------------------------

    /// <summary>The entries of the user's Send To folder (shortcuts, Compressed folder, Desktop, Mail…), sorted by name.</summary>
    public static IReadOnlyList<(string Name, string Path)> SendToTargets()
    {
        try
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
            if (!Directory.Exists(dir)) return Array.Empty<(string, string)>();
            return new DirectoryInfo(dir).EnumerateFileSystemInfos()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .Select(f => (Name: f is DirectoryInfo ? f.Name : Path.GetFileNameWithoutExtension(f.Name), Path: f.FullName))
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex) { Log.Error("Reading the Send To folder", ex); return Array.Empty<(string, string)>(); }
    }

    /// <summary>
    /// "Send to": drops the items (from one folder or several) on a Send To entry, the way Explorer does it, so every kind of
    /// entry works (zip, desktop shortcut, mail, a program or folder shortcut). Returns false if the entry refused them.
    /// </summary>
    public static bool SendTo(Window owner, string target, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return false;
        var pidls = new List<IntPtr>();
        IntPtr dataPtr = IntPtr.Zero, targetPidl = IntPtr.Zero, targetParentPtr = IntPtr.Zero, dropPtr = IntPtr.Zero;
        var wrappers = new List<object>();
        try
        {
            foreach (var p in paths)
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) == 0) pidls.Add(pidl);
            if (pidls.Count == 0) return false;
            Guid iidFolder = typeof(IShellFolder).GUID;
            dataPtr = CreateDataObject(Hwnd(owner), pidls);
            if (dataPtr == IntPtr.Zero) return false;

            if (SHParseDisplayName(target, IntPtr.Zero, out targetPidl, 0, out _) != 0) return false;
            if (SHBindToParent(targetPidl, ref iidFolder, out targetParentPtr, out var targetChild) != 0) return false;
            var targetParent = (IShellFolder)Marshal.GetObjectForIUnknown(targetParentPtr);
            wrappers.Add(targetParent);
            Guid iidDrop = typeof(IDropTarget).GUID;
            if (targetParent.GetUIObjectOf(Hwnd(owner), 1, new[] { targetChild }, ref iidDrop, IntPtr.Zero, out dropPtr) != 0) return false;
            var drop = (IDropTarget)Marshal.GetObjectForIUnknown(dropPtr);
            wrappers.Add(drop);

            const uint MK_LBUTTON = 1, DROPEFFECT_ALL = 1 | 2 | 4;
            var pt = new POINTL();
            uint effect = DROPEFFECT_ALL;
            if (drop.DragEnter(dataPtr, MK_LBUTTON, pt, ref effect) != 0 || effect == 0) { drop.DragLeave(); return false; }
            effect &= DROPEFFECT_ALL;
            return drop.Drop(dataPtr, MK_LBUTTON, pt, ref effect) == 0;
        }
        catch (Exception ex)
        {
            Log.Error("Send to " + target, ex);
            return false;
        }
        finally
        {
            foreach (var w in wrappers) Marshal.ReleaseComObject(w);
            foreach (var ptr in new[] { dropPtr, targetParentPtr, dataPtr }) if (ptr != IntPtr.Zero) Marshal.Release(ptr);
            if (targetPidl != IntPtr.Zero) Marshal.FreeCoTaskMem(targetPidl);
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        }
    }

    /// <summary>
    /// The shell's own data object for the items (what Explorer puts on a drag or the clipboard: file list, shell ID list,
    /// drag picture support), or zero. Items from several folders (search results) get one object for all, as Explorer's
    /// search does it. The caller releases it.
    /// </summary>
    private static IntPtr CreateDataObject(IntPtr hwnd, IReadOnlyList<IntPtr> pidls)
    {
        IntPtr parentPtr = IntPtr.Zero, arrayPtr = IntPtr.Zero, dataPtr = IntPtr.Zero;
        object? wrapper = null;
        try
        {
            Guid iidFolder = typeof(IShellFolder).GUID;
            Guid iidData = new("0000010e-0000-0000-C000-000000000046"); // IDataObject
            if (SHBindToParent(pidls[0], ref iidFolder, out parentPtr, out _) != 0) return IntPtr.Zero;
            var parent = (IShellFolder)Marshal.GetObjectForIUnknown(parentPtr);
            wrapper = parent;
            var children = pidls.Select(ILFindLastID).ToArray();
            // One folder: the children must all be in that same parent (compared as full pidls, not by name).
            bool oneFolder = pidls.All(p => ParentEquals(p, pidls[0]));
            if (oneFolder)
                return parent.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iidData, IntPtr.Zero, out dataPtr) == 0 ? dataPtr : IntPtr.Zero;
            Marshal.ReleaseComObject(parent);
            wrapper = null;
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out arrayPtr) != 0) return IntPtr.Zero;
            var array = (IShellItemArray)Marshal.GetObjectForIUnknown(arrayPtr);
            wrapper = array;
            Guid bhidData = new("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4"); // BHID_DataObject
            return array.BindToHandler(IntPtr.Zero, ref bhidData, ref iidData, out dataPtr) == 0 ? dataPtr : IntPtr.Zero;
        }
        finally
        {
            if (wrapper != null) Marshal.ReleaseComObject(wrapper);
            if (arrayPtr != IntPtr.Zero) Marshal.Release(arrayPtr);
            if (parentPtr != IntPtr.Zero) Marshal.Release(parentPtr);
        }
    }

    private static bool ParentEquals(IntPtr a, IntPtr b)
    {
        IntPtr pa = ILClone(a), pb = ILClone(b);
        try { ILRemoveLastID(pa); ILRemoveLastID(pb); return ILIsEqual(pa, pb); }
        finally { ILFree(pa); ILFree(pb); }
    }

    // ---- drag out ---------------------------------------------------------------------------

    /// <summary>
    /// Drags the items out the way Explorer does (drag picture, every format other programs look for). Returns the effect
    /// the target chose, or null if the shell could not make a data object (the caller then uses a plain WPF drag).
    /// </summary>
    public static DragDropEffects? DoDragDrop(Window owner, IReadOnlyList<string> paths, DragDropEffects allowed)
    {
        if (paths.Count == 0) return null;
        var pidls = new List<IntPtr>();
        IntPtr dataPtr = IntPtr.Zero;
        try
        {
            foreach (var p in paths)
            {
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
                pidls.Add(pidl);
            }
            dataPtr = CreateDataObject(Hwnd(owner), pidls);
            if (dataPtr == IntPtr.Zero) return null;
            int hr = SHDoDragDrop(Hwnd(owner), dataPtr, IntPtr.Zero, (uint)allowed, out uint effect);
            if (hr < 0) Log.Warn($"Drag out failed: 0x{hr:X8}");
            return hr < 0 ? DragDropEffects.None : (DragDropEffects)effect;
        }
        finally
        {
            if (dataPtr != IntPtr.Zero) Marshal.Release(dataPtr);
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHDoDragDrop(IntPtr hwnd, IntPtr dataObject, IntPtr dropSource, uint okEffects, out uint effect);
    [DllImport("shell32.dll")] private static extern IntPtr ILClone(IntPtr pidl);
    [DllImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ILRemoveLastID(IntPtr pidl);
    [DllImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ILIsEqual(IntPtr a, IntPtr b);
    [DllImport("shell32.dll")] private static extern void ILFree(IntPtr pidl);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTL { public int X, Y; }

    /// <summary>Only the first method is used; the rest of the interface is never called.</summary>
    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr bindCtx, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    }

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, out IntPtr array);

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(IntPtr dataObject, uint keyState, POINTL pt, ref uint effect);
        [PreserveSig] int DragOver(uint keyState, POINTL pt, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IntPtr dataObject, uint keyState, POINTL pt, ref uint effect);
    }

    // ---- COM -------------------------------------------------------------------------------
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHGetDesktopFolder(out IntPtr folder);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr pidl);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
        public IntPtr lpVerbW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpTitleW;
        public NativeMethods.POINT ptInvoke;
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, ref uint eaten, out IntPtr pidl, ref uint attrs);
        [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
        [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr reserved, out IntPtr ppv);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint flags, IntPtr reserved, IntPtr name, int cch);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint flags, IntPtr reserved, IntPtr name, int cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint flags, IntPtr reserved, IntPtr name, int cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }
}
