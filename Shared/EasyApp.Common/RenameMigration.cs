using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace EasyApp.Common;

/// <summary>
/// One-time move from the old names (NothingStart, NothingFiles, Nothing) to EasyStart, EasyFile and EasyApp:
/// settings folders, logs, the icon cache, HKCU registry entries (context menu, links) and the logon tasks.
/// Both apps call <see cref="Run"/> first thing at startup. Each step only acts when the old item exists, so a step
/// that failed (a file in use, say) is simply tried again at the next start; a marker file stops the checks once
/// everything is done. Icon Studio's backup list moves separately, in its BackupStore.
/// </summary>
public static class RenameMigration
{
    private const string Classes = @"Software\Classes\";

    /// <summary>Old → new exe names; registry values and tasks that start these are pointed at the new exe.</summary>
    private static readonly (string Old, string New)[] Exes = { ("NothingStart.exe", "EasyStart.exe"), ("NothingFiles.exe", "EasyFile.exe") };

    private static readonly (string Old, string New)[] Words =
        { ("NothingStart", "EasyStart"), ("NothingFiles", "EasyFile"), ("nothingstart", "easystart"), ("nothingfiles", "easyfile") };

    public static string MarkerPath => Path.Combine(AppPaths.Local("EasyApp"), "renamed-from-nothing.txt");

    /// <summary>Runs the migration if it has not finished yet, then hands every line of what it did to <paramref name="log"/>.</summary>
    public static void Run(Action<string> log)
    {
        if (File.Exists(MarkerPath)) return;
        var lines = new List<string>();
        bool complete;
        using (var mutex = new Mutex(false, @"Local\EasyApp.RenameMigration"))
        {
            bool held;
            try { held = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) { log("Rename migration: another start is still running it; skipped this time"); return; }
            try
            {
                if (File.Exists(MarkerPath)) return; // the other app finished it while this one waited
                complete = RunSteps(lines, AppContext.BaseDirectory);
                if (complete)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
                    File.WriteAllLines(MarkerPath, new[] { $"Finished {DateTime.Now:yyyy-MM-dd HH:mm:ss}" }.Concat(lines));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lines.Add("Rename migration: could not write " + MarkerPath + ": " + ex.Message);
                complete = false;
            }
            finally { mutex.ReleaseMutex(); }
        }
        foreach (string line in lines) log("Rename migration: " + line);
        if (!complete) log("Rename migration: not finished; it is tried again at the next start");
    }

    /// <summary>All steps; true when none failed. Public for tests (exeDir = where the new exes are).</summary>
    public static bool RunSteps(List<string> lines, string exeDir)
    {
        bool ok = true;
        // Logs first, so everything logged from here on lands in the new folder next to the old logs.
        ok &= MoveFiles(Path.Combine(AppPaths.Local("Nothing"), "logs"), Path.Combine(AppPaths.Local("EasyApp"), "logs"), lines);
        DeleteIfEmpty(AppPaths.Local("Nothing"), lines);
        ok &= MoveFolder(AppPaths.Roaming("NothingStart"), AppPaths.Roaming("EasyStart"), lines);
        ok &= MoveFolder(AppPaths.Roaming("NothingFiles"), AppPaths.Roaming("EasyFile"), lines);
        ok &= MoveFolder(Path.Combine(AppPaths.Local("NothingStart"), "IconCache"), Path.Combine(AppPaths.Local("EasyStart"), "IconCache"), lines);
        // %LOCALAPPDATA%\NothingStart stays while Icon Studio's old PatchedIcons folder is in it.
        DeleteIfEmpty(AppPaths.Local("NothingStart"), lines);

        foreach (string parent in new[] { @"Directory\shell\", @"Directory\Background\shell\", @"Drive\shell\" })
            ok &= MoveKey(Classes + parent + "NothingFiles", Classes + parent + "EasyFile", exeDir, lines);
        ok &= MoveKey(Classes + "nothingstart", Classes + "easystart", exeDir, lines);
        ok &= MoveKey(Classes + "nothingfiles", Classes + "easyfile", exeDir, lines);
        ok &= RemoveOldRunValue(exeDir, lines);

        ok &= MoveTask("NothingStart", "EasyStart", exeDir, lines);
        ok &= MoveTask("NothingFiles", "EasyFile", exeDir, lines);
        return ok;
    }

    // ---- folders ----

    private static bool MoveFolder(string from, string to, List<string> lines)
    {
        if (!Directory.Exists(from)) return true;
        try
        {
            if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any())
            {
                // Never merge two sets of settings: the new one is in use, so the old one is left for the user.
                lines.Add($"{from} was left as it is, because {to} already has files");
                return true;
            }
            if (Directory.Exists(to)) Directory.Delete(to);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Directory.Move(from, to);
            lines.Add($"moved {from} to {to}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lines.Add($"could not move {from} to {to}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Moves each file (renaming NothingStart.log to EasyStart.log and so on), skipping names already taken.</summary>
    private static bool MoveFiles(string from, string to, List<string> lines)
    {
        if (!Directory.Exists(from)) return true;
        bool ok = true;
        int moved = 0;
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from))
        {
            string target = Path.Combine(to, ReplaceWords(Path.GetFileName(file)));
            try
            {
                if (File.Exists(target)) { lines.Add($"kept {file}: {target} already exists"); continue; }
                File.Move(file, target);
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lines.Add($"could not move {file}: {ex.Message}");
                ok = false;
            }
        }
        lines.Add($"moved {moved} log file(s) from {from} to {to}");
        DeleteIfEmpty(from, lines);
        return ok;
    }

    /// <summary>Removes an old folder once it is empty. A failure only leaves an empty folder, so it is noted, not retried.</summary>
    private static void DeleteIfEmpty(string dir, List<string> lines)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines.Add($"left the empty folder {dir}: {ex.Message}"); }
    }

