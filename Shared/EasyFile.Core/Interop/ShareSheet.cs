using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT;

namespace EasyFile.Interop;

/// <summary>
/// The Windows share sheet for files, asked for directly. (Windows' own "Share" menu command refuses to run from our
/// window: it fails with "invalid window handle".)
/// </summary>
public static class ShareSheet
{
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow(IntPtr appWindow, [In] ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    private static readonly Guid DataTransferManagerIid = new("a5caee9b-8708-49d1-8d36-67d25a8da00c");

    private const long MaxCopyBytes = 500L * 1024 * 1024;

    /// <summary>
    /// The file for the share sheet. Windows sometimes refuses a file where it lies ("Access is denied",
    /// UNABLE_TO_MASK_PATH), so then a copy in the temp folder is shared instead (files up to 500 MB).
    /// </summary>
    private static StorageFile GetFile(string path)
    {
        try { return StorageFile.GetFileFromPathAsync(path).AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            if (new FileInfo(path).Length > MaxCopyBytes) throw new IOException("Windows can't read this file in place and it is too big to copy (over 500 MB).", ex);
            string dir = Path.Combine(Path.GetTempPath(), "EasyFile-share", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string copy = Path.Combine(dir, Path.GetFileName(path));
            File.Copy(path, copy);
            return StorageFile.GetFileFromPathAsync(copy).AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Opens the sheet for these files. Throws if Windows can't (the caller shows the message).</summary>
    public static void Show(Window owner, IReadOnlyList<string> paths)
    {
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "EasyFile-share"), true); } // copies of earlier shares
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { EasyFile.Services.Log.Info("Share: old copies not removed: " + ex.Message); }
        IntPtr hwnd = new WindowInteropHelper(owner).Handle;
        var interop = DataTransferManager.As<IDataTransferManagerInterop>();
        var iid = DataTransferManagerIid;
        var manager = MarshalInterface<DataTransferManager>.FromAbi(interop.GetForWindow(hwnd, ref iid));
        void OnRequested(DataTransferManager _, DataRequestedEventArgs args)
        {
            manager.DataRequested -= OnRequested;
            var deferral = args.Request.GetDeferral();
            try
            {
                var files = paths.Select(GetFile).ToList();
                args.Request.Data.Properties.Title = files.Count == 1 ? files[0].Name : $"{files.Count} files";
                args.Request.Data.SetStorageItems(files);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
            {
                args.Request.FailWithDisplayText("Could not share these files: " + ex.Message);
            }
            finally { deferral.Complete(); }
        }
        manager.DataRequested += OnRequested;
        try { interop.ShowShareUIForWindow(hwnd); }
        catch { manager.DataRequested -= OnRequested; throw; }
    }
}
