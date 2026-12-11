using System.Net.Security;
using System.Security.Cryptography;
using FluentFTP;
using FluentFTP.Exceptions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace EasyFile.Core.Remote;

/// <summary>Errors a user can read. Messages never contain passwords.</summary>
public class RemoteException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The step worked, but something is left over that the user should know about.</summary>
public sealed class RemoteNoteException(string message) : RemoteException(message);

/// <summary>First SFTP connection to this server: the user must check and trust its host key.</summary>
public sealed class HostKeyUnknownException(string key) : RemoteException("The server's host key is not trusted yet.") { public string Key { get; } = key; }

/// <summary>The server's host key differs from the trusted one: possibly someone in the middle. Never connect.</summary>
public sealed class HostKeyChangedException(string expected, string got)
    : RemoteException("The server's host key has CHANGED. The connection was refused because someone could be intercepting it.")
{
    public string Expected { get; } = expected;
    public string Got { get; } = got;
}

/// <summary>Windows does not trust the FTPS server's certificate.</summary>
public sealed class CertificateUntrustedException(string hash, string subject, string issuer, string problem)
    : RemoteException("Windows does not trust the server's certificate.")
{
    public string Hash { get; } = hash;
    public string Subject { get; } = subject;
    public string Issuer { get; } = issuer;
    public string Problem { get; } = problem;
}

/// <summary>The connection would be plain FTP: the password and files would cross the network unencrypted.</summary>
public sealed class PlainFtpException(bool serverHasNoTls)
    : RemoteException(serverHasNoTls ? "The server does not support encryption (FTPS)." : "This connection is set to plain, unencrypted FTP.")
{
    public bool ServerHasNoTls { get; } = serverHasNoTls;
}

/// <summary>Wrong password / passphrase, or one is needed.</summary>
public sealed class RemoteAuthException(string message, bool passphrase) : RemoteException(message) { public bool Passphrase { get; } = passphrase; }

/// <summary>
/// One connection to a server. Calls block, so callers run them on a worker and wrap them in a timeout.
/// Abort() (dispose) may be called from another thread to stop a hanging call.
/// </summary>
public abstract class RemoteClient : IDisposable
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);

    protected RemoteClient(RemoteConnection c) { Connection = c; }
    public RemoteConnection Connection { get; }
    public abstract bool IsConnected { get; }
    public abstract bool IsEncrypted { get; }

    /// <param name="secret">Password, or the key passphrase for key login (null when none).</param>
    /// <param name="allowPlain">The user agreed to plain FTP for this connection in this app session.</param>
    public abstract void Connect(string? secret, bool allowPlain);
    public abstract List<RemoteEntry> List(string path);
    /// <param name="progress">Bytes transferred so far for this file.</param>
    public abstract void Download(string path, Stream to, Action<long> progress);
    public abstract void Upload(Stream from, string path, Action<long> progress);
    /// <summary>With <paramref name="replace"/> the old file is never gone before the new one is in place where the
    /// client can manage it. May throw <see cref="RemoteNoteException"/> when done but a leftover remains.</summary>
    public abstract void Rename(string from, string to, bool replace);
    /// <summary>Whether this folder entry is itself a link: true / false when the server says so for sure, null when it can't tell.</summary>
    public virtual bool? IsLink(string path) => null;
    public abstract void DeleteFile(string path);
    /// <summary>Removes an empty folder.</summary>
    public abstract void DeleteDirectory(string path);
    public abstract void CreateDirectory(string path);
    public abstract void Dispose();

    public static RemoteClient Create(RemoteConnection c) => c.IsSftp ? new SftpRemote(c) : new FtpRemote(c);

    /// <summary>
    /// Replaces <paramref name="to"/> with <paramref name="from"/> without a moment where neither exists: the old file is
    /// kept under a backup name until the new one is in place, renamed back if that fails, and only then deleted.
    /// </summary>
    protected void ReplaceViaBackup(string from, string to, Func<string, bool> exists, Action<string, string> rename)
    {
        string dir = RemotePath.Parent(to) ?? "/";
        string backup;
        do backup = RemotePath.Combine(dir, "~nf-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() + ".nfold");
        while (exists(backup));
        rename(to, backup);
        try { rename(from, to); }
        catch (Exception ex)
        {
            try { rename(backup, to); }
            catch
            {
                throw new RemoteException($"The new file could not be put in place, and the old one could not be renamed back: it is kept on the server as \"{RemotePath.Name(backup)}\".", ex);
            }
            throw;
        }
        try { DeleteFile(backup); }
        catch (Exception) { throw new RemoteNoteException($"Replaced, but the old file could not be removed; it is still on the server as \"{RemotePath.Name(backup)}\"."); }
    }
}

internal sealed class SftpRemote(RemoteConnection c) : RemoteClient(c)
{
    private SftpClient? _client;
    private SftpClient Client => _client ?? throw new RemoteException("Not connected.");

