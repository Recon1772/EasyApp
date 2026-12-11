using System.Text.Json.Serialization;

namespace EasyFile.Core.Remote;

/// <summary>
/// A saved SFTP / FTP connection ("remoteConnections" in config.json; never rename). Holds no secrets:
/// passwords and key passphrases live in Windows Credential Manager (<see cref="CredentialStore"/>).
/// </summary>
public sealed class RemoteConnection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>"sftp" | "ftp".</summary>
    public string Protocol { get; set; } = "sftp";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    /// <summary>SFTP: private key file (its passphrase, if any, is in Credential Manager). Empty = password.</summary>
    public string KeyFile { get; set; } = "";
    /// <summary>FTP only: "auto" (TLS if the server has it, else ask) | "explicit" | "implicit" | "none".</summary>
    public string Tls { get; set; } = "auto";
    /// <summary>Store the password / passphrase in Credential Manager; otherwise ask once per app session.</summary>
    public bool SavePassword { get; set; } = true;
    /// <summary>SFTP: trusted host key, "ssh-ed25519 SHA256:base64". Empty until the user trusts it.</summary>
    public string HostKey { get; set; } = "";
    /// <summary>FTPS: SHA-256 of a server certificate the user chose to trust although Windows did not.</summary>
    public string TrustedCert { get; set; } = "";
    public string StartFolder { get; set; } = "/";

    [JsonIgnore] public bool IsSftp => Protocol == "sftp";
    [JsonIgnore] public string Root => RemoteUrl.Format(this, "/");
    [JsonIgnore] public string StartUrl => RemoteUrl.Format(this, string.IsNullOrWhiteSpace(StartFolder) ? "/" : StartFolder);
    [JsonIgnore] public string CredentialTarget => "EasyFile/remote/" + Id;
    /// <summary>Where the password was saved before the rename from NothingFiles; moved on first use.</summary>
    [JsonIgnore] public string LegacyCredentialTarget => "NothingFiles/remote/" + Id;

    public string Describe() => (IsSftp ? "SFTP" : Tls switch { "none" => "FTP (unencrypted)", "implicit" => "FTPS (implicit)", "explicit" => "FTPS", _ => "FTP / FTPS" })
        + $" · {User}@{Host}:{Port}";

    /// <summary>Fixes values read from an edited or imported config.</summary>
    public void Sanitize()
    {
        Protocol = Protocol is "ftp" ? "ftp" : "sftp";
        if (Tls is not ("auto" or "explicit" or "implicit" or "none")) Tls = "auto";
        if (Port is <= 0 or > 65535) Port = IsSftp ? 22 : Tls == "implicit" ? 990 : 21;
        Name ??= ""; Host = (Host ?? "").Trim(); User = (User ?? "").Trim(); KeyFile ??= ""; HostKey ??= ""; TrustedCert ??= "";
        StartFolder = RemotePath.Normalize(StartFolder);
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
    }
}

/// <summary>One row of a remote listing.</summary>
public sealed record RemoteEntry(string Name, bool IsDirectory, bool IsLink, long Size, DateTime Modified);

/// <summary>Remote paths always use "/" and start at "/".</summary>
public static class RemotePath
{
    public static string Normalize(string? p)
    {
        p = (p ?? "").Replace('\\', '/').Trim();
        if (!p.StartsWith('/')) p = "/" + p;
        while (p.Contains("//")) p = p.Replace("//", "/");
        return p.Length > 1 ? p.TrimEnd('/') : p;
    }

    public static string Combine(string dir, string name) => dir.TrimEnd('/') + "/" + name;

    public static string? Parent(string p)
    {
        p = Normalize(p);
        if (p == "/") return null;
        int i = p.LastIndexOf('/');
        return i <= 0 ? "/" : p[..i];
    }

    public static string Name(string p) { p = Normalize(p); return p == "/" ? "" : p[(p.LastIndexOf('/') + 1)..]; }

    /// <summary>
    /// A name from a server listing that is safe to use as a local file name and as one path step.
    /// A hostile server could send "..", "a/b" or "C:\x"; those are refused.
    /// </summary>
    public static bool IsSafeName(string name, out string error)
    {
        error = "";
        if (name is "." or ".." || name.Contains('/') || name.Contains('\\') || name.Contains(':'))
        {
            error = "The server sent a name that is not allowed: " + name;
            return false;
        }
        return IO.PathParser.IsValidFileName(name, out error);
    }
}

/// <summary>Location paths for remote tabs: sftp://user@host:port/path and ftp://user@host:port/path.</summary>
public static class RemoteUrl
{
    public static bool IsRemote(string? s) =>
        s != null && (s.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase));

    public static string Format(RemoteConnection c, string path) =>
        $"{c.Protocol}://{Uri.EscapeDataString(c.User)}@{c.Host}:{c.Port}{RemotePath.Normalize(path)}";

    /// <summary>Splits a remote url. The path part is kept as typed (no %-decoding) so names show as they are.</summary>
    public static bool TryParse(string s, out string protocol, out string user, out string host, out int port, out string path)
    {
        protocol = user = host = path = "";
        port = 0;
        if (!IsRemote(s)) return false;
        int sep = s.IndexOf("://", StringComparison.Ordinal);
        protocol = s[..sep].ToLowerInvariant();
        string rest = s[(sep + 3)..];
        int slash = rest.IndexOf('/');
        string authority = slash < 0 ? rest : rest[..slash];
        path = RemotePath.Normalize(slash < 0 ? "/" : rest[slash..]);
        int at = authority.LastIndexOf('@');
        if (at >= 0) { user = Uri.UnescapeDataString(authority[..at]); authority = authority[(at + 1)..]; }
        int colon = authority.LastIndexOf(':');
        if (colon > 0 && !authority.EndsWith(']') && int.TryParse(authority[(colon + 1)..], out int p)) { port = p; authority = authority[..colon]; }
        host = authority;
        if (port == 0) port = protocol == "sftp" ? 22 : 21;
        return host.Length > 0;
    }

    /// <summary>The saved connection a url belongs to (same protocol, user, host and port), or null.</summary>
    public static RemoteConnection? Find(IEnumerable<RemoteConnection> saved, string url, out string path)
    {
        path = "/";
        if (!TryParse(url, out var proto, out var user, out var host, out var port, out var p)) return null;
        path = p;
        return saved.FirstOrDefault(c => c.Protocol == proto && c.Port == port &&
            string.Equals(c.Host, host, StringComparison.OrdinalIgnoreCase) && string.Equals(c.User, user, StringComparison.Ordinal));
    }
}
