using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using EasyFile.Core.Remote;
using EasyFile.Services;

namespace EasyFile.Views;

/// <summary>Add or edit a saved SFTP / FTP connection. Saving makes no network call.</summary>
public sealed class RemoteConnectionWindow : ToolWindow
{
    private readonly RemoteConnection _c;
    private readonly TextBox _name, _host, _port, _user, _key, _start;
    private readonly PasswordBox _secret;
    private readonly ComboBox _proto, _tls;
    private readonly CheckBox _save;
    private readonly TextBlock _secretLabel, _tlsWarn;
    private readonly FrameworkElement _keyRow, _tlsRow;

    /// <summary>The password / passphrase typed here, or null when left empty.</summary>
    public string? Secret { get; private set; }

    public RemoteConnectionWindow(Window? owner, RemoteConnection c, bool isNew) : base(isNew ? "Add remote" : "Edit remote", 520, 640)
    {
        if (owner != null && owner.IsVisible) Owner = owner; else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _c = c;
        Subtitle.Text = "SFTP or FTP server";
        var form = new StackPanel();
        var scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        TextBox Field(string label, string value)
        {
            form.Children.Add(Header(label, 8));
            var tb = new TextBox { Text = value };
            EasyApp.Theme.AccessibleName.Label(tb, label);
            form.Children.Add(tb);
            return tb;
        }

        _name = Field("NAME (SHOWN IN THE SIDEBAR)", c.Name);
        form.Children.Add(Header("PROTOCOL", 8));
        _proto = new ComboBox { ItemsSource = new[] { "SFTP (SSH, always encrypted)", "FTP / FTPS" }, SelectedIndex = c.IsSftp ? 0 : 1 };
        EasyApp.Theme.AccessibleName.Label(_proto, "Protocol");
        form.Children.Add(_proto);
        _host = Field("SERVER", c.Host);
        _port = Field("PORT", c.Port.ToString());
        _user = Field("USER NAME", c.User);

        var keyPanel = new StackPanel();
        keyPanel.Children.Add(Header("PRIVATE KEY FILE (OPTIONAL; EMPTY = PASSWORD LOGIN)", 8));
        var keyRow = new DockPanel();
        var browse = Btn("Browse…", (_, _) => BrowseKey());
        browse.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        keyRow.Children.Add(browse);
        _key = new TextBox { Text = c.KeyFile };
        EasyApp.Theme.AccessibleName.Label(_key, "Private key file (optional; empty means password login)");
        keyRow.Children.Add(_key);
        keyPanel.Children.Add(keyRow);
        form.Children.Add(_keyRow = keyPanel);

        _secretLabel = Header("PASSWORD", 8);
        form.Children.Add(_secretLabel);
        _secret = new PasswordBox();
        EasyApp.Theme.AccessibleName.Label(_secret, "Password");
        form.Children.Add(_secret);
        form.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Dim"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            Text = isNew ? "Leave empty to be asked when you connect." : "Leave empty to keep the saved one.",
        });
        _save = new CheckBox
        {
            Style = (Style)FindResource("Toggle"), IsChecked = c.SavePassword, Margin = new Thickness(0, 8, 0, 0),
            Content = new TextBlock { Text = "Save it in Windows Credential Manager (otherwise asked once per session)", TextWrapping = TextWrapping.Wrap },
        };
        form.Children.Add(_save);

        var tlsPanel = new StackPanel();
        tlsPanel.Children.Add(Header("ENCRYPTION (FTP)", 8));
        _tls = new ComboBox
        {
            ItemsSource = new[] { "Use FTPS if the server has it (ask before plain FTP)", "Require explicit FTPS", "Implicit FTPS (port 990)", "None: plain FTP (not encrypted)" },
            SelectedIndex = c.Tls switch { "explicit" => 1, "implicit" => 2, "none" => 3, _ => 0 },
        };
        EasyApp.Theme.AccessibleName.Label(_tls, "Encryption (FTP)");
        tlsPanel.Children.Add(_tls);
        _tlsWarn = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0),
            Text = "Plain FTP sends your password and files unencrypted. Anyone on the network path can read them. You will be asked to confirm each session.",
        };
        _tlsWarn.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        tlsPanel.Children.Add(_tlsWarn);
        form.Children.Add(_tlsRow = tlsPanel);

        _start = Field("START FOLDER ON THE SERVER", c.StartFolder);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(Btn("Cancel", (_, _) => { DialogResult = false; }));
        buttons.Children.Add(Btn("Save", (_, _) => Save(), primary: true));

        var body = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);
        body.Children.Add(scroll);
        SetBody(body);

        _proto.SelectionChanged += (_, _) =>
        {
            // Switch the default port with the protocol, unless the user typed another one.
            if (_port.Text is "21" or "22" or "990") _port.Text = _proto.SelectedIndex == 0 ? "22" : _tls.SelectedIndex == 2 ? "990" : "21";
            UpdateVisibility();
        };
        _tls.SelectionChanged += (_, _) =>
        {
            if (_port.Text is "21" or "990") _port.Text = _tls.SelectedIndex == 2 ? "990" : "21";
            UpdateVisibility();
        };
        _key.TextChanged += (_, _) => UpdateVisibility();
        UpdateVisibility();
        Loaded += (_, _) => (_name.Text.Length == 0 ? _name : _host).Focus();
    }

    private void UpdateVisibility()
    {
        bool sftp = _proto.SelectedIndex == 0;
        _keyRow.Visibility = sftp ? Visibility.Visible : Visibility.Collapsed;
        _tlsRow.Visibility = sftp ? Visibility.Collapsed : Visibility.Visible;
        _tlsWarn.Visibility = _tls.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        _secretLabel.Text = sftp && _key.Text.Trim().Length > 0 ? "KEY PASSPHRASE (IF THE KEY HAS ONE)" : "PASSWORD";
        EasyApp.Theme.AccessibleName.Label(_secret, _secretLabel.Text);
    }

    private void BrowseKey()
    {
        var d = new OpenFileDialog
        {
            Title = "Private key file",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"),
            Filter = "All files|*.*",
        };
        if (d.ShowDialog(this) == true) _key.Text = d.FileName;
    }

    private void Save()
    {
        string host = _host.Text.Trim();
        if (host.Length == 0 || host.Contains('/') || host.Contains('@') || host.Contains(' ')) { Dialogs.Info(this, "SERVER", "Type the server name or address only, e.g. files.example.com.", error: true); return; }
        if (!int.TryParse(_port.Text.Trim(), out int port) || port is <= 0 or > 65535) { Dialogs.Info(this, "PORT", "The port is a number from 1 to 65535.", error: true); return; }
        if (_user.Text.Trim().Length == 0) { Dialogs.Info(this, "USER NAME", "Type the user name for this server.", error: true); return; }
        string proto = _proto.SelectedIndex == 0 ? "sftp" : "ftp";
        string key = proto == "sftp" ? _key.Text.Trim() : "";
        if (key.Length > 0 && !File.Exists(key)) { Dialogs.Info(this, "KEY FILE", "That key file does not exist.", error: true); return; }
        string tls = _tls.SelectedIndex switch { 1 => "explicit", 2 => "implicit", 3 => "none", _ => "auto" };
        if (proto == "ftp" && tls == "none" &&
            !Dialogs.Confirm(this, "PLAIN FTP", "Save this as an unencrypted FTP connection? Your password and files will cross the network in plain text.", "Save anyway", destructive: true))
            return;
        if (_secret.Password.Length * 2 > CredentialStore.MaxSecretBytes) { Dialogs.Info(this, "PASSWORD", "That password is too long to store.", error: true); return; }

        // Another server (or protocol) means the trusted host key / certificate no longer apply.
        bool sameServer = proto == _c.Protocol && port == _c.Port && string.Equals(host, _c.Host, StringComparison.OrdinalIgnoreCase);
        if (!sameServer) { _c.HostKey = ""; _c.TrustedCert = ""; }
        _c.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : $"{_user.Text.Trim()}@{host}";
        _c.Protocol = proto;
        _c.Host = host;
        _c.Port = port;
        _c.User = _user.Text.Trim();
        _c.KeyFile = key;
        _c.Tls = tls;
        _c.SavePassword = _save.IsChecked == true;
        _c.StartFolder = RemotePath.Normalize(_start.Text);
        Secret = _secret.Password.Length > 0 ? _secret.Password : null;
        _secret.Clear();
        DialogResult = true;
    }
}

