using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EasyApp.Plugins;

public enum RunOutcome { Ok, Cancelled, TimedOut, Crashed, BadReply, Blocked }

/// <summary>How one run went. <see cref="Output"/> is the plugin's standard output when <see cref="Outcome"/> is Ok.</summary>
public sealed record RunResult(RunOutcome Outcome, string Output, string Detail)
{
    public bool IsFailure => Outcome is RunOutcome.TimedOut or RunOutcome.Crashed or RunOutcome.BadReply;
}

/// <summary>
/// Runs a plugin once: start the process, write the request to standard input, read one reply from standard
/// output, wait for it to exit. The process is in a Job object (killed with everything it started when the
/// time is up, the run is cancelled or the app exits; 1 GB memory cap; no crash dialog), has no window and
/// starts in the plugin's folder. Never throws.
/// </summary>
public static class PluginRunner
{
    public const int MaxOutputBytes = 1024 * 1024;
    private const int MaxErrorBytes = 4096;

    /// <summary>Where plugins may keep their own files (passed as NOTHING_PLUGIN_DATA).</summary>
    public static Func<PluginInfo, string>? DataFolder { get; set; }

    public static async Task<RunResult> RunAsync(PluginInfo plugin, string requestJson, int timeoutMs, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return new RunResult(RunOutcome.Cancelled, "", "");
        ProcessStartInfo psi;
        try { psi = StartInfo(plugin); }
        catch (Exception ex) { return new RunResult(RunOutcome.Crashed, "", ex.Message); }
        return await RunAsync(psi, requestJson, timeoutMs, ct).ConfigureAwait(false);
    }

