using System.IO;
using EasyStart.IconStudio.Patching;

namespace EasyApp.Tests;

/// <summary>
/// POLISH_Security.md Medium #4: Icon Studio's elevated helper only runs from Program Files (setup installs there),
/// and the exe never takes .NET from DOTNET_ROOT.
/// </summary>
public class ProtectedInstallTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EasyApp.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void Helper_OnlyFromProgramFiles()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.True(Elevation.IsProtectedInstall(Path.Combine(pf, "EasyStart", "EasyStart.exe")));
        Assert.False(Elevation.IsProtectedInstall(Path.Combine(pf + "Evil", "EasyStart.exe")));
        Assert.False(Elevation.IsProtectedInstall(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EasyStart", "EasyStart.exe")));
        Assert.False(Elevation.IsProtectedInstall(Path.Combine(Path.GetTempPath(), "EasyStart.exe")));
        Assert.False(Elevation.IsProtectedInstall(Environment.ProcessPath!)); // the test run's own bin folder
    }

    [Fact]
    public void Installer_IsPerMachine_AndStartsTheAppUnelevated()
    {
        string iss = File.ReadAllText(Path.Combine(Repo(), "packaging", "EasyStart.iss"));
        Assert.Contains("PrivilegesRequired=admin", iss);
        Assert.Contains(@"DefaultDirName={autopf}\EasyStart", iss);
        Assert.Contains("runasoriginaluser", iss);
        Assert.Contains("MoveOldInstall;", iss);
    }

    [Fact]
    public void Exe_IgnoresDotnetRoot()
        => Assert.Contains("<AppHostDotNetSearch>Global</AppHostDotNetSearch>",
            File.ReadAllText(Path.Combine(Repo(), "EasyStart", "EasyStart.csproj")));
}
