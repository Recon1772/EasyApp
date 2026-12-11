using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace EasyFile.Core.Tools;

/// <summary>
/// "Take ownership": the user becomes owner of a file or folder tree and gets full control.
///
/// takeown.exe (and icacls /T, even with /L) follow links and junctions, so with admin rights they would also change
/// whatever a link points to. So the whole tree is looked through first, and takeown only goes into it when all of it
/// could be seen and holds no link. An owner may change permissions without admin rights, so that part runs here, as
/// the user, and counts what really failed (icacls /C returns 0 even when it was refused).
/// </summary>
public static class Ownership
{
    public enum Outcome { Done, Cancelled, IsLink, LinkInside, HiddenInside, Failed }

    /// <param name="Path">The link, the folder that can't be opened, or the first item that failed.</param>
    /// <param name="Failures">Items the user still has no full control of.</param>
    public sealed record Result(Outcome Outcome, string? Path = null, int Failures = 0);

    /// <summary>Runs a Windows tool as administrator (one UAC prompt each): exit code, or null when the user said no.</summary>
    public delegate int? Elevate(string exe, string[] args);

    public static Result Take(string path, bool isDirectory, SecurityIdentifier user, Elevate elevate)
    {
        if (IsLink(isDirectory ? new DirectoryInfo(path) : new FileInfo(path))) return new(Outcome.IsLink, path);
        if (!isDirectory) return TakeNow(path, recurse: false);

        var (link, hidden) = LookInside(path);
        if (hidden == path)
        {
            // The folder itself can't be opened: take only it, then look again.
            var top = TakeNow(path, recurse: false);
            if (top.Outcome != Outcome.Done) return top;
            (link, hidden) = LookInside(path);
        }
        if (link != null) return new(Outcome.LinkInside, link);
        if (hidden != null) return new(Outcome.HiddenInside, hidden);
        return TakeNow(path, recurse: true);

        Result TakeNow(string p, bool recurse)
        {
            int? code = elevate("takeown.exe", recurse ? ["/F", p, "/R", "/D", "Y"] : ["/F", p]);
            if (code == null) return new(Outcome.Cancelled);
            var (failures, first) = Grant(p, user, recurse);
            if (failures > 0)
            {
                // On a standard account the prompt was answered with another (admin) account, which is now the owner.
                string[] grant = [p, "/grant", $"*{user.Value}:F", "/C"];
                if (elevate("icacls.exe", recurse ? [.. grant, "/T"] : grant) == null) return new(Outcome.Cancelled);
                (failures, first) = Grant(p, user, recurse);
            }
            return failures > 0 || code != 0 ? new(Outcome.Failed, first ?? p, failures) : new(Outcome.Done);
        }
    }

    /// <summary>The first link in the tree and the first folder that can't be opened (null when there is none). Links are not entered.</summary>
    public static (string? Link, string? Hidden) LookInside(string folder)
    {
        string? hidden = null;
        var folders = new Stack<string>([folder]);
        while (folders.TryPop(out string? dir))
        {
            try
            {
                foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (IsLink(item)) return (item.FullName, hidden);
                    if (item is DirectoryInfo) folders.Push(item.FullName);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { hidden ??= dir; }
        }
        return (null, hidden);
    }

    /// <summary>Adds full control for <paramref name="user"/> to the item (and everything in it), without following links.</summary>
    public static (int Failures, string? First) Grant(string path, SecurityIdentifier user, bool recurse)
    {
        int failures = 0;
        string? first = null;
        var fileRule = new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow);
        // Passed on to the folder's contents, as in Explorer: subfolders that were locked through this one open with it.
        var folderRule = new FileSystemAccessRule(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);
        var items = new Stack<string>([path]);
        while (items.TryPop(out string? p))
        {
            try
            {
                if (Directory.Exists(p))
                {
                    var dir = new DirectoryInfo(p);
                    if (IsLink(dir)) continue;
                    var acl = dir.GetAccessControl(AccessControlSections.Access);
                    acl.AddAccessRule(folderRule);
                    dir.SetAccessControl(acl);
                    if (recurse) foreach (var item in dir.EnumerateFileSystemInfos()) items.Push(item.FullName);
                }
                else
                {
                    var file = new FileInfo(p);
                    if (IsLink(file)) continue;
                    var acl = file.GetAccessControl(AccessControlSections.Access);
                    acl.AddAccessRule(fileRule);
                    file.SetAccessControl(acl);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or NotSupportedException or PrivilegeNotHeldException)
            {
                failures++;
                first ??= p;
                if (failures <= 5) Services.Log.Warn($"Take ownership: no full control of {p}: {ex.Message}");
            }
        }
        return (failures, first);
    }

    // A folder with any reparse point counts as a link; files also have harmless ones (OneDrive), so they must have a target.
    private static bool IsLink(FileSystemInfo item) =>
        (item.Attributes & FileAttributes.ReparsePoint) != 0 && (item is DirectoryInfo || item.LinkTarget != null);
}
