using EasyFile.Core.Operations;
using EasyFile.Core.Remote;

namespace EasyApp.Tests;

/// <summary>An in-memory server. DropAfter makes the next transfer fail part-way, like a pulled cable.</summary>
internal sealed class FakeRemote : RemoteClient
{
    public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
    public readonly HashSet<string> Dirs = new(StringComparer.Ordinal) { "/" };
    public long? DropAfter;
    /// <summary>Like many FTP servers: a rename onto an existing name silently replaces it.</summary>
    public bool RenameOverwrites;
    private bool _connected = true;

    public FakeRemote() : base(new RemoteConnection { Host = "fake", User = "me" }) { }
    public override bool IsConnected => _connected;
    public override bool IsEncrypted => true;
    public override void Connect(string? secret, bool allowPlain) { }

    private void Alive() { if (!_connected) throw new IOException("Connection reset."); }

    public override List<RemoteEntry> List(string path)
    {
        Alive();
        string prefix = path.TrimEnd('/') + "/";
        bool Direct(string p) => p.StartsWith(prefix, StringComparison.Ordinal) && p.Length > prefix.Length && !p[prefix.Length..].Contains('/');
        return Dirs.Where(Direct).Select(d => new RemoteEntry(RemotePath.Name(d), true, false, -1, DateTime.Now))
            .Concat(Files.Keys.Where(Direct).Select(f => new RemoteEntry(RemotePath.Name(f), false, false, Files[f].Length, new DateTime(2024, 1, 2)))).ToList();
    }

    public override void Download(string path, Stream to, Action<long> progress)
    {
        Alive();
        var data = Files[path];
        long n = DropAfter is { } d ? Math.Min(d, data.Length) : data.Length;
        to.Write(data, 0, (int)n);
        progress(n);
        if (n < data.Length) { _connected = false; throw new IOException("Connection reset."); }
    }

    public override void Upload(Stream from, string path, Action<long> progress)
    {
        Alive();
        var ms = new MemoryStream();
        from.CopyTo(ms);
        var data = ms.ToArray();
        long n = DropAfter is { } d ? Math.Min(d, data.Length) : data.Length;
        Files[path] = data[..(int)n];
        progress(n);
        if (n < data.Length) { _connected = false; throw new IOException("Connection reset."); }
    }

    /// <summary>Replace like FtpRemote: through a backup name (the real client code).</summary>
    public bool ReplaceViaBackupName;
    /// <summary>A rename that fails, e.g. the connection hiccups at the worst moment.</summary>
    public Func<string, string, bool> FailRename = (_, _) => false;
    /// <summary>Folders that are Windows junctions the server reports as plain folders: remove-folder drops only the link.</summary>
    public readonly HashSet<string> Junctions = new(StringComparer.Ordinal);

    public override void Rename(string from, string to, bool replace)
    {
        Alive();
        if (replace && ReplaceViaBackupName && Files.ContainsKey(to))
        {
            ReplaceViaBackup(from, to, p => Files.ContainsKey(p) || Dirs.Contains(p), (a, b) => Rename(a, b, false));
            return;
        }
        if (FailRename(from, to)) throw new IOException("rename failed");
        if (Files.ContainsKey(to) && !replace && !RenameOverwrites) throw new IOException("exists");
        Files[to] = Files[from];
        Files.Remove(from);
    }

    public override void DeleteFile(string path) { Alive(); if (Dirs.Contains(path)) throw new IOException("is a folder"); Files.Remove(path); }
    /// <summary>What the server says when asked whether a folder is a link (default: sure it isn't).</summary>
    public Func<string, bool?> LinkCheck = _ => false;
    public override bool? IsLink(string path) { Alive(); return LinkCheck(path); }
    public override void DeleteDirectory(string path)
    {
        Alive();
        if (Junctions.Remove(path)) { Dirs.Remove(path); return; } // the target's files stay
        if (List(path).Count > 0) throw new IOException("not empty");
        Dirs.Remove(path);
    }
    public override void CreateDirectory(string path) { Alive(); Dirs.Add(path); }
    public override void Dispose() { _connected = false; }
}

