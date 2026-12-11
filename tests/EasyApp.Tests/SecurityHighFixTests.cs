using System.Diagnostics;
using EasyApp.Common;
using EasyFile.Core.Git;

namespace EasyApp.Tests;

/// <summary>POLISH_Security.md High 1 (git config runs commands) and High 2 (curly quotes in the terminal cd).</summary>
public class SecurityHighFixTests
{
    [Fact]
    public void GitConfig_NormalRepo_IsSafe()
    {
        string[] cfg =
        {
            "[core]", "\trepositoryformatversion = 0", "\tfilemode = false", "\tbare = false", "\tlogallrefupdates = true",
            "\tsymlinks = false", "\tignorecase = true", "[remote \"origin\"]", "\turl = https://example.com/x.git",
            "\tfetch = +refs/heads/*:refs/remotes/origin/*", "[branch \"main\"]", "\tremote = origin", "\tmerge = refs/heads/main",
            "# comment", "; comment", "[lfs]", "\trepositoryformatversion = 0",
        };
        Assert.Null(GitReader.UnsafeConfigEntry(cfg));
    }

    [Theory]
    [InlineData("[core]", "\tfsmonitor = calc")]
    [InlineData("[core] fsmonitor = calc", "")]
    [InlineData("[CORE]", "\tFsMonitor")]
    [InlineData("[core]", "\thooksPath = x")]
    [InlineData("[filter \"x\"]", "\tclean = calc")]
    [InlineData("[filter.x]", "\tclean = calc")]
    [InlineData("[include]", "\tpath = other")]
    [InlineData("[includeIf \"gitdir:x\"]", "\tpath = other")]
    [InlineData("[extensions]", "\tworktreeConfig = true")]
    [InlineData("[remote \"o\"]", "\turl = x \\")]
    [InlineData("fsmonitor = calc", "")]
    [InlineData("[core", "")]
    public void GitConfig_RiskyEntries_AreUnsafe(string a, string b) =>
        Assert.NotNull(GitReader.UnsafeConfigEntry(new[] { a, b }));

    [Fact]
    public void GitStatus_DoesNotRunTheRepoConfigsCommands()
    {
        if (GitReader.GitExe == null) return; // only meaningful where git.exe is installed
        string root = Path.Combine(Path.GetTempPath(), "nf-gitsec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Git(root, "init -q .");
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            Git(root, "add a.txt");
            Git(root, "-c user.email=t@t -c user.name=t commit -qm i");
            File.WriteAllText(Path.Combine(root, "a.txt"), "bigger"); // new size: the index reader sees it without hashing
            File.AppendAllText(Path.Combine(root, ".git", "config"),
                "[core]\n\tfsmonitor = \"echo ran > fsm-ran.txt; false\"\n[filter \"x\"]\n\tclean = \"echo ran > filter-ran.txt; cat\"\n");
            File.WriteAllText(Path.Combine(root, ".gitattributes"), "* filter=x\n");

            var repo = GitReader.FindRepo(root)!;
            var status = GitReader.StatusForFolder(repo, root);

            Assert.False(File.Exists(Path.Combine(root, "fsm-ran.txt")), "fsmonitor command ran");
            Assert.False(File.Exists(Path.Combine(root, "filter-ran.txt")), "filter command ran");
            Assert.Equal(GitStatus.Modified, status["a.txt"]); // built-in index reader still answers
        }
        finally { DeleteRepo(root); }
    }

    [Fact]
    public void GitStatus_PlainRepo_StillUsesGit()
    {
        if (GitReader.GitExe == null) return;
        string root = Path.Combine(Path.GetTempPath(), "nf-gitsec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Git(root, "init -q .");
            Assert.True(GitReader.ConfigIsSafe(Path.Combine(root, ".git")));
            File.WriteAllText(Path.Combine(root, "new.txt"), "n");
            var status = GitReader.StatusForFolder(GitReader.FindRepo(root)!, root);
            Assert.Equal(GitStatus.New, status["new.txt"]);
        }
        finally { DeleteRepo(root); }
    }

    [Fact]
    public void PowerShellEscape_DoublesEveryQuoteKind()
    {
        Assert.Equal("a''b‘‘c’’d‚‚e‛‛f", PowerShellText.EscapeSingleQuoted("a'b‘c’d‚e‛f"));
        Assert.Equal("plain", PowerShellText.EscapeSingleQuoted("plain"));
    }

    [Fact]
    public void PowerShellEscape_CurlyQuoteFolderName_IsOneLiteralString()
    {
        // The folder name from the review: "x’;calc;’". Real PowerShell must read the quoted text back unchanged.
        string name = "x’;Write-Output INJECTED;’ 'y' ‘‚‛";
        string script = "Write-Output '" + PowerShellText.EscapeSingleQuoted(name) + "'";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; " + script })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        Assert.Equal(name, output);
    }

    private static void Git(string dir, string args)
    {
        var psi = new ProcessStartInfo(GitReader.GitExe!, args) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    private static void DeleteRepo(string root)
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal); // git object files are read-only
        Directory.Delete(root, true);
    }
}
