using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace EasyFile.Core.IO;

/// <summary>
/// "Is this the same file?" by real identity (volume + file ID), not path text, so a UNC path,
/// a mapped or subst drive and a junction that all lead to one file are recognised as one.
/// Touches the file system (and the network for UNC paths): call it off the UI thread.
/// </summary>
public static class FileIdentity
{
    /// <summary>True only when both paths open and report the same volume and file ID. Missing or unreadable → false.</summary>
    public static bool SameFile(string a, string b)
    {
        // Prefer the 128-bit ID (ReFS needs it); if either side can't give it, compare the older 64-bit index on both.
        var ia = Get(a, extended: true);
        var ib = ia == null ? null : Get(b, extended: true);
        if (ia == null || ib == null)
        {
            ia = Get(a, extended: false);
            ib = ia == null ? null : Get(b, extended: false);
        }
        return ia != null && ib != null && ia.Value.Equals(ib.Value);
    }

    /// <summary>A key that is equal for two paths SameFile calls one file (volume + file ID); null when it can't be read.</summary>
    public static string? Key(string path) =>
        (Get(path, extended: true) ?? Get(path, extended: false)) is { } k ? $"{k.Volume:X}:{k.High:X}:{k.Low:X}" : null;

    /// <summary>The serial number of the volume holding <paramref name="path"/>, as "1A2B-3C4D"; null when it can't be read.</summary>
    public static string? VolumeId(string path)
    {
        try
        {
            using var h = CreateFileW(PathParser.ToLongPath(Path.GetFullPath(path)), FILE_READ_ATTRIBUTES,
                FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid || !GetFileInformationByHandle(h, out BY_HANDLE_FILE_INFORMATION bi)) return null;
            string hex = bi.VolumeSerialNumber.ToString("X8");
            return hex[..4] + "-" + hex[4..];
        }
        catch (Exception) { return null; }
    }

    private static (ulong Volume, ulong High, ulong Low)? Get(string path, bool extended)
    {
        try
        {
            using var h = CreateFileW(PathParser.ToLongPath(Path.GetFullPath(path)), FILE_READ_ATTRIBUTES,
                FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) return null;
            if (extended)
            {
                if (!GetFileInformationByHandleEx(h, FileIdInfo, out FILE_ID_INFO info, (uint)Marshal.SizeOf<FILE_ID_INFO>())) return null;
                if (info.IdHigh == 0 && info.IdLow == 0) return null; // some file systems report no ID at all
                return (info.VolumeSerialNumber, info.IdHigh, info.IdLow);
            }
            if (!GetFileInformationByHandle(h, out BY_HANDLE_FILE_INFORMATION bi)) return null;
            ulong index = ((ulong)bi.FileIndexHigh << 32) | bi.FileIndexLow;
            if (index == 0) return null;
            return (bi.VolumeSerialNumber, 0, index);
        }
        catch (Exception) { return null; }
    }

    private const uint FILE_READ_ATTRIBUTES = 0x80, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const int FileIdInfo = 18;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO { public ulong VolumeSerialNumber; public ulong IdLow; public ulong IdHigh; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, out FILE_ID_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);
}

/// <summary>Outcome of <see cref="SafeReplace.Commit"/>. RecycledUtc is set when the old item went to the Recycle Bin (for undo).</summary>
public sealed record ReplaceResult(DateTime? RecycledUtc, string? Warning);

/// <summary>
/// Replace an item without ever losing the old one: write the new item under <see cref="NewTempPath"/>,
/// and only when it is complete call <see cref="Commit"/>. Shared by copy (and meant for sync, downloads, the editor).
/// </summary>
public static class SafeReplace
{
    public const string TempExtension = ".nfpart";

    /// <summary>
    /// A free name in the target's folder, "~nf-&lt;12 hex&gt;.nfpart" (23 characters whatever the target's name),
    /// so it never runs into the 255-character name limit. Write to it with a create-new / fail-if-exists call,
    /// so a file that appears under that name in the meantime is never overwritten.
    /// </summary>
    public static string NewTempPath(string target)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(target))!;
        while (true)
        {
            string p = Path.Combine(dir, "~nf-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() + TempExtension);
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    /// <summary>
    /// Puts the finished temp file or folder at <paramref name="target"/>. The old item goes to the Recycle Bin
    /// (when <paramref name="recycle"/> and the drive has one), otherwise it is set aside and deleted only after the
    /// new item is in place. On failure this throws, the old item is still (or again) at the target, and the temp
    /// item is left for the caller to remove.
    /// </summary>
    public static ReplaceResult Commit(string temp, string target, IRecycleBin bin, bool recycle)
    {
        if (!File.Exists(target) && !Directory.Exists(target)) { MoveItem(temp, target); return new(null, null); }

        if (recycle && WindowsRecycleBin.DriveHasRecycleBin(target, out _))
        {
            var when = DateTime.UtcNow;
            if (!bin.Recycle(new[] { target }, out var err)) throw new IOException("Could not move the existing item to the Recycle Bin: " + err);
            try { MoveItem(temp, target); }
            catch
            {
                if (!bin.TryRestore(target, when, out var restoreErr))
                    CoreLog.Info($"Replace of {target} failed and the old item could not be restored from the Recycle Bin: {restoreErr}");
                throw;
            }
            return new(when, null);
        }

        // No Recycle Bin: keep the old item under another temp name until the new one is in place.
        string aside = NewTempPath(target);
        MoveItem(target, aside);
        try { MoveItem(temp, target); }
        catch
        {
            try { MoveItem(aside, target); }
            catch (Exception ex) { CoreLog.Info($"Replace of {target} failed; the old item is kept as {aside}: {ex.Message}"); }
            throw;
        }
        try { DeleteItem(aside); }
        catch (Exception ex)
        {
            return new(null, $"Replaced, but the old item could not be removed; it is still there as \"{Path.GetFileName(aside)}\": {ex.Message}");
        }
        return new(null, null);
    }

    /// <summary>
    /// Saves a file all-or-nothing (editor, hex editor): <paramref name="write"/> fills a new temp file, which is
    /// flushed to disk and then swapped in with File.Replace (keeps the file's permissions, dates and streams). If that
    /// swap fails, <see cref="Commit"/> is used instead. On any failure the old file is still at the target and the
    /// temp file is removed, so a failed save never leaves a half-written file.
    /// </summary>
    public static void WriteFile(string target, Action<FileStream> write, IRecycleBin? bin = null)
    {
        string temp = NewTempPath(target);
        bool written = false;
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                write(fs);
                fs.Flush(true);
            }
            written = true;
            if (!File.Exists(target)) { File.Move(temp, target); return; }
            try { File.Replace(temp, target, null, ignoreMetadataErrors: true); }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(temp) && File.Exists(target))
            {
                CoreLog.Info($"File.Replace failed for {target} ({ex.Message}); swapping it in another way.");
                Commit(temp, target, bin ?? WindowsRecycleBin.Instance, recycle: false);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                // A complete new file whose target vanished during a failed swap is kept as the target; otherwise discarded.
                if (written && !File.Exists(target) && !Directory.Exists(target)) { try { File.Move(temp, target); } catch { } }
                else { try { File.Delete(temp); } catch { } }
            }
        }
    }

    private static void MoveItem(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    private static void DeleteItem(string p)
    {
        if (Directory.Exists(p)) Directory.Delete(p, true);
        else { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); }
    }
}
