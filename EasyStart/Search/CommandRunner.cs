using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using EasyApp.Common;
using EasyStart.Interop;
using EasyStart.Services;

namespace EasyStart.Search;

/// <summary>
/// Runs "&gt;" commands in a new console window that stays open. Always as the normal user: when
/// EasyStart itself runs elevated, the command gets Explorer's (unelevated) token instead, and if
/// that fails it is not run at all. History lives in its own file (command-history.json), so it is
/// never part of a settings backup.
/// </summary>
public static class CommandRunner
{
    public const int MaxHistory = 20;

    private static string HistoryPath => Path.Combine(ConfigService.DataDir, "command-history.json");
    private const string HistoryPurpose = "command-history";

    private static List<string>? _history;

    public static bool UseCmd => ConfigService.Current.CommandShell == "cmd";

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<string> History => _history ??= LoadHistory();

    /// <summary>
    /// The file holds {"protected": base64 DPAPI blob}: commands can hold paths, server names or tokens, and the
    /// roaming profile may be copied elsewhere. An older plain list is read as it is and protected at the next save.
    /// </summary>
    public static List<string> ReadHistory(string text)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("protected", out var blob))
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(Dpapi.Unprotect(Convert.FromBase64String(blob.GetString() ?? ""), HistoryPurpose)) ?? new();
        return System.Text.Json.JsonSerializer.Deserialize<List<string>>(text) ?? new();
    }

    public static string WriteHistory(List<string> list) =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["protected"] = Convert.ToBase64String(Dpapi.Protect(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(list), HistoryPurpose)),
        });

    private static List<string> LoadHistory()
    {
        try
        {
            if (!File.Exists(HistoryPath)) return new();
            string text = File.ReadAllText(HistoryPath);
            var list = ReadHistory(text);
            if (text.TrimStart().StartsWith('[')) SaveHistory(list); // an older plain list: protect it now
            return list;
        }
        catch (Exception ex)
        {
            Log.Warn($"Command history unreadable, starting empty: {ex.Message}");
            return new();
        }
    }

    private static void SaveHistory(List<string> list)
    {
        try
        {
            AtomicFile.WriteAllText(HistoryPath, WriteHistory(list));
            // Plain copies the older settings-file code kept next to it.
            foreach (var old in new[] { HistoryPath + ".bak", Path.ChangeExtension(HistoryPath, ".bad.json"), Path.ChangeExtension(HistoryPath, ".lastgood.json") })
                if (File.Exists(old)) File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Could not save the command history: {ex.Message}");
        }
    }

    /// <summary>Moves (or adds) the command to the front and trims the list.</summary>
    public static void AddToHistory(List<string> list, string command, int max = MaxHistory)
    {
        list.Remove(command);
        list.Insert(0, command);
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
    }

    public static void ClearHistory()
    {
        _history = new List<string>();
        SaveHistory(_history);
    }

    /// <summary>The program and arguments for a command in the chosen shell.</summary>
    public static (string Exe, string Args) CommandLine(string command, bool cmd)
    {
        string sys = Environment.SystemDirectory;
        if (cmd) return (Path.Combine(sys, "cmd.exe"), "/k " + command);
        // -EncodedCommand avoids every quoting problem: the command goes in as Base64 UTF-16.
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        return (Path.Combine(sys, @"WindowsPowerShell\v1.0\powershell.exe"), "-NoExit -NoLogo -EncodedCommand " + encoded);
    }

    /// <summary>Starts the command. Returns true if it started (the menu then closes).</summary>
    public static bool Run(string command)
    {
        command = command.Trim();
        if (command.Length == 0) return false;
        var list = History.ToList();
        AddToHistory(list, command);
        _history = list;
        SaveHistory(list);

        var (exe, args) = CommandLine(command, UseCmd);
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            if (!ShellService.IsElevated)
            {
                Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = dir });
                return true;
            }
            if (StartAsDesktopUser(exe, args, dir)) return true;
            Log.Warn("Command runner: EasyStart is elevated and the command could not be started unelevated, so it was not run");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Command runner failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Starts a process with the token of the desktop shell (Explorer), which is the user's normal,
    /// unelevated token. Needs the impersonate privilege that an elevated admin process has.
    /// </summary>
    internal static bool StartAsDesktopUser(string exe, string args, string dir)
    {
        IntPtr proc = IntPtr.Zero, token = IntPtr.Zero, primary = IntPtr.Zero;
        try
        {
            IntPtr shell = NativeMethods.GetShellWindow();
            if (shell == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(shell, out uint pid) == 0) return false;
            proc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (proc == IntPtr.Zero || !NativeMethods.OpenProcessToken(proc, NativeMethods.TOKEN_DUPLICATE, out token)) return false;
            if (!NativeMethods.DuplicateTokenEx(token, NativeMethods.TOKEN_PRIMARY_ACCESS, IntPtr.Zero, 2 /* SecurityImpersonation */, 1 /* TokenPrimary */, out primary))
                return false;

            var si = new NativeMethods.STARTUPINFO { cb = Marshal.SizeOf<NativeMethods.STARTUPINFO>() };
            var line = new StringBuilder($"\"{exe}\" {args}");
            if (!NativeMethods.CreateProcessWithTokenW(primary, 0, exe, line, NativeMethods.CREATE_NEW_CONSOLE, IntPtr.Zero, dir, ref si, out var pi))
            {
                Log.Warn($"CreateProcessWithTokenW failed: error {Marshal.GetLastWin32Error()}");
                return false;
            }
            NativeMethods.CloseHandle(pi.hProcess);
            NativeMethods.CloseHandle(pi.hThread);
            return true;
        }
        finally
        {
            if (primary != IntPtr.Zero) NativeMethods.CloseHandle(primary);
            if (token != IntPtr.Zero) NativeMethods.CloseHandle(token);
            if (proc != IntPtr.Zero) NativeMethods.CloseHandle(proc);
        }
    }
}
