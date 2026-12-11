using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using EasyFile.Core.IO;
using EasyFile.Core.Tools;
using EasyFile.Services;

namespace EasyApp.Tests;

/// <summary>
/// "Take ownership" and the admin symlink command, with the real takeown/icacls/cmd but without elevation (the test
/// owns its files, so it may change them).
/// </summary>
public class OwnershipTests : IDisposable
{
    private const string Awkward = "a %TEMP% & (x) ^ ! 'q' folder";
    private readonly TempDir _t = new();
    private readonly SecurityIdentifier _me = WindowsIdentity.GetCurrent().User!;
    private readonly List<string> _ran = new();

    public void Dispose()
    {
        // So the folder can be deleted: access to everything, and no links (TempDir can't remove a folder that holds one).
        Ownership.Grant(_t.Path, _me, recurse: true);
        while (Ownership.LookInside(_t.Path).Link is { } link) Directory.Delete(link);
        _t.Dispose();
    }

    private int? Run(string exe, string[] args)
    {
        _ran.Add(exe + " " + string.Join(" ", args));
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args) { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>Removes every permission, so nobody can open the folder until its owner changes that.</summary>
    private static void Lock(string dir)
    {
        var d = new DirectoryInfo(dir);
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        d.SetAccessControl(acl);
        Assert.Throws<UnauthorizedAccessException>(() => d.GetFileSystemInfos());
    }

    [Fact]
    public void Locked_folder_with_an_awkward_name_opens_again()
    {
        string dir = _t.Dir(Awkward);
        string file = _t.File(Awkward + @"\sub & %PATH%\f.txt", "hello");
        Lock(dir);

        // Without admin rights takeown can't touch a locked folder. The test owns it already, so that step is skipped.
        int? RunUnlessLocked(string exe, string[] args)
        {
            if (_ran.Count > 0) return Run(exe, args);
            _ran.Add(exe + " " + string.Join(" ", args));
            return 0;
        }
        Assert.Equal(Ownership.Outcome.Done, Ownership.Take(dir, isDirectory: true, _me, RunUnlessLocked).Outcome);

        Assert.Equal("hello", File.ReadAllText(file));
        Assert.Equal(2, _ran.Count); // the folder alone, then everything in it
        Assert.Equal($"takeown.exe /F {dir}", _ran[0]);
        Assert.Equal($"takeown.exe /F {dir} /R /D Y", _ran[1]);
    }

    [Fact]
    public void Single_file_is_taken_without_going_into_folders()
    {
        string file = _t.File(Awkward + ".txt");
        Assert.Equal(Ownership.Outcome.Done, Ownership.Take(file, isDirectory: false, _me, Run).Outcome);
        Assert.Equal($"takeown.exe /F {file}", Assert.Single(_ran));
        Assert.Contains(new FileInfo(file).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(),
            r => r.IdentityReference == _me && r.FileSystemRights == FileSystemRights.FullControl);
    }

    [Fact]
    public void Link_inside_stops_it_before_anything_outside_changes()
    {
        string outside = _t.File(@"outside\o.txt");
        _t.File(@"top\sub\f.txt");
        Junction.Create(_t[@"top\sub\link"], _t["outside"]);
        string before = new FileInfo(outside).GetAccessControl().Sddl();

        var r = Ownership.Take(_t["top"], isDirectory: true, _me, Run);

        Assert.Equal(Ownership.Outcome.LinkInside, r.Outcome);
        Assert.Equal(_t[@"top\sub\link"], r.Path);
        Assert.Empty(_ran);
        Assert.Equal(before, new FileInfo(outside).GetAccessControl().Sddl());

        // The permission step never goes through a link either.
        Ownership.Grant(_t["top"], _me, recurse: true);
        Assert.Equal(before, new FileInfo(outside).GetAccessControl().Sddl());
    }

    [Fact]
    public void Link_itself_is_refused()
    {
        _t.Dir("target");
        Junction.Create(_t["link"], _t["target"]);
        Assert.Equal(Ownership.Outcome.IsLink, Ownership.Take(_t["link"], isDirectory: true, _me, Run).Outcome);
        Assert.Empty(_ran);
    }

    [Fact]
    public void Subfolder_that_cant_be_checked_stops_it()
    {
        Lock(_t.Dir(@"top\secret"));
        var r = Ownership.Take(_t["top"], isDirectory: true, _me, Run);
        Assert.Equal((Ownership.Outcome.HiddenInside, _t[@"top\secret"]), (r.Outcome, r.Path));
        Assert.Empty(_ran);
    }

    [Fact]
    public void Saying_no_to_Windows_prompt_is_cancelled() =>
        Assert.Equal(Ownership.Outcome.Cancelled, Ownership.Take(_t.File("f.txt"), isDirectory: false, _me, (_, _) => null).Outcome);

    [Fact]
    public void Failure_is_reported_even_when_the_tools_return_0()
    {
        string file = _t.File("f.txt");
        var r = Ownership.Take(file, isDirectory: false, _me, (_, _) => { File.Delete(file); return 0; });
        Assert.Equal((Ownership.Outcome.Failed, file, 1), (r.Outcome, r.Path, r.Failures));
    }

    [Fact]
    public void Mklink_ignores_the_users_cmd_settings_and_keeps_awkward_names()
    {
        string target = _t.Dir("target & (x) ^ !PATH!");
        string link = _t["link & (x) ^ !PATH! 'q'"];
        string args = ShellService.MklinkArgs(link, target, isDirectory: true);
        Assert.StartsWith("/d /e:on /v:off /c mklink /D ", args);

        // A symbolic link needs admin rights, so the same line makes a junction here.
        using var p = Process.Start(new ProcessStartInfo(ShellService.SystemExe("cmd.exe"), args.Replace("mklink /D", "mklink /J")) { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        Assert.Equal(target, new DirectoryInfo(link).LinkTarget);
    }
}

file static class AclText
{
    public static string Sddl(this FileSecurity s) => s.GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner);
}
