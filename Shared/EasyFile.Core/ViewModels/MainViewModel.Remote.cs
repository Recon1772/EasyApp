using System.Collections.ObjectModel;
using EasyFile.Core.Operations;
using EasyFile.Core.Remote;
using EasyFile.Services;
using EasyFile.Views;

namespace EasyFile.ViewModels;

/// <summary>Saved SFTP / FTP servers in the sidebar, and file commands inside remote tabs.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Saved remote connections (sidebar REMOTE section).</summary>
    public ObservableCollection<SidebarItem> RemoteSites { get; } = new();

    public void RefreshRemote()
    {
        RemoteSites.Clear();
        foreach (var c in RemoteService.Saved)
            RemoteSites.Add(new SidebarItem
            {
                Name = c.Name,
                Path = c.StartUrl,
                Glyph = c.IsSftp || c.Tls != "none" ? "" : "", // lock / unlocked
                Detail = c.Describe() + (FilesHost.NetworkAllowed ? "" : "\nTurn on \"Allow network features\" in Settings to connect."),
                Removable = true,
                RemoteId = c.Id,
            });
    }

    private static RemoteConnection? ConnectionById(string? id) => RemoteService.Saved.FirstOrDefault(c => c.Id == id);

    public void AddRemote()
    {
        var c = new RemoteConnection();
        var d = new RemoteConnectionWindow(Window, c, isNew: true);
        if (d.ShowDialog() != true) return;
        RemoteService.Saved.Add(c);
        ConfigService.Save();
        if (d.Secret != null) RemoteService.Offer(c, d.Secret);
        RefreshRemote();
        Toast(FilesHost.NetworkAllowed ? $"Saved {c.Name}. Click it in the sidebar to connect." : $"Saved {c.Name}. Turn on \"Allow network features\" in Settings to connect.");
    }

    public void EditRemote(string id)
    {
        if (ConnectionById(id) is not { } c) return;
        bool savedBefore = c.SavePassword;
        string oldTarget = c.CredentialTarget;
        var d = new RemoteConnectionWindow(Window, c, isNew: false);
        if (d.ShowDialog() != true) return;
        RemoteService.Disconnect(c.Id);
        if (savedBefore && !c.SavePassword) CredentialStore.Delete(oldTarget);
        if (d.Secret != null) RemoteService.Offer(c, d.Secret);
        ConfigService.Save();
        RefreshRemote();
    }

    public void RemoveRemote(string id)
    {
        if (ConnectionById(id) is not { } c) return;
        if (!Dialogs.Confirm(Window, "REMOVE CONNECTION", $"Remove \"{c.Name}\"? Its saved password is deleted from Windows Credential Manager. Nothing on the server changes.", "Remove", destructive: true))
            return;
        RemoteService.Forget(c);
        RemoteService.Saved.Remove(c);
        ConfigService.Save();
        RefreshRemote();
    }

    /// <summary>Forgets the trusted host key / certificate, e.g. after the server's owner confirmed a new key.</summary>
    public void ForgetRemoteTrust(string id)
    {
        if (ConnectionById(id) is not { } c) return;
        if (!Dialogs.Confirm(Window, "FORGET TRUST", $"Forget the trusted {(c.IsSftp ? "host key" : "certificate")} of \"{c.Name}\"? You will be asked to check it again on the next connection.", "Forget"))
            return;
        c.HostKey = "";
        c.TrustedCert = "";
        RemoteService.Disconnect(c.Id);
        ConfigService.Save();
        Toast("Forgotten. The next connection asks again.");
    }

    // ---- file commands in remote tabs -------------------------------------------------------

    private static RemoteItem ToRemoteItem(FileItem i)
    {
        RemoteUrl.TryParse(i.FullPath, out _, out _, out _, out _, out var path);
        return new RemoteItem(path, i.IsDirectory, (i.Attributes & FileAttributes.ReparsePoint) != 0, i.Size, i.Modified);
    }

    /// <summary>Opens a separate connection for a background job (asks nothing new once browsing works).</summary>
    private async Task<RemoteClient?> ConnectForJobAsync(RemoteConnection c)
    {
        try { return await RemoteService.ConnectAsync(c, CancellationToken.None); }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { Toast(ex is RemoteException ? ex.Message : Core.ErrorText.Friendly(ex), error: true); return null; }
    }

    /// <summary>F5 / F6 when either pane is remote: download into a local folder or upload from one.</summary>
    private async void CopyRemote(PaneViewModel src, PaneViewModel dst, bool move)
    {
        var from = src.Active;
        var to = dst.Active;
        if (from.IsRemote && to.IsRemote) { Toast("Copying between two servers is not supported. Download to a local folder first.", error: true); return; }
        if (move) Toast("Moving to or from a server is not supported; copying instead.");
        if (from.IsRemote)
        {
            if (!to.IsFileSystem) { Toast("The other pane must show a local folder to download into.", error: true); return; }
            if (from.RemoteTarget is not { } rt) return;
            var items = src.Targets.Where(i => i.Source == ItemSource.Remote).Select(ToRemoteItem).ToList();
            if (items.Count == 0) { Toast("Select something first."); return; }
            if (await ConnectForJobAsync(rt.Conn) is not { } client) return;
            Enqueue(RemoteJobs.Download(client, items, to.Path, UiConflictResolver.Instance, UiRemoteQuestions.Instance));
            return;
        }
        if (to.RemoteTarget is not { } target) return;
        var paths = TargetPaths(src);
        if (paths.Count == 0) { Toast(from.IsFileSystem || from.IsSearch ? "Select something first." : "Upload works from a local folder.", error: true); return; }
        if (await ConnectForJobAsync(target.Conn) is not { } up) return;
        var job = RemoteJobs.Upload(up, paths, target.Dir, UiConflictResolver.Instance);
        job.AffectedFolders.Add(to.Path);
        Enqueue(job);
    }

    /// <summary>Del / Shift+Del in a remote tab: always permanent (servers have no Recycle Bin), always confirmed.</summary>
    private async void DeleteRemote()
    {
        var tab = Tab;
        if (tab.RemoteTarget is not { } rt) return;
        var items = Active.Targets.Where(i => i.Source == ItemSource.Remote).ToList();
        if (items.Count == 0) return;
        string list = string.Join("\n", items.Take(8).Select(i => i.Name + (i.IsDirectory ? "  (folder and everything in it)" : ""))) + (items.Count > 8 ? $"\n… and {items.Count - 8} more" : "");
        if (!Dialogs.Confirm(Window, "DELETE ON SERVER",
                $"Permanently delete {Describe(items)} on {rt.Conn.Host}? Servers have no Recycle Bin: this cannot be undone.",
                "Delete permanently", destructive: true, detail: list))
            return;
        if (await ConnectForJobAsync(rt.Conn) is not { } client) return;
        var job = RemoteJobs.Delete(client, items.Select(ToRemoteItem).ToList(), UiRemoteQuestions.Instance);
        job.AffectedFolders.Add(tab.Path);
        Enqueue(job);
    }

    private async void RenameRemote()
    {
        var tab = Tab;
        if (tab.RemoteTarget is not { } rt) return;
        var items = Active.Targets.Where(i => i.Source == ItemSource.Remote).ToList();
        if (items.Count != 1) { Toast(items.Count == 0 ? "Select something first." : "On a server, rename one item at a time.", error: true); return; }
        var item = items[0];
        var names = tab.Items.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        string? newName = Dialogs.Input(Window, "RENAME", "", item.Name, selectStem: !item.IsDirectory, ok: "Rename", validate: s =>
        {
            s = s.Trim();
            if (!RemotePath.IsSafeName(s, out var err)) return err;
            return s != item.Name && names.Contains(s) ? "An item with this name already exists here." : null;
        });
        if (newName == null || (newName = newName.Trim()) == item.Name) return;
        if (await RunRemote(rt.Conn, c => RemoteJobs.RenameIfFree(c, rt.Dir, item.Name, newName))) await tab.RefreshAsync(newName);
    }

    private async void NewRemoteFolder()
    {
        var tab = Tab;
        if (tab.RemoteTarget is not { } rt) return;
        var names = tab.Items.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        string? name = Dialogs.Input(Window, "NEW FOLDER", $"On {rt.Conn.Host}", RemoteJobs.UniqueName("New folder", names.Contains), ok: "Create", validate: s =>
        {
            s = s.Trim();
            if (!RemotePath.IsSafeName(s, out var err)) return err;
            return names.Contains(s) ? "An item with this name already exists here." : null;
        });
        if (name == null) return;
        name = name.Trim();
        if (await RunRemote(rt.Conn, c => c.CreateDirectory(RemotePath.Combine(rt.Dir, name)))) await tab.RefreshAsync(name);
    }

    /// <summary>One quick call on the browsing connection; errors become a toast.</summary>
    private async Task<bool> RunRemote(RemoteConnection conn, Action<RemoteClient> op)
    {
        try
        {
            await RemoteService.BrowseAsync(conn, c => { op(c); return true; }, CancellationToken.None, TimeSpan.FromSeconds(30));
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            Toast(ex is RemoteException ? ex.Message : Core.ErrorText.Friendly(ex), error: true);
            return false;
        }
    }
}