    /// <summary>The run itself, for any prepared process (tests use plain commands).</summary>
    internal static async Task<RunResult> RunAsync(ProcessStartInfo psi, string requestJson, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var job = JobObject.TryCreate();
        using var proc = new Process { StartInfo = psi };
        try { proc.Start(); }
        catch (Exception ex) { return new RunResult(RunOutcome.Crashed, "", "Could not start: " + ex.Message); }
        if (job == null || !job.Assign(proc)) { /* still killed below by Kill(entireProcessTree) */ }

        using var timeout = new CancellationTokenSource(timeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var token = linked.Token;
        bool tooMuch = false;
        try
        {
            var outTask = ReadCappedAsync(proc.StandardOutput.BaseStream, MaxOutputBytes, () => tooMuch = true, token);
            var errTask = ReadCappedAsync(proc.StandardError.BaseStream, MaxErrorBytes, null, token);
            var input = Encoding.UTF8.GetBytes(requestJson);
            try
            {
                await proc.StandardInput.BaseStream.WriteAsync(input, token);
                proc.StandardInput.Close();
            }
            catch (IOException) { /* the plugin closed its input early; its reply still counts */ }

            byte[] output = await outTask;
            if (tooMuch) { Kill(proc, job); return new RunResult(RunOutcome.BadReply, "", $"Reply larger than {MaxOutputBytes / 1024} KB."); }
            await proc.WaitForExitAsync(token);
            string err = Encoding.UTF8.GetString(await errTask).Trim();
            string text = Encoding.UTF8.GetString(output).Trim().TrimStart('﻿');
            if (proc.ExitCode != 0)
                return new RunResult(RunOutcome.Crashed, "", $"Exited with code {proc.ExitCode}" + (err.Length > 0 ? ": " + OneLine(err) : "."));
            if (text.Length == 0)
                return new RunResult(RunOutcome.BadReply, "", "No reply on standard output" + (err.Length > 0 ? ": " + OneLine(err) : "."));
            return new RunResult(RunOutcome.Ok, text, $"{sw.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException)
        {
            Kill(proc, job);
            return ct.IsCancellationRequested
                ? new RunResult(RunOutcome.Cancelled, "", "")
                : new RunResult(RunOutcome.TimedOut, "", $"No reply within {timeoutMs} ms.");
        }
        catch (Exception ex)
        {
            Kill(proc, job);
            return new RunResult(RunOutcome.Crashed, "", ex.Message);
        }
    }

    private static string OneLine(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length > 300 ? s[..300] + "…" : s;
    }

    private static void Kill(Process proc, JobObject? job)
    {
        try { job?.Terminate(); } catch { }
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
    }

    /// <summary>Reads to the end, keeping at most <paramref name="max"/> bytes. Past that it calls <paramref name="overflow"/> and stops.</summary>
    private static async Task<byte[]> ReadCappedAsync(Stream s, int max, Action? overflow, CancellationToken ct)
    {
        var ms = new MemoryStream();
        var buf = new byte[16384];
        while (true)
        {
            int n = await s.ReadAsync(buf, ct);
            if (n == 0) break;
            int keep = Math.Min(n, max - (int)ms.Length);
            if (keep > 0) ms.Write(buf, 0, keep);
            if (keep < n)
            {
                if (overflow != null) { overflow(); break; }
                // stderr: keep draining so the plugin never blocks on a full pipe
            }
        }
        return ms.ToArray();
    }

    /// <summary>The only variables a plugin inherits (what Windows, PowerShell and Python need to start and find folders).</summary>
    internal static readonly string[] KeptEnvironment =
    {
        "SystemRoot", "SystemDrive", "windir", "ComSpec", "PATH", "PATHEXT", "TEMP", "TMP",
        "USERPROFILE", "USERNAME", "USERDOMAIN", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "ProgramData",
        "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",
        "PUBLIC", "ALLUSERSPROFILE", "COMPUTERNAME", "OS", "NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "PROCESSOR_LEVEL", "PROCESSOR_REVISION", "PSModulePath",
    };

    internal static ProcessStartInfo StartInfo(PluginInfo p)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = p.Folder,
        };
        switch (p.Kind)
        {
            case PluginKind.Exe:
                psi.FileName = p.EntryPath;
                break;
            case PluginKind.PowerShell:
                // Windows PowerShell 5.1, always there. Bypass applies to this one process only (Windows blocks
                // unsigned scripts by default). Standard input and output are switched to UTF-8 first, so
                // non-English queries and results survive.
                psi.FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
                    "[Console]::InputEncoding = [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; & '" +
                    EasyApp.Common.PowerShellText.EscapeSingleQuoted(p.EntryPath) + "'; exit $LASTEXITCODE" })
                    psi.ArgumentList.Add(a);
                break;
            case PluginKind.Python:
                var (exe, prefix) = FindPython() ?? throw new InvalidOperationException("Python was not found. Install it from python.org (with the py launcher).");
                psi.FileName = exe;
                foreach (var a in prefix) psi.ArgumentList.Add(a);
                // -E ignores PYTHON* variables, -s skips the user site folder (the script's own folder stays importable),
                // -B writes no .pyc files into the plugin folder (that would change its approved files), -X utf8 for
                // standard input and output.
                foreach (var a in new[] { "-E", "-s", "-B", "-X", "utf8", p.EntryPath }) psi.ArgumentList.Add(a);
                break;
        }
        // A minimal environment: tokens and secrets some users keep in environment variables never reach a plugin.
        var keep = KeptEnvironment.ToDictionary(n => n, n => psi.Environment.TryGetValue(n, out var v) ? v : null, StringComparer.OrdinalIgnoreCase);
        psi.Environment.Clear();
        foreach (var (name, value) in keep) if (value != null) psi.Environment[name] = value;
        psi.Environment["NOTHING_PLUGIN_API"] = PluginManifestLoader.ApiVersion.ToString();
        psi.Environment["NOTHING_PLUGIN_ID"] = p.Id;
        if (DataFolder?.Invoke(p) is { } data) psi.Environment["NOTHING_PLUGIN_DATA"] = data;
        return psi;
    }

    private static (string Exe, string[] Prefix)? _python;

    /// <summary>The py launcher, else python.exe on PATH, but never the Microsoft Store stub (it opens the Store).</summary>
    internal static (string Exe, string[] Prefix)? FindPython()
    {
        if (_python != null) return _python;
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Prepend(Environment.GetFolderPath(Environment.SpecialFolder.Windows))
            .Where(d => !d.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase)).ToList();
        string? Find(string name)
        {
            foreach (var d in dirs)
            {
                try { if (Path.IsPathFullyQualified(d) && File.Exists(Path.Combine(d, name))) return Path.Combine(d, name); }
                catch { /* a malformed PATH entry */ }
            }
            return null;
        }
        if (Find("py.exe") is { } py) return _python = (py, new[] { "-3" });
        if (Find("python.exe") is { } python) return _python = (python, Array.Empty<string>());
        return null;
    }
}

/// <summary>A Windows Job object: closing or terminating it ends every process in it.</summary>
internal sealed class JobObject : IDisposable
{
    private IntPtr _handle;

    private JobObject(IntPtr handle) => _handle = handle;

    public static JobObject? TryCreate()
    {
        IntPtr h = CreateJobObject(IntPtr.Zero, null);
        if (h == IntPtr.Zero) return null;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION | JOB_OBJECT_LIMIT_JOB_MEMORY,
            },
            JobMemoryLimit = (UIntPtr)(ulong)(1L << 30),
        };
        if (!SetInformationJobObject(h, 9 /* JobObjectExtendedLimitInformation */, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            CloseHandle(h);
            return null;
        }
        return new JobObject(h);
    }

    public bool Assign(Process p)
    {
        try { return AssignProcessToJobObject(_handle, p.Handle); }
        catch { return false; }
    }

    public void Terminate()
    {
        if (_handle != IntPtr.Zero) TerminateJobObject(_handle, 1);
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        CloseHandle(_handle); // KILL_ON_JOB_CLOSE ends anything still running
        _handle = IntPtr.Zero;
    }

    private const uint JOB_OBJECT_LIMIT_JOB_MEMORY = 0x200, JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x400, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