    // ---- registry ----

    /// <summary>
    /// Copies an HKCU key to its new name, pointing commands at the new exe and renaming display text, then deletes the
    /// old key. A key that starts a different copy (another folder whose exe still exists) is left alone.
    /// </summary>
    private static bool MoveKey(string oldPath, string newPath, string exeDir, List<string> lines)
    {
        try
        {
            using (var old = Registry.CurrentUser.OpenSubKey(oldPath))
            {
                if (old == null) return true;
                if (!TreeIsOurs(old, exeDir)) { lines.Add($"HKCU\\{oldPath} starts another copy, so it was left alone"); return true; }
                using (var existing = Registry.CurrentUser.OpenSubKey(newPath))
                {
                    if (existing == null)
                    {
                        using var target = Registry.CurrentUser.CreateSubKey(newPath);
                        CopyTree(old, target, exeDir);
                    }
                }
            }
            Registry.CurrentUser.DeleteSubKeyTree(oldPath, throwOnMissingSubKey: false);
            lines.Add($"renamed HKCU\\{oldPath} to HKCU\\{newPath}");
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            lines.Add($"could not rename HKCU\\{oldPath}: {ex.Message}");
            return false;
        }
    }

    /// <summary>The retired "start NothingFiles at login" Run value; current versions only remove it.</summary>
    private static bool RemoveOldRunValue(string exeDir, List<string> lines)
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(run, writable: true);
            if (key?.GetValue("NothingFiles") is not string value) return true;
            if (RewriteExes(value, exeDir) == null) { lines.Add("the NothingFiles Run value starts another copy, so it was left alone"); return true; }
            key.DeleteValue("NothingFiles", throwOnMissingValue: false);
            lines.Add("removed the old NothingFiles Run value");
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            lines.Add("could not remove the old NothingFiles Run value: " + ex.Message);
            return false;
        }
    }

    private static bool TreeIsOurs(RegistryKey key, string exeDir)
    {
        foreach (string name in key.GetValueNames())
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s && RewriteExes(s, exeDir) == null) return false;
        foreach (string sub in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(sub);
            if (k != null && !TreeIsOurs(k, exeDir)) return false;
        }
        return true;
    }

    private static void CopyTree(RegistryKey from, RegistryKey to, string exeDir)
    {
        foreach (string name in from.GetValueNames())
        {
            object value = from.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!;
            if (value is string s) value = ReplaceWords(RewriteExes(s, exeDir) ?? s);
            to.SetValue(name, value, from.GetValueKind(name));
        }
        foreach (string sub in from.GetSubKeyNames())
        {
            using var s = from.OpenSubKey(sub);
            using var t = to.CreateSubKey(sub);
            if (s != null) CopyTree(s, t, exeDir);
        }
    }

    // ---- logon tasks ----

    /// <summary>Re-creates the old logon task under the new name, starting the new exe, then deletes the old one.</summary>
    private static bool MoveTask(string oldName, string newName, string exeDir, List<string> lines)
    {
        if (Schtasks($"/query /tn \"{oldName}\" /xml", out string xml) != 0) return true; // no such task
        string? rewritten = RewriteExes(xml, exeDir);
        if (rewritten == null) { lines.Add($"the logon task {oldName} starts another copy, so it was left alone"); return true; }
        // Setup already made the new task, as administrator, so it can't be replaced from here: only the old one has to go.
        if (Schtasks($"/query /tn \"{newName}\" /xml", out string current) == 0 && TaskStarts(current, Path.Combine(exeDir, newName + ".exe")))
        {
            if (Schtasks($"/delete /tn \"{oldName}\" /f", out string why) != 0)
            {
                lines.Add($"the logon task {newName} is already there, but the old {oldName} could not be deleted ({why.Trim()})");
                return false;
            }
            lines.Add($"deleted the old logon task {oldName}; {newName} was already there");
            return true;
        }
        rewritten = ReplaceWords(rewritten);
        string file = Path.Combine(Path.GetTempPath(), $"EasyApp-task-{Guid.NewGuid():N}.xml");
        try
        {
            // schtasks reads UTF-8 only without a BOM and without the <?xml … encoding="UTF-16"?> line it printed
            // (as in the installer's and StartupService's own task files).
            rewritten = Regex.Replace(rewritten, @"^\s*<\?xml[^>]*\?>\s*", "");
            File.WriteAllText(file, rewritten, new UTF8Encoding(false));
            if (Schtasks($"/create /tn \"{newName}\" /xml \"{file}\" /f", out string err) != 0)
            {
                // For example an old task set to run as administrator: creating that needs admin rights.
                lines.Add($"could not create the logon task {newName} ({err.Trim()}); {oldName} was kept");
                return false;
            }
            if (Schtasks($"/delete /tn \"{oldName}\" /f", out err) != 0)
            {
                lines.Add($"created the logon task {newName}, but could not delete {oldName} ({err.Trim()})");
                return false;
            }
            lines.Add($"renamed the logon task {oldName} to {newName}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lines.Add($"could not rename the logon task {oldName}: {ex.Message}");
            return false;
        }
        finally
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines.Add($"could not delete the temp file {file}: {ex.Message}"); }
        }
    }

    /// <summary>True when the task XML starts exactly this exe. Public for tests.</summary>
    public static bool TaskStarts(string xml, string exe) =>
        Regex.Match(xml, @"<Command>\s*(.*?)\s*</Command>", RegexOptions.Singleline) is { Success: true } m &&
        string.Equals(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim('"'), exe, StringComparison.OrdinalIgnoreCase);

    private static int Schtasks(string args, out string output)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        try
        {
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) output = err.Result;
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            output = ex.Message;
            return -1;
        }
    }

    // ---- text ----

    private static readonly Regex ExePath = new(@"(?<dir>(?:[A-Za-z]:\\|\\\\)[^""<>|:\r\n]*?\\)?(?<name>NothingStart|NothingFiles)\.exe",
                                                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Points every NothingStart.exe / NothingFiles.exe in <paramref name="text"/> at EasyStart.exe / EasyFile.exe in
    /// <paramref name="exeDir"/>. Returns null when one of them is not ours to change: a different folder whose old
    /// exe still exists, or no new exe here to point at. Public for tests.
    /// </summary>
    public static string? RewriteExes(string text, string exeDir)
    {
        bool ours = true;
        string result = ExePath.Replace(text, m =>
        {
            string oldName = m.Groups["name"].Value + ".exe";
            string newName = Exes.First(e => e.Old.Equals(oldName, StringComparison.OrdinalIgnoreCase)).New;
            string newExe = Path.Combine(exeDir, newName);
            if (!File.Exists(newExe)) { ours = false; return m.Value; }
            if (!m.Groups["dir"].Success) return newName;
            string dir = m.Groups["dir"].Value;
            bool sameFolder = string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(exeDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (!sameFolder && File.Exists(Path.Combine(dir, oldName))) { ours = false; return m.Value; }
            return newExe;
        });
        return ours ? result : null;
    }

    private static string ReplaceWords(string text)
    {
        foreach (var (o, n) in Words) text = text.Replace(o, n);
        return text;
    }
}
