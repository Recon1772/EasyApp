using System.Runtime.InteropServices;
using System.Text;
using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>Settings > About > Copy diagnostic info: what's needed to look into a problem, as plain text.</summary>
public static class DiagnosticInfo
{
    public const int ProblemLines = 10;

    public static string Build()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"EasyStart {typeof(DiagnosticInfo).Assembly.GetName().Version?.ToString(3)}");
        sb.AppendLine($"Windows:     {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($".NET:        {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture} process)");
        sb.AppendLine($"Portable:    {(AppPaths.IsPortable ? "yes" : "no")}");
        sb.AppendLine($"Elevated:    {(ShellService.IsElevated ? "yes" : "no")}");
        sb.AppendLine($"Safe mode:   {(SafeMode.IsOn ? "on (" + SafeMode.Reason + ")" : "off")}");
        sb.AppendLine($"Running for: {DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime:d\\.hh\\:mm\\:ss}");
        sb.AppendLine($"Data folder: {ConfigService.DataDir}");
        sb.AppendLine($"Log folder:  {AppLog.Folder}");
        AppendProblems(sb, Log.Sink);
        AppendProblems(sb, AppLog.For("EasyFile"));
        return HideUserName(sb.ToString());
    }

    /// <summary>The text is meant to be pasted into a public issue: the profile folder (and so the Windows user name) becomes %USERPROFILE%.</summary>
    public static string HideUserName(string text)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
        return profile.Length > 3 ? text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase) : text;
    }

    private static void AppendProblems(StringBuilder sb, FileLog log)
    {
        var lines = log.RecentProblems(ProblemLines);
        sb.AppendLine();
        sb.AppendLine($"Last {ProblemLines} warnings/errors in {Path.GetFileName(log.Path)}:" + (lines.Count == 0 ? " none" : ""));
        foreach (var l in lines) sb.AppendLine("  " + l);
    }
}
