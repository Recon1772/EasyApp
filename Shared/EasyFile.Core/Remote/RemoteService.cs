using System.Collections.Concurrent;
using EasyFile.Services;

namespace EasyFile.Core.Remote;

/// <summary>Questions only the user can answer. Implemented by the UI; every method is called on the UI thread.</summary>
public interface IRemotePrompts
{
    /// <summary>Password or key passphrase; null = cancelled.</summary>
    string? AskSecret(RemoteConnection c, bool passphrase, string? problem);
    bool TrustHostKey(RemoteConnection c, string key);
    void HostKeyChanged(RemoteConnection c, HostKeyChangedException e);
    bool TrustCertificate(RemoteConnection c, CertificateUntrustedException e);
    bool AllowPlainFtp(RemoteConnection c, bool serverHasNoTls);
}

/// <summary>
/// Opens connections and keeps one browsing connection per saved server. Call the async methods from the
/// UI thread: questions are asked there, and every network call runs on a worker with a timeout.
/// Nothing connects until the user opens a remote location.
/// </summary>
public static class RemoteService
{
    public static IRemotePrompts? Prompts { get; set; }

    /// <summary>Passwords for connections set to "ask every time", kept in memory for this app session only.</summary>
    private static readonly ConcurrentDictionary<string, string> SessionSecrets = new();
    /// <summary>Connections the user agreed to use as plain FTP in this app session.</summary>
    private static readonly ConcurrentDictionary<string, bool> PlainAllowed = new();

    private sealed class Browser { public RemoteClient? Client; public readonly SemaphoreSlim Gate = new(1, 1); }
    private static readonly ConcurrentDictionary<string, Browser> Browsers = new();

    public static List<RemoteConnection> Saved => ConfigService.Current.RemoteConnections;

    public static RemoteConnection? FindByUrl(string url, out string path) => RemoteUrl.Find(Saved, url, out path);

    /// <summary>Plain FTP the user allowed this session (the path bar shows a warning).</summary>
    public static bool IsPlain(RemoteConnection c) => !c.IsSftp && (c.Tls == "none" || PlainAllowed.ContainsKey(c.Id));

    /// <summary>Opens a new, logged-in connection. Asks for a password, host key or plain FTP only when needed.</summary>
    public static async Task<RemoteClient> ConnectAsync(RemoteConnection c, CancellationToken ct)
    {
        if (!FilesHost.NetworkAllowed)
            throw new RemoteException("Remote connections are off. Turn on \"Allow network features\" in Settings › Privacy and network.");
        var prompts = Prompts ?? throw new RemoteException("Remote connections need the EasyFile window.");
        string? secret = StoredSecret(c);
        bool keyLogin = c.IsSftp && c.KeyFile.Length > 0;
        if (secret == null && !keyLogin)
            secret = prompts.AskSecret(c, passphrase: false, null) ?? throw new OperationCanceledException();

        for (int attempt = 0; attempt < 6; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var client = RemoteClient.Create(c);
            bool plain = PlainAllowed.ContainsKey(c.Id);
            string? s = secret;
            try
            {
                // ConnectTimeout covers each socket step; this outer limit catches anything that still hangs.
                await Task.Run(() => client.Connect(s, plain), ct).WaitAsync(TimeSpan.FromSeconds(45), ct);
                KeepSecret(c, secret);
                return client;
            }
            catch (TimeoutException)
            {
                client.Dispose();
                throw new RemoteException($"{c.Host} did not answer in time.");
            }
            catch (OperationCanceledException) { client.Dispose(); throw; }
            catch (HostKeyUnknownException e)
            {
                if (!prompts.TrustHostKey(c, e.Key)) throw new OperationCanceledException();
                c.HostKey = e.Key;
                ConfigService.Save();
            }
            catch (HostKeyChangedException e)
            {
                prompts.HostKeyChanged(c, e);
                throw;
            }
            catch (CertificateUntrustedException e)
            {
                if (!prompts.TrustCertificate(c, e)) throw new OperationCanceledException();
                c.TrustedCert = e.Hash;
                ConfigService.Save();
            }
            catch (PlainFtpException e)
            {
                if (!prompts.AllowPlainFtp(c, e.ServerHasNoTls)) throw new OperationCanceledException();
                PlainAllowed[c.Id] = true;
            }
            catch (RemoteAuthException e)
            {
                secret = prompts.AskSecret(c, e.Passphrase || keyLogin, e.Message) ?? throw new OperationCanceledException();
            }
        }
        throw new RemoteException("Could not connect.");
    }