    public override bool IsConnected { get { try { return _client?.IsConnected == true; } catch { return false; } } }
    public override bool IsEncrypted => true;

    public override void Connect(string? secret, bool allowPlain)
    {
        var c = Connection;
        AuthenticationMethod auth;
        if (c.KeyFile.Length > 0)
        {
            PrivateKeyFile key;
            try { key = string.IsNullOrEmpty(secret) ? new PrivateKeyFile(c.KeyFile) : new PrivateKeyFile(c.KeyFile, secret); }
            catch (SshPassPhraseNullOrEmptyException) { throw new RemoteAuthException("The key file needs its passphrase.", passphrase: true); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            { throw new RemoteException($"The key file cannot be read: {ex.Message}"); }
            catch (Exception) when (!string.IsNullOrEmpty(secret))
            { throw new RemoteAuthException("The key passphrase is wrong, or the key file is not a supported private key.", passphrase: true); }
            catch (Exception ex) { throw new RemoteException("The key file is not a supported private key: " + ex.Message); }
            auth = new PrivateKeyAuthenticationMethod(c.User, key);
        }
        else auth = new PasswordAuthenticationMethod(c.User, secret ?? "");

        var info = new ConnectionInfo(c.Host, c.Port, c.User, auth) { Timeout = ConnectTimeout };
        var client = new SftpClient(info) { OperationTimeout = OperationTimeout, KeepAliveInterval = TimeSpan.FromSeconds(30) };
        string? seen = null;
        bool trusted = false;
        client.HostKeyReceived += (_, e) =>
        {
            seen = $"{e.HostKeyName} SHA256:{e.FingerPrintSHA256}";
            trusted = c.HostKey.Length > 0 && string.Equals(seen, c.HostKey, StringComparison.Ordinal);
            e.CanTrust = trusted;
        };
        _client = client;
        try { client.Connect(); }
        catch (Exception) when (seen != null && !trusted)
        {
            Dispose();
            if (c.HostKey.Length > 0) throw new HostKeyChangedException(c.HostKey, seen);
            throw new HostKeyUnknownException(seen);
        }
        catch (SshAuthenticationException)
        {
            Dispose();
            throw new RemoteAuthException(c.KeyFile.Length > 0 ? "The server did not accept the key." : "The user name or password is wrong.", passphrase: false);
        }
        catch (Exception ex) when (ex is not RemoteException)
        {
            Dispose();
            throw new RemoteException($"Could not connect to {c.Host}: {ex.Message}", ex);
        }
    }

    public override List<RemoteEntry> List(string path)
    {
        var list = new List<RemoteEntry>();
        foreach (var f in Client.ListDirectory(path))
        {
            if (f.Name is "." or "..") continue;
            bool isDir = f.IsDirectory;
            if (f.IsSymbolicLink)
            {
                // A link to a folder should open like a folder; ask what it points to (one extra call per link).
                try { isDir = Client.Get(f.FullName).IsDirectory; } catch { }
            }
            list.Add(new RemoteEntry(f.Name, isDir, f.IsSymbolicLink, isDir ? -1 : f.Length, f.LastWriteTime));
        }
        return list;
    }

    public override void Download(string path, Stream to, Action<long> progress) =>
        Client.DownloadFile(path, to, n => progress((long)n));

    public override void Upload(Stream from, string path, Action<long> progress) =>
        Client.UploadFile(from, path, true, n => progress((long)n));

    public override void Rename(string from, string to, bool replace)
    {
        if (!replace) { Client.RenameFile(from, to); return; }
        // posix-rename replaces in one step where the server supports it.
        try { Client.RenameFile(from, to, isPosix: true); return; }
        catch (Exception) when (IsConnected) { }
        if (!Client.Exists(to)) { Client.RenameFile(from, to); return; }
        ReplaceViaBackup(from, to, Client.Exists, (a, b) => Client.RenameFile(a, b));
    }

    public override bool? IsLink(string path)
    {
        // Attributes of the entry itself (lstat), not of what it points to.
        try { return Client.GetAttributes(path).IsSymbolicLink; }
        catch (Exception) when (IsConnected) { return null; }
    }

    public override void DeleteFile(string path) => Client.DeleteFile(path);
    public override void DeleteDirectory(string path) => Client.DeleteDirectory(path);
    public override void CreateDirectory(string path) => Client.CreateDirectory(path);

    public override void Dispose()
    {
        var c = Interlocked.Exchange(ref _client, null);
        if (c == null) return;
        try { c.Dispose(); } catch { }
    }
}

internal sealed class FtpRemote(RemoteConnection c) : RemoteClient(c)
{
    private FtpClient? _client;
    private bool _encrypted;
    private FtpClient Client => _client ?? throw new RemoteException("Not connected.");

    public override bool IsConnected { get { try { return _client?.IsConnected == true; } catch { return false; } } }
    public override bool IsEncrypted => _encrypted;

