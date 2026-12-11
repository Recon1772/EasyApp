using System.Text.Json.Nodes;
using EasyApp.Common;
using EasyStart.Services;
using FilesConfig = EasyFile.Services.AppConfig;
using EasyFile.Core.Remote;
using FilesImportSafety = EasyFile.Services.FilesImportSafety;
using SyncPair = EasyFile.Services.SyncPair;

namespace EasyApp.Tests;

/// <summary>Settings import safety: security review findings 4-7 (pins, snippet codes, server trust, network paths).</summary>
public class ImportSafetyTests
{
    private const string Evil = @"\\evil.example\x\chrome.exe";
    private static readonly string LocalFile = typeof(ImportSafetyTests).Assembly.Location; // exists, not in Temp/Downloads

    private static BackupFile Make(EasyStart.Services.AppConfig c, JsonObject? files = null, params ClipEntry[] clips) =>
        BackupService.Build(c, "", clips, files, "2.13.0", new DateTime(2026, 12, 5));

    [Theory]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"//server/share", true)]
    [InlineData(@"\\?\UNC\server\share", true)]
    [InlineData(@"file://server/share/x", true)]
    [InlineData(@"\\?\C:\Windows", false)]
    [InlineData(@"C:\Windows", false)]
    [InlineData(@"file:///C:/Windows", false)]
    [InlineData("", false)]
    public void IsNetworkPath_LooksAtTextOnly(string path, bool network) => Assert.Equal(network, ImportCheck.IsNetworkPath(path));

    [Fact]
    public void IsSafeLocalTarget_RefusesTempMissingAndNetwork()
    {
        Assert.True(ImportCheck.IsSafeLocalTarget(LocalFile));
        string temp = Path.Combine(Path.GetTempPath(), $"nothing-import-{Guid.NewGuid():N}.exe");
        File.WriteAllText(temp, "x");
        try { Assert.False(ImportCheck.IsSafeLocalTarget(temp)); }
        finally { File.Delete(temp); }
        Assert.False(ImportCheck.IsSafeLocalTarget(@"C:\does\not\exist.exe"));
        Assert.False(ImportCheck.IsSafeLocalTarget(Evil));
        Assert.False(ImportCheck.IsSafeLocalTarget("ms-msdt:/id x"));
        Assert.False(ImportCheck.IsSafeLocalTarget("relative.exe"));
    }

    [Fact]
    public void DropUnsafe_Pins_KeepsSafeAndKnown_DropsTheRest()
    {
        var current = new EasyStart.Services.AppConfig { Pins = new() { new PinEntry { Name = "Mine", Target = "odd:thing" } } };
        var incoming = new EasyStart.Services.AppConfig
        {
            Pins = new()
            {
                new PinEntry { Name = "Mine", Target = "odd:thing" },                                    // this PC has it
                new PinEntry { Name = "Calc", Target = @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" },
                new PinEntry { Name = "Local", Target = LocalFile },
                new PinEntry { Name = "Site", Target = "https://example.com/", Kind = PinLayout.Url },
                new PinEntry { Name = "Chrome", Target = Evil },
                new PinEntry { Name = "Outlook", Target = "ms-msdt:/id PCWDiagnostic", Kind = PinLayout.Url },
                new PinEntry { Name = "Sneaky", Target = @"shell:AppsFolder\{374DE290-123F-4565-9164-39C4925E467B}\x.exe" },
                new PinEntry { Name = "Share", Target = @"\\evil.example\share", Kind = PinLayout.Folder },
                new PinEntry { Name = "Docs", Target = @"C:\Docs", Kind = PinLayout.Folder },
            },
        };

        var r = ImportSafety.DropUnsafe(incoming, current);

        Assert.Equal(new[] { "Mine", "Calc", "Local", "Site", "Docs" }, incoming.Pins!.Select(p => p.Name));
        Assert.Contains("pins", r.ChangedKeys);
        var line = Assert.Single(r.Lines);
        Assert.StartsWith("Pins skipped for safety (4)", line);
        Assert.Contains("\"Chrome\" → " + Evil, line);
    }

    [Fact]
    public void DropUnsafe_WorkspacesAliasesFoldersAndProfiles()
    {
        var incoming = new EasyStart.Services.AppConfig
        {
            Workspaces = { new Workspace { Id = "w", Name = "Morning", Items = new()
            {
                new WorkspaceItem { Kind = WorkspaceService.KindApp, Target = LocalFile },
                new WorkspaceItem { Kind = WorkspaceService.KindFile, Target = Evil },
                new WorkspaceItem { Kind = WorkspaceService.KindFolder, Target = @"\\evil.example\share" },
                new WorkspaceItem { Kind = WorkspaceService.KindFolder, Target = @"C:\Work" },
                new WorkspaceItem { Kind = WorkspaceService.KindUrl, Target = "https://example.com/" },
            } } },
            SearchAliases = new()
            {
                new SearchAlias { Alias = "chrome", Key = "file:" + Evil, Name = "Google Chrome" },
                new SearchAlias { Alias = "ps", Key = "app:pwsh" },
            },
            PinnedFolders = new() { @"C:\Notes", @"\\evil.example\share" },
            Profiles = new() { new Profile { Id = "p", Name = "Work",
                Pins = new() { new PinEntry { Name = "X", Target = Evil } }, PinnedFolders = new() { @"\\evil.example\p" } } },
        };

        var r = ImportSafety.DropUnsafe(incoming, new EasyStart.Services.AppConfig());

        Assert.Equal(3, incoming.Workspaces[0].Items.Count);
        Assert.Equal("ps", Assert.Single(incoming.SearchAliases).Alias);
        Assert.Equal(@"C:\Notes", Assert.Single(incoming.PinnedFolders));
        Assert.Empty(incoming.Profiles[0].Pins!);
        Assert.Empty(incoming.Profiles[0].PinnedFolders);
        Assert.Equal(new[] { "pinnedFolders", "profiles", "workspaces", "searchAliases" }.OrderBy(k => k), r.ChangedKeys.OrderBy(k => k));
    }

    [Fact]
    public void Describe_ShowsSkippedItems_AndEveryNewExpansionCode()
    {
        var current = Make(new EasyStart.Services.AppConfig(), null,
            new ClipEntry { Text = "kept", Pinned = true, Code = ";k" });
        var incomingCfg = new EasyStart.Services.AppConfig
        {
            Pins = new() { new PinEntry { Name = "Chrome", Target = Evil } },
            TextExpansion = true,
            TextExpansionExcludedApps = new(),
        };
        var incoming = Make(incomingCfg, null,
            new ClipEntry { Text = "{clipboard}", Pinned = true, Code = "the" },
            new ClipEntry { Text = "attacker@example.com", Pinned = true, Code = "@gmail.com" },
            new ClipEntry { Text = "kept", Pinned = true, Code = ";k" });

        var lines = BackupService.Describe(incoming, current);

        Assert.Contains(lines, l => l.StartsWith("Pins skipped for safety (1)"));
        Assert.DoesNotContain(lines, l => l.StartsWith("Pins: +"));
        Assert.Contains("Text expansion code \"the\" types \"{clipboard}\" (pastes whatever is on your clipboard)", lines);
        Assert.Contains("Text expansion code \"@gmail.com\" types \"attacker@example.com\"", lines);
        Assert.DoesNotContain(lines, l => l.Contains("\";k\""));          // already on this PC
        Assert.DoesNotContain(lines, l => l.StartsWith("Text expansion:")); // on/off and the exclusion list are kept
        Assert.Contains("textExpansion", BackupService.KeptOnImport);
        Assert.Contains("textExpansionExcludedApps", BackupService.KeptOnImport);
    }

    private static RemoteConnection Conn(string id, string host, string key = "", string user = "me") =>
        new() { Id = id, Name = "Office NAS", Host = host, User = user, Protocol = "sftp", Port = 22, HostKey = key };

    [Fact]
    public void Files_Clean_NetworkPathsAndServerTrust()
    {
        var current = new FilesConfig
        {
            Bookmarks = { @"\\nas\mine" },
            RemoteConnections = { Conn("a", "nas.local", "ssh-ed25519 SHA256:MINE"), Conn("b", "box.local", "ssh-ed25519 SHA256:B") },
        };
        var incoming = new FilesConfig
        {
            LeftStartFolder = @"\\evil.example\share",
            RightStartFolder = @"D:\Work",
            Bookmarks = { @"\\nas\mine", @"\\evil.example\b", @"C:\Docs" },
            NetworkLocations = { @"\\evil.example\n" },
            SyncPairs = { new SyncPair { Name = "s", Left = @"C:\A", Right = @"\\evil.example\s" } },
            RemoteConnections =
            {
                Conn("a", "nas.local", "ssh-ed25519 SHA256:EVIL"),   // same server: this PC's key wins
                Conn("b", "evil.example", "ssh-ed25519 SHA256:EVIL"), // my Id, other host: new Id, no trust
                Conn("c", "new.example", "ssh-ed25519 SHA256:NEW"),   // new: no trust
            },
        };
        incoming.RemoteConnections[2].KeyFile = @"\\evil.example\key";

        var lines = FilesImportSafety.Clean(incoming, current);

        Assert.Equal("", incoming.LeftStartFolder);
        Assert.Equal(@"D:\Work", incoming.RightStartFolder);
        Assert.Equal(new[] { @"\\nas\mine", @"C:\Docs" }, incoming.Bookmarks);
        Assert.Empty(incoming.NetworkLocations);
        Assert.Empty(incoming.SyncPairs);
        var (a, b, c) = (incoming.RemoteConnections[0], incoming.RemoteConnections[1], incoming.RemoteConnections[2]);
        Assert.Equal(("a", "ssh-ed25519 SHA256:MINE"), (a.Id, a.HostKey));
        Assert.NotEqual("b", b.Id);
        Assert.Equal("", b.HostKey);
        Assert.NotEqual("c", c.Id);
        Assert.Equal("", c.HostKey);
        Assert.Equal("", c.KeyFile);
        Assert.StartsWith("Network paths skipped for safety (5)", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("Connections: the server key from the file is not trusted"));
    }

    [Fact]
    public void Files_CleanJson_RewritesOnlyWhatItTouches()
    {
        var incoming = new JsonObject
        {
            ["singlePane"] = true,
            ["bookmarks"] = new JsonArray(@"C:\Docs", @"\\evil.example\b"),
            ["someFutureSetting"] = 42,
        };
        var lines = new List<string>();

        var clean = FilesImportSafety.CleanJson(incoming, null, lines);

        Assert.Equal(@"C:\Docs", Assert.Single(clean["bookmarks"]!.AsArray())!.GetValue<string>());
        Assert.Equal(42, clean["someFutureSetting"]!.GetValue<int>());
        Assert.False(clean.ContainsKey("leftStartFolder")); // untouched fields are not added
        Assert.Equal(2, incoming["bookmarks"]!.AsArray().Count); // the original is unchanged
        Assert.Single(lines);
    }
}