/// <summary>Asks for a password or key passphrase (never echoed).</summary>
public sealed class SecretPrompt : ToolWindow
{
    private readonly PasswordBox _box = new();
    public string? Value { get; private set; }

    public SecretPrompt(Window? owner, string title, string message, string? problem) : base(title, 460, 300)
    {
        if (owner != null && owner.IsVisible) Owner = owner; else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.Height;
        var sp = new StackPanel();
        if (problem != null)
        {
            var p = new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            p.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
            sp.Children.Add(p);
        }
        sp.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        // Screen readers: the prompt is the field's name, and why it is asked again (wrong password…) its help text.
        EasyApp.Theme.AccessibleName.Label(_box, message);
        if (problem != null) System.Windows.Automation.AutomationProperties.SetHelpText(_box, problem);
        sp.Children.Add(_box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(Btn("Cancel", (_, _) => DialogResult = false));
        buttons.Children.Add(Btn("Connect", (_, _) => Ok(), primary: true));
        sp.Children.Add(buttons);
        SetBody(sp);
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Ok(); };
        Loaded += (_, _) => _box.Focus();
    }

    private void Ok()
    {
        Value = _box.Password;
        _box.Clear();
        DialogResult = true;
    }
}

/// <summary>The questions RemoteService asks, as dialogs (called on the UI thread).</summary>
public sealed class RemotePrompts : IRemotePrompts
{
    public static readonly RemotePrompts Instance = new();