    public override void Connect(string? secret, bool allowPlain)
    {
        var c = Connection;
        var mode = c.Tls switch { "implicit" => FtpEncryptionMode.Implicit, "none" => FtpEncryptionMode.None, _ => FtpEncryptionMode.Explicit };
        // Never send the password unencrypted without the user's OK for this session.
        if (mode == FtpEncryptionMode.None && !allowPlain) throw new PlainFtpException(serverHasNoTls: false);
        try { ConnectWith(mode, secret); }
        catch (FtpSecurityNotAvailableException) when (c.Tls == "auto")
        {
            // AUTH TLS was refused before the user name or password was sent.
            Dispose();
            if (!allowPlain) throw new PlainFtpException(serverHasNoTls: true);
            ConnectWith(FtpEncryptionMode.None, secret);
        }
    }

    private void ConnectWith(FtpEncryptionMode mode, string? secret)
    {
        var c = Connection;
        var cfg = new FtpConfig
        {
            EncryptionMode = mode,
            ConnectTimeout = (int)ConnectTimeout.TotalMilliseconds,
            ReadTimeout = (int)OperationTimeout.TotalMilliseconds,
            DataConnectionConnectTimeout = (int)ConnectTimeout.TotalMilliseconds,
            DataConnectionReadTimeout = (int)OperationTimeout.TotalMilliseconds,
            SocketKeepAlive = true,
            ValidateAnyCertificate = false,
        };
        var client = new FtpClient(c.Host, c.User, secret ?? "", c.Port, cfg);
        CertificateUntrustedException? rejected = null;
        client.ValidateCertificate += (_, e) =>
        {
            if (e.PolicyErrors == SslPolicyErrors.None) { e.Accept = true; return; }
            string hash = Convert.ToHexString(SHA256.HashData(e.Certificate.GetRawCertData()));
            if (c.TrustedCert.Length > 0 && string.Equals(hash, c.TrustedCert, StringComparison.OrdinalIgnoreCase)) { e.Accept = true; return; }
            e.Accept = false;
            rejected ??= new CertificateUntrustedException(hash, e.Certificate.Subject, e.Certificate.Issuer, e.PolicyErrors.ToString());
        };
        _client = client;
        try { client.Connect(); }
        catch (FtpSecurityNotAvailableException) { throw; }
        catch (Exception) when (rejected != null) { Dispose(); throw rejected; }
        catch (FtpAuthenticationException) { Dispose(); throw new RemoteAuthException("The user name or password is wrong.", passphrase: false); }
        catch (Exception ex) when (ex is not RemoteException)
        {
            Dispose();
            throw new RemoteException($"Could not connect to {c.Host}: {ex.Message}", ex);
        }
        _encrypted = mode != FtpEncryptionMode.None;
    }

    public override List<RemoteEntry> List(string path) =>
        Client.GetListing(path)
            .Where(i => i.Name is not ("." or ".."))
            .Select(i => new RemoteEntry(i.Name, i.Type == FtpObjectType.Directory, i.Type == FtpObjectType.Link,
                i.Type == FtpObjectType.Directory ? -1 : i.Size, i.Modified == DateTime.MinValue ? DateTime.MinValue : i.Modified.ToLocalTime()))
            .ToList();

    // No IsLink override: FTP has no reliable way to tell. Servers may list a linked folder as a plain folder in
    // LIST and in MLSD alike (pyftpdlib's MLSD says type=dir for a symlink), so a folder not marked as a link is "unknown".

    public override void Download(string path, Stream to, Action<long> progress)
    {
        if (!Client.DownloadStream(to, path, 0, p => progress(p.TransferredBytes))) throw new RemoteException("The server did not send the file.");
    }

    public override void Upload(Stream from, string path, Action<long> progress)
    {
        if (Client.UploadStream(from, path, FtpRemoteExists.Overwrite, false, p => progress(p.TransferredBytes)) == FtpStatus.Failed)
            throw new RemoteException("The server did not accept the file.");
    }

    public override void Rename(string from, string to, bool replace)
    {
        // Not MoveFile with Overwrite: it deletes the old file before renaming, so a failed rename would lose both.
        if (!replace || !Client.FileExists(to)) { Client.Rename(from, to); return; }
        ReplaceViaBackup(from, to, p => Client.FileExists(p) || Client.DirectoryExists(p), (a, b) => Client.Rename(a, b));
    }

    public override void DeleteFile(string path) => Client.DeleteFile(path);
    public override void DeleteDirectory(string path)
    {
        // A plain RMD: FluentFTP's DeleteDirectory also deletes everything inside, which would empty a linked folder's target.
        var reply = Client.Execute("RMD " + path);
        if (!reply.Success) throw new RemoteException($"The server did not remove the folder: {reply.Code} {reply.Message}");
    }
    public override void CreateDirectory(string path) => Client.CreateDirectory(path, false);

    public override void Dispose()
    {
        var c = Interlocked.Exchange(ref _client, null);
        if (c == null) return;
        try { c.Dispose(); } catch { }
    }
}
