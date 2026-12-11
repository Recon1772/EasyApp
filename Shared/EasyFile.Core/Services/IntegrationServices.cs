using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace EasyFile.Services;

/// <summary>
/// "Open in EasyFile" on folder / folder-background / drive right-click menus. Writes only
/// under HKCU\Software\Classes (never HKLM), and uninstall.ps1 removes exactly these keys.
/// On Windows 11 the entries appear under "Show more options".
/// </summary>
public static class ShellIntegrationService
{
    public const string Verb = "EasyFile";
    public static readonly string[] Keys =
    {
        @"Software\Classes\Directory\shell\" + Verb,
        @"Software\Classes\Directory\Background\shell\" + Verb,
        @"Software\Classes\Drive\shell\" + Verb,
    };

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "EasyFile.exe");

    public static bool IsInstalled()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(Keys[0]); return k != null; }
        catch { return false; }
    }

    public static void Install()
    {
        string exe = ExePath;
        for (int i = 0; i < Keys.Length; i++)
        {
            using var k = Registry.CurrentUser.CreateSubKey(Keys[i]);
            k.SetValue(null, "Open in EasyFile");
            k.SetValue("Icon", $"\"{exe}\",0");
            using var c = k.CreateSubKey("command");
            c.SetValue(null, $"\"{exe}\" \"{(i == 1 ? "%V" : "%1")}\"");
        }
        Log.Info("Shell integration installed (HKCU)");
    }

    public static void Uninstall()
    {
        foreach (var key in Keys)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false); }
            catch (Exception ex) { Log.Error("Removing " + key, ex); }
        }
        Log.Info("Shell integration removed");
    }
}

/// <summary>Start at login = a Task Scheduler logon task named "EasyFile" (same approach as EasyStart).</summary>
public static class StartupService
{
    public const string TaskName = "EasyFile";

    public static bool TaskExists() => Run($"/query /tn \"{TaskName}\"", out _) == 0;

    public static bool CreateTask(string exe)
    {
        string xmlFile = Path.Combine(Path.GetTempPath(), $"EasyFile-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(xmlFile, BuildXml(exe), Encoding.Unicode);
            return Run($"/create /tn \"{TaskName}\" /xml \"{xmlFile}\" /f", out _) == 0;
        }
        catch (Exception ex) { Log.Error("Creating logon task failed", ex); return false; }
        finally { try { File.Delete(xmlFile); } catch { } }
    }

    public static bool DeleteTask() => !TaskExists() || Run($"/delete /tn \"{TaskName}\" /f", out _) == 0;

    public static string BuildXml(string exe)
    {
        string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name) ?? "";
        string e = SecurityElement.Escape(exe) ?? "";
        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Starts EasyFile in the tray at logon.</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>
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
  <Actions Context="Author"><Exec><Command>{e}</Command><Arguments>--tray</Arguments></Exec></Actions>
</Task>
""";
    }

    private static int Run(string args, out string output)
    {
        output = "";
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return -1;
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (Win32Exception ex) { Log.Error("schtasks failed", ex); return -1; }
    }
}