    /// <summary>
    /// Runs one call on the browsing connection for this server (connecting first if needed), one call at a time,
    /// giving up after the timeout. A call that hangs drops the connection; the next call reconnects.
    /// </summary>
    public static async Task<T> BrowseAsync<T>(RemoteConnection c, Func<RemoteClient, T> op, CancellationToken ct, TimeSpan? timeout = null)
    {
        if (!FilesHost.NetworkAllowed)
        {
            // The switch was turned off while connected: close the connection too.
            Disconnect(c.Id);
            throw new RemoteException("Remote connections are off. Turn on \"Allow network features\" in Settings › Privacy and network.");
        }
        var b = Browsers.GetOrAdd(c.Id, _ => new Browser());
        var limit = timeout ?? TimeSpan.FromSeconds(60);
        if (!await b.Gate.WaitAsync(limit, ct)) throw new RemoteException("The connection is still busy with an earlier request.");
        bool releaseNow = true;
        try
        {
            if (b.Client is not { IsConnected: true })
            {
                b.Client?.Dispose();
                b.Client = null;
                b.Client = await ConnectAsync(c, ct);
            }
            var client = b.Client;
            var work = Task.Run(() => op(client));
            try { return await work.WaitAsync(limit, ct); }
            catch (TimeoutException)
            {
                client.Dispose();
                b.Client = null;
                throw new RemoteException($"{c.Host} stopped responding.");
            }
            catch (OperationCanceledException) when (!work.IsCompleted)
            {
                // The caller moved on; keep others off this connection until the call ends.
                releaseNow = false;
                _ = work.ContinueWith(_ => b.Gate.Release(), TaskScheduler.Default);
                throw;
            }
            catch (Exception ex) when (ex is not RemoteException && !client.IsConnected)
            {
                client.Dispose();
                b.Client = null;
                throw new RemoteException($"The connection to {c.Host} was lost: {ex.Message}", ex);
            }
        }
        finally { if (releaseNow) b.Gate.Release(); }
    }

    /// <summary>Closes the browsing connection (connection edited or removed, app closing).</summary>
    public static void Disconnect(string id)
    {
        if (Browsers.TryRemove(id, out var b)) b.Client?.Dispose();
    }

    public static void DisconnectAll() { foreach (var id in Browsers.Keys.ToList()) Disconnect(id); }

    /// <summary>Removes everything stored for a connection: browsing connection, saved and session secrets.</summary>
    public static void Forget(RemoteConnection c)
    {
        Disconnect(c.Id);
        SessionSecrets.TryRemove(c.Id, out _);
        PlainAllowed.TryRemove(c.Id, out _);
        try { CredentialStore.Delete(c.CredentialTarget); CredentialStore.Delete(c.LegacyCredentialTarget); }
        catch (Exception ex) { Log.Warn("Removing a saved password failed: " + ex.Message); }
    }

    /// <summary>A password typed in the connection editor: used for the next login, stored once it worked.</summary>
    public static void Offer(RemoteConnection c, string secret)
    {
        Disconnect(c.Id);
        SessionSecrets[c.Id] = secret;
    }

    private static string? StoredSecret(RemoteConnection c)
    {
        if (SessionSecrets.TryGetValue(c.Id, out var s)) return s;
        if (!c.SavePassword) return null;
        try { return CredentialStore.Read(c.CredentialTarget) ?? MoveLegacySecret(c); }
        catch (Exception ex) { Log.Warn("Reading a saved password failed: " + ex.Message); return null; }
    }

    /// <summary>A password saved before the rename (NothingFiles/remote/…): saved under the new name, old entry deleted.</summary>
    private static string? MoveLegacySecret(RemoteConnection c)
    {
        string? secret = CredentialStore.Read(c.LegacyCredentialTarget);
        if (secret == null) return null;
        CredentialStore.Write(c.CredentialTarget, c.User, secret);
        CredentialStore.Delete(c.LegacyCredentialTarget);
        Log.Info($"Rename migration: moved the saved password of {c.Host} to {c.CredentialTarget}");
        return secret;
    }

    /// <summary>Stores a secret only after it worked.</summary>
    private static void KeepSecret(RemoteConnection c, string? secret)
    {
        if (secret == null) return;
        if (c.SavePassword)
        {
            try { if (CredentialStore.Read(c.CredentialTarget) != secret) CredentialStore.Write(c.CredentialTarget, c.User, secret); return; }
            catch (Exception ex) { Log.Warn("Saving the password failed: " + ex.Message); }
        }
        SessionSecrets[c.Id] = secret;
    }
}