    public string? AskSecret(RemoteConnection c, bool passphrase, string? problem)
    {
        var d = new SecretPrompt(Dialogs.Owner, passphrase ? "Key passphrase" : "Password",
            passphrase ? $"Passphrase for the key {Path.GetFileName(c.KeyFile)} ({c.Name})" : $"Password for {c.User}@{c.Host} ({c.Name})", problem);
        return d.ShowDialog() == true ? d.Value : null;
    }

    public bool TrustHostKey(RemoteConnection c, string key) =>
        Dialogs.Confirm(Dialogs.Owner, "TRUST THIS SERVER?",
            $"This is the first connection to {c.Host}:{c.Port}. Check that the host key below matches the one the server's owner gave you. " +
            "If it does not, cancel: someone could be pretending to be the server.",
            "Trust and connect", detail: key);

    public void HostKeyChanged(RemoteConnection c, HostKeyChangedException e) =>
        Dialogs.Info(Dialogs.Owner, "HOST KEY CHANGED",
            $"{c.Host} sent a different host key than the one you trusted. EasyFile did not connect. This can mean someone is intercepting the connection. " +
            "If the server's owner confirms the key really changed, edit the connection to forget the old key.",
            $"Trusted: {e.Expected}\nReceived: {e.Got}", error: true);

    public bool TrustCertificate(RemoteConnection c, CertificateUntrustedException e) =>
        Dialogs.Confirm(Dialogs.Owner, "UNTRUSTED CERTIFICATE",
            $"Windows does not trust the FTPS certificate of {c.Host} ({e.Problem}). Only trust it if you know this server uses its own (self-signed) certificate. " +
            "It is remembered for this connection.",
            "Trust this certificate", destructive: true,
            detail: $"Subject: {e.Subject}\nIssuer: {e.Issuer}\nSHA-256: {e.Hash}");

    public bool AllowPlainFtp(RemoteConnection c, bool serverHasNoTls) =>
        Dialogs.Confirm(Dialogs.Owner, "NOT ENCRYPTED",
            (serverHasNoTls ? $"{c.Host} does not support encryption (FTPS). " : $"{c.Name} is set to plain FTP. ") +
            "Your user name, password and every file would cross the network in plain text, readable by anyone on the way. " +
            "Use SFTP or FTPS if the server offers it. Connect anyway for this session?",
            "Connect without encryption", destructive: true);
}
