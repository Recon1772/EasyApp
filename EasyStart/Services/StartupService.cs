using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace EasyStart.Services;

/// <summary>
/// Start-at-login is a Task Scheduler logon task named "EasyStart" (no Run keys, nothing
/// Start-menu related), always with normal rights (RunLevel=LeastPrivilege). Versions before 2.13.0
/// could make it HighestAvailable ("Run elevated at login"); <see cref="TaskIsElevated"/> finds such a
/// task so it can be put back. Replacing one needs admin once, so schtasks then runs with "runas".
/// </summary>
public static class StartupService
{
    public const string TaskName = "EasyStart";

    public static bool TaskExists() => RunSchtasks($"/query /tn \"{TaskName}\"", elevate: false, out _) == 0;

    public static bool TaskIsElevated()
    {
        if (RunSchtasks($"/query /tn \"{TaskName}\" /xml", elevate: false, out string xml) != 0) return false;
        return xml.Contains("<RunLevel>HighestAvailable</RunLevel>", StringComparison.OrdinalIgnoreCase);
    }

    public static bool CreateTask(string exePath)
    {
        string xmlFile = Path.Combine(Path.GetTempPath(), $"EasyStart-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(xmlFile, BuildXml(exePath), Encoding.Unicode);
            string args = $"/create /tn \"{TaskName}\" /xml \"{xmlFile}\" /f";
            // A limited-rights task for the current user can usually be created without admin
            // (replacing an elevated one from an older version can't).
            if (RunSchtasks(args, elevate: false, out _) == 0) return true;
            return RunSchtasks(args, elevate: true, out _) == 0;
        }
        catch (Exception ex)
        {
            Log.Error("Creating the logon task failed", ex);
            return false;
        }
        finally
        {
            try { File.Delete(xmlFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not delete temp file {xmlFile}: {ex.Message}"); }
        }
    }

    public static bool DeleteTask()
    {
        if (!TaskExists()) return true;
        string args = $"/delete /tn \"{TaskName}\" /f";
        if (RunSchtasks(args, elevate: false, out _) == 0) return true;
        return RunSchtasks(args, elevate: true, out _) == 0;
    }

    public static bool RunTaskNow() => RunSchtasks($"/run /tn \"{TaskName}\"", elevate: false, out _) == 0;

    public static string BuildXml(string exePath)
    {
        string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name) ?? "";
        string exe = SecurityElement.Escape(exePath) ?? "";
        // Priority 4 = normal. The Task Scheduler default (7) would run us below normal priority.
        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Starts EasyStart (Start menu companion) at logon.</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>
  <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context="Author"><Exec><Command>{exe}</Command></Exec></Actions>
</Task>
""";
    }

    private static int RunSchtasks(string args, bool elevate, out string output)
    {
        output = "";
        try
        {
            string exe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            if (elevate)
            {
                var psi = new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                using var p = Process.Start(psi);
                if (p == null) return -1;
                p.WaitForExit(30000);
                return p.HasExited ? p.ExitCode : -1;
            }
            else
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                if (p == null) return -1;
                output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(15000);
                return p.HasExited ? p.ExitCode : -1;
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("UAC prompt for schtasks was cancelled");
            return -1;
        }
        catch (Exception ex)
        {
            Log.Error($"schtasks {args} failed", ex);
            return -1;
        }
    }
}
