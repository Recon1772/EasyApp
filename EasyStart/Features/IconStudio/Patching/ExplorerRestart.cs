using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// Restarts Explorer through Windows' Restart Manager, the same way an installer does: Explorer is asked to close
/// (it saves its state), the icon cache is cleared while it is down, and Restart Manager starts it again, which
/// also reopens the File Explorer windows that were open.
/// </summary>
public static class ExplorerRestart
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[]? rgsFilenames,
        uint nApplications, RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmShutdown(uint pSessionHandle, uint lActionFlags, IntPtr fnStatus);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmRestart(uint pSessionHandle, int dwRestartFlags, IntPtr fnStatus);

    private const uint RmForceShutdown = 0x1;

    /// <summary>
    /// Closes every Explorer of this session, runs <paramref name="whileStopped"/>, and starts Explorer again.
    /// Returns null when it worked, otherwise what went wrong (Explorer is started again in every case).
    /// </summary>
    public static string? Run(Action whileStopped)
    {
        int session = Process.GetCurrentProcess().SessionId;
        var explorers = Process.GetProcessesByName("explorer").Where(p => p.SessionId == session).ToList();
        if (explorers.Count == 0)
        {
            whileStopped();
            StartExplorer();
            return null;
        }

        var apps = explorers.Select(p =>
        {
            long start = p.StartTime.ToFileTime();
            return new RM_UNIQUE_PROCESS
            {
                dwProcessId = p.Id,
                ProcessStartTime = new() { dwLowDateTime = (int)(start & 0xFFFFFFFF), dwHighDateTime = (int)(start >> 32) }
            };
        }).ToArray();

        int rc = RmStartSession(out uint handle, 0, Guid.NewGuid().ToString("N"));
        if (rc != 0) return $"Restart Manager could not start (error {rc}); Explorer was not restarted.";
        try
        {
            rc = RmRegisterResources(handle, 0, null, (uint)apps.Length, apps, 0, null);
            if (rc != 0) return $"Restart Manager could not register Explorer (error {rc}); Explorer was not restarted.";

            rc = RmShutdown(handle, RmForceShutdown, IntPtr.Zero);
            if (rc != 0)
            {
                // Some Explorer may have closed: always try to bring it back.
                RmRestart(handle, 0, IntPtr.Zero);
                EnsureExplorerRunning();
                return $"Explorer could not be closed (error {rc}); the icon cache was not cleared.";
            }

            string? problem = null;
            try
            {
                whileStopped();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = ex.Message;
            }

            rc = RmRestart(handle, 0, IntPtr.Zero);
            if (rc != 0) problem = (problem == null ? "" : problem + " ") + $"Restart Manager could not start Explorer again (error {rc}).";
            EnsureExplorerRunning();
            return problem;
        }
        finally
        {
            RmEndSession(handle);
        }
    }

    /// <summary>The taskbar must never stay gone: start explorer.exe if no Explorer came back within 5 seconds.</summary>
    private static void EnsureExplorerRunning()
    {
        int session = Process.GetCurrentProcess().SessionId;
        for (int i = 0; i < 20; i++)
        {
            if (Process.GetProcessesByName("explorer").Any(p => p.SessionId == session)) return;
            Thread.Sleep(250);
        }
        StartExplorer();
    }

    private static void StartExplorer()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            UseShellExecute = true
        })?.Dispose();
    }
}