public class RemoteTests
{
    private static FileJob Run(FileJob job)
    {
        var q = new FileOperationQueue(1);
        var done = new ManualResetEventSlim();
        job.Finished += _ => done.Set();
        q.Enqueue(job);
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)));
        return job;
    }

    [Fact]
    public void Urls_round_trip_and_match_saved_connections()
    {
        var c = new RemoteConnection { Protocol = "sftp", Host = "files.example.com", Port = 2222, User = "me@corp" };
        string url = RemoteUrl.Format(c, "/home/me/My Files");
        Assert.Equal("sftp://me%40corp@files.example.com:2222/home/me/My Files", url);
        Assert.True(RemoteUrl.TryParse(url, out var proto, out var user, out var host, out var port, out var path));
        Assert.Equal(("sftp", "me@corp", "files.example.com", 2222, "/home/me/My Files"), (proto, user, host, port, path));
        Assert.Same(c, RemoteUrl.Find(new[] { c }, url, out var p2));
        Assert.Equal("/home/me/My Files", p2);
        Assert.Null(RemoteUrl.Find(new[] { c }, "sftp://other@files.example.com:2222/", out _));
        Assert.Null(RemoteUrl.Find(new[] { c }, "ftp://me%40corp@files.example.com:2222/", out _));
        Assert.True(RemoteUrl.TryParse("ftp://u@h", out _, out _, out _, out int defPort, out var root));
        Assert.Equal((21, "/"), (defPort, root));
        Assert.False(RemoteUrl.IsRemote(@"C:\x"));
    }

    [Fact]
    public void Remote_paths_normalise_and_walk_up()
    {
        Assert.Equal("/a/b", RemotePath.Normalize("a//b/"));
        Assert.Equal("/", RemotePath.Normalize(""));
        Assert.Equal("/a", RemotePath.Parent("/a/b"));
        Assert.Equal("/", RemotePath.Parent("/a"));
        Assert.Null(RemotePath.Parent("/"));
        Assert.Equal("b", RemotePath.Name("/a/b"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData(@"..\evil")]
    [InlineData(@"C:\x")]
    [InlineData("con")]
    public void Hostile_names_from_a_server_are_refused(string name) => Assert.False(RemotePath.IsSafeName(name, out _));

    [Fact]
    public void Config_holds_no_secret_fields()
    {
        // Passwords must only ever live in Credential Manager, never in config.json or its export.
        var names = typeof(RemoteConnection).GetProperties().Select(p => p.Name.ToLowerInvariant()).ToList();
        Assert.DoesNotContain(names, n => n.Contains("password") && n != "savepassword" || n.Contains("passphrase") || n.Contains("secret"));
        string json = System.Text.Json.JsonSerializer.Serialize(new RemoteConnection { Host = "h", User = "u" }, EasyFile.Services.ConfigService.Json);
        Assert.DoesNotContain("credentialTarget", json);
        Assert.DoesNotContain("startUrl", json);
        var c = new RemoteConnection { Protocol = "weird", Tls = "x", Port = 0, StartFolder = "a\\b" };
        c.Sanitize();
        Assert.Equal(("sftp", "auto", 22, "/a/b"), (c.Protocol, c.Tls, c.Port, c.StartFolder));
    }

    [Fact]
    public void Credential_store_round_trip()
    {
        string target = "EasyFile/test/" + Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(CredentialStore.Read(target));
            CredentialStore.Write(target, "me", "pä$$ wörd");
            Assert.Equal("pä$$ wörd", CredentialStore.Read(target));
            CredentialStore.Write(target, "me", "second");
            Assert.Equal("second", CredentialStore.Read(target));
        }
        finally { CredentialStore.Delete(target); }
        Assert.Null(CredentialStore.Read(target));
        Assert.False(CredentialStore.Delete(target));
    }

    [Fact]
    public void Download_copies_a_folder_tree()
    {
        using var t = new TempDir();
        var srv = new FakeRemote();
        srv.Dirs.Add("/docs"); srv.Dirs.Add("/docs/sub");
        srv.Files["/docs/a.txt"] = "hello"u8.ToArray();
        srv.Files["/docs/sub/b.bin"] = new byte[1000];
        var job = Run(RemoteJobs.Download(srv, new[] { new RemoteItem("/docs", true, false, -1, DateTime.Now) }, t.Path, new FixedResolver(ConflictChoice.Skip)));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(t.Path, "docs", "a.txt")));
        Assert.Equal(1000, new FileInfo(Path.Combine(t.Path, "docs", "sub", "b.bin")).Length);
        Assert.Equal(new DateTime(2024, 1, 2), File.GetLastWriteTime(Path.Combine(t.Path, "docs", "a.txt")));
        Assert.Empty(Directory.GetFiles(t.Path, "*" + RemoteJobs.PartSuffix, SearchOption.AllDirectories));
        Assert.False(srv.IsConnected); // the job closes its connection
    }

    [Fact]
    public void Dropped_download_leaves_no_partial_file_and_keeps_the_old_one()
    {
        using var t = new TempDir();
        File.WriteAllText(Path.Combine(t.Path, "big.bin"), "old version");
        var srv = new FakeRemote { DropAfter = 300 };
        srv.Files["/big.bin"] = new byte[1000];
        srv.Files["/later.txt"] = new byte[10];
        var items = new[] { new RemoteItem("/big.bin", false, false, 1000, DateTime.Now), new RemoteItem("/later.txt", false, false, 10, DateTime.Now) };
        var job = Run(RemoteJobs.Download(srv, items, t.Path, new FixedResolver(ConflictChoice.Replace)));
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Equal("old version", File.ReadAllText(Path.Combine(t.Path, "big.bin")));
        Assert.Empty(Directory.GetFiles(t.Path, "*" + RemoteJobs.PartSuffix));
        Assert.False(File.Exists(Path.Combine(t.Path, "later.txt"))); // stops after the drop, no retries
        Assert.Contains(job.Errors, e => e.Message.Contains("connection was lost"));
    }

    [Fact]
    public void Download_refuses_names_that_escape_the_target_folder()
    {
        using var t = new TempDir();
        var srv = new FakeRemote();
        srv.Files["/.."] = new byte[1];
        var job = Run(RemoteJobs.Download(srv, new[] { new RemoteItem("/..", false, false, 1, DateTime.Now) }, Path.Combine(t.Path, "in"), new FixedResolver(ConflictChoice.Replace)));
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Empty(Directory.GetFiles(t.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Upload_writes_a_part_file_then_renames_it()
    {
        using var t = new TempDir();
        string dir = Path.Combine(t.Path, "site");
        Directory.CreateDirectory(Path.Combine(dir, "css"));
        File.WriteAllText(Path.Combine(dir, "index.html"), "<p>");
        File.WriteAllText(Path.Combine(dir, "css", "a.css"), "b{}");
        var srv = new FakeRemote();
        srv.Dirs.Add("/www");
        var job = Run(RemoteJobs.Upload(srv, new[] { dir }, "/www", new FixedResolver(ConflictChoice.Skip)));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Contains("/www/site/css", srv.Dirs);
        Assert.Equal("<p>"u8.ToArray(), srv.Files["/www/site/index.html"]);
        Assert.Equal("b{}"u8.ToArray(), srv.Files["/www/site/css/a.css"]);
        Assert.DoesNotContain(srv.Files.Keys, k => k.EndsWith(RemoteJobs.PartSuffix));
    }

    [Fact]
    public void Dropped_upload_never_touches_the_real_name()
    {
        using var t = new TempDir();
        string f = Path.Combine(t.Path, "report.pdf");
        File.WriteAllBytes(f, new byte[5000]);
        var srv = new FakeRemote { DropAfter = 1000 };
        srv.Files["/report.pdf"] = "previous"u8.ToArray();
        var job = Run(RemoteJobs.Upload(srv, new[] { f }, "/", new FixedResolver(ConflictChoice.Replace)));
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Equal("previous"u8.ToArray(), srv.Files["/report.pdf"]);
        Assert.Contains(job.Errors, e => e.Message.Contains("connection was lost"));
    }

    [Fact]
    public void Upload_keep_both_picks_a_free_name()
    {
        using var t = new TempDir();
        string f = Path.Combine(t.Path, "a.txt");
        File.WriteAllText(f, "new");
        var srv = new FakeRemote();
        srv.Files["/a.txt"] = "old"u8.ToArray();
        srv.Files["/a (2).txt"] = "older"u8.ToArray();
        Run(RemoteJobs.Upload(srv, new[] { f }, "/", new FixedResolver(ConflictChoice.KeepBoth)));
        Assert.Equal("new"u8.ToArray(), srv.Files["/a (3).txt"]);
        Assert.Equal("old"u8.ToArray(), srv.Files["/a.txt"]);
    }

    [Fact]
    public void Delete_removes_contents_before_folders_and_never_follows_links()
    {
        var srv = new FakeRemote();
        srv.Dirs.Add("/old"); srv.Dirs.Add("/old/deep");
        srv.Files["/old/deep/x"] = new byte[1];
        srv.Files["/keep"] = new byte[1];
        var job = Run(RemoteJobs.Delete(srv, new[]
        {
            new RemoteItem("/old", true, false, -1, DateTime.Now),
            new RemoteItem("/linked", true, true, -1, DateTime.Now), // a link: removed itself, its target is not listed
        }));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.DoesNotContain("/old", srv.Dirs);
        Assert.True(srv.Files.ContainsKey("/keep"));
    }

    private sealed class Answers(ConflictChoice caseClash, ConflictChoice unsureLinks) : IRemoteQuestions
    {
        public List<string> Asked { get; } = new();
        public ConflictChoice CaseClash(IReadOnlyList<string> p, CancellationToken ct) { Asked.AddRange(p); return caseClash; }
        public ConflictChoice UnsureLinks(IReadOnlyList<string> p, CancellationToken ct) { Asked.AddRange(p); return unsureLinks; }
    }

    [Fact]
    public void Download_replace_sends_the_old_file_to_the_bin_and_undo_brings_it_back()
    {
        using var t = new TempDir();
        string local = Path.Combine(t.Path, "in", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        File.WriteAllText(local, "old");
        var bin = new FakeRecycleBin(Path.Combine(t.Path, "bin"));
        var srv = new FakeRemote();
        srv.Files["/a.txt"] = "new"u8.ToArray();
        srv.Files["/b.txt"] = "fresh"u8.ToArray();
        var items = new[] { new RemoteItem("/a.txt", false, false, 3, DateTime.Now), new RemoteItem("/b.txt", false, false, 5, DateTime.Now) };
        var job = Run(RemoteJobs.Download(srv, items, Path.Combine(t.Path, "in"), new FixedResolver(ConflictChoice.Replace), bin: bin));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("new", File.ReadAllText(local));
        Assert.Equal(1, bin.Count);
        Assert.Empty(Directory.GetFiles(Path.Combine(t.Path, "in"), "*" + RemoteJobs.PartSuffix));

        var fs = new EasyFile.Core.IO.RealFileSystem(bin);
        Assert.NotNull(job.UndoEntry);
        job.UndoEntry!.Undo(fs);
        Assert.Equal("old", File.ReadAllText(local));
        Assert.False(File.Exists(Path.Combine(t.Path, "in", "b.txt"))); // the new download went to the bin
    }

    [Fact]
    public void Download_asks_about_names_that_differ_only_in_case_and_keeps_both()
    {
        using var t = new TempDir();
        var srv = new FakeRemote();
        srv.Dirs.Add("/d");
        srv.Files["/d/Readme.txt"] = "one"u8.ToArray();
        srv.Files["/d/README.txt"] = "two"u8.ToArray();
        var ask = new Answers(ConflictChoice.KeepBoth, ConflictChoice.Cancel);
        // "apply to all: Replace" must not turn the clash into a silent overwrite
        var job = Run(RemoteJobs.Download(srv, new[] { new RemoteItem("/d", true, false, -1, DateTime.Now) }, t.Path,
            new FixedResolver(ConflictChoice.Replace), ask, new FakeRecycleBin(Path.Combine(t.Path, "bin"))));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Single(ask.Asked);
        var texts = Directory.GetFiles(Path.Combine(t.Path, "d")).Select(File.ReadAllText).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "one", "two" }, texts);
    }

    [Fact]
    public void Download_case_clash_can_skip_the_extra_ones_or_cancel()
    {
        using var t = new TempDir();
        var srv = new FakeRemote();
        srv.Dirs.Add("/Docs"); srv.Dirs.Add("/docs");
        srv.Files["/Docs/a.txt"] = "first"u8.ToArray();
        srv.Files["/docs/a.txt"] = "second"u8.ToArray();
        var items = new[] { new RemoteItem("/Docs", true, false, -1, DateTime.Now), new RemoteItem("/docs", true, false, -1, DateTime.Now) };

        var skip = Run(RemoteJobs.Download(srv, items, Path.Combine(t.Path, "s"), new FixedResolver(ConflictChoice.Replace), new Answers(ConflictChoice.Skip, ConflictChoice.Skip)));
        Assert.Equal("first", File.ReadAllText(Path.Combine(t.Path, "s", "Docs", "a.txt")));
        Assert.Single(Directory.GetFiles(Path.Combine(t.Path, "s"), "*", SearchOption.AllDirectories));
        Assert.Contains(skip.Errors, e => e.Message.Contains("letter case"));

        var srv2 = new FakeRemote();
        foreach (var d in srv.Dirs) srv2.Dirs.Add(d);
        foreach (var f in srv.Files) srv2.Files[f.Key] = f.Value;
        var cancel = Run(RemoteJobs.Download(srv2, items, Path.Combine(t.Path, "c"), new FixedResolver(ConflictChoice.Replace), new Answers(ConflictChoice.Cancel, ConflictChoice.Skip)));
        Assert.Equal(JobStatus.Cancelled, cancel.Status);
        Assert.False(Directory.Exists(Path.Combine(t.Path, "c", "Docs")));
    }

    [Fact]
    public void Delete_asks_about_folders_the_server_cannot_vouch_for_and_keeps_their_contents()
    {
        var srv = new FakeRemote();
        srv.Dirs.Add("/site"); srv.Dirs.Add("/site/maybe-link");
        srv.Files["/site/maybe-link/precious.txt"] = new byte[1];
        srv.Files["/site/page.html"] = new byte[1];
        srv.LinkCheck = p => p == "/site/maybe-link" ? null : false;
        var ask = new Answers(ConflictChoice.KeepBoth, ConflictChoice.Skip);
        var job = Run(RemoteJobs.Delete(srv, new[] { new RemoteItem("/site", true, false, -1, DateTime.Now) }, ask));
        Assert.Equal(new[] { "/site/maybe-link" }, ask.Asked);
        Assert.True(srv.Files.ContainsKey("/site/maybe-link/precious.txt")); // never opened, never emptied
        Assert.False(srv.Files.ContainsKey("/site/page.html"));
        Assert.Contains(job.Errors, e => e.Message.Contains("could not say whether this folder is a link"));
    }

    [Fact]
    public void Delete_of_an_unsure_folder_deletes_everything_only_when_chosen()
    {
        var srv = new FakeRemote();
        srv.Dirs.Add("/x"); srv.Dirs.Add("/x/sub");
        srv.Files["/x/sub/f"] = new byte[1];
        srv.LinkCheck = _ => null;
        var job = Run(RemoteJobs.Delete(srv, new[] { new RemoteItem("/x", true, false, -1, DateTime.Now) }, new Answers(ConflictChoice.KeepBoth, ConflictChoice.Replace)));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.DoesNotContain("/x", srv.Dirs);
        Assert.Empty(srv.Files);
    }

    [Fact]
    public void Delete_removes_a_folder_the_server_reports_as_a_link_without_opening_it()
    {
        var srv = new FakeRemote();
        srv.Dirs.Add("/l");
        srv.Files["/l/target-file"] = new byte[1];
        srv.LinkCheck = p => p == "/l";
        var job = Run(RemoteJobs.Delete(srv, new[] { new RemoteItem("/l", true, false, -1, DateTime.Now) }));
        Assert.True(srv.Files.ContainsKey("/l/target-file"));
        Assert.Contains(job.Errors, e => e.Message.Contains("is a folder")); // removed as a link: DeleteFile, never emptied
    }

    [Fact]
    public void Delete_removes_a_junction_the_server_calls_a_folder_without_emptying_its_target()
    {
        var srv = new FakeRemote(); // LinkCheck says "sure, not a link", like a Windows SFTP server's lstat on a junction
        srv.Dirs.Add("/site"); srv.Dirs.Add("/site/sub"); srv.Dirs.Add("/site/j");
        srv.Junctions.Add("/site/j");
        srv.Files["/site/j/precious.txt"] = new byte[1]; // really in the junction's target
        srv.Files["/site/sub/page.html"] = new byte[1];
        var job = Run(RemoteJobs.Delete(srv, new[] { new RemoteItem("/site", true, false, -1, DateTime.Now) }));
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.True(srv.Files.ContainsKey("/site/j/precious.txt"));
        Assert.False(srv.Files.ContainsKey("/site/sub/page.html"));
        Assert.DoesNotContain("/site", srv.Dirs);
        Assert.Equal(4, job.DoneItems); // site, sub, page.html, j
    }

    [Fact]
    public void Ftp_style_upload_replace_keeps_the_old_file_until_the_new_one_is_in_place()
    {
        using var t = new TempDir();
        string f = Path.Combine(t.Path, "a.txt");
        File.WriteAllText(f, "new");
        var srv = new FakeRemote { ReplaceViaBackupName = true };
        srv.Files["/a.txt"] = "old"u8.ToArray();
        var ok = Run(RemoteJobs.Upload(srv, new[] { f }, "/", new FixedResolver(ConflictChoice.Replace)));
        Assert.Equal(JobStatus.Completed, ok.Status);
        Assert.Equal("new"u8.ToArray(), srv.Files["/a.txt"]);
        Assert.Single(srv.Files); // no backup or part left

        // The new file can't be put in place: the old one is renamed back, nothing is lost.
        srv.Files["/a.txt"] = "old"u8.ToArray();
        srv.FailRename = (from, to) => to == "/a.txt" && from.EndsWith(RemoteJobs.PartSuffix);
        var failed = Run(RemoteJobs.Upload(srv, new[] { f }, "/", new FixedResolver(ConflictChoice.Replace)));
        Assert.Equal(JobStatus.CompletedWithErrors, failed.Status);
        Assert.Equal("old"u8.ToArray(), srv.Files["/a.txt"]);
        Assert.Single(srv.Files);
    }

    [Fact]
    public void Rename_rereads_the_folder_and_refuses_a_taken_name()
    {
        var srv = new FakeRemote { RenameOverwrites = true };
        srv.Files["/a.txt"] = "a"u8.ToArray();
        srv.Files["/B.txt"] = "b"u8.ToArray(); // appeared after the tab was listed
        var ex = Assert.Throws<RemoteException>(() => RemoteJobs.RenameIfFree(srv, "/", "a.txt", "b.txt"));
        Assert.Contains("already exists", ex.Message);
        Assert.Equal("b"u8.ToArray(), srv.Files["/B.txt"]);
        Assert.True(srv.Files.ContainsKey("/a.txt"));

        RemoteJobs.RenameIfFree(srv, "/", "a.txt", "A.txt"); // a new case of its own name is fine
        Assert.True(srv.Files.ContainsKey("/A.txt"));
    }
}
