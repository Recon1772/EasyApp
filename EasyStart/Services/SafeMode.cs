namespace EasyStart.Services;

/// <summary>
/// Notices runs that ended without a clean exit (a crash, or being killed) and starts in safe mode after
/// <see cref="CrashLimit"/> of them in a row, or when started with --safe-mode. Safe mode turns off the
/// widgets and every search plugin for this run only; the settings themselves are not changed.
/// State lives in %APPDATA%\EasyStart\run-state.txt: "running &lt;crashes&gt; &lt;pid&gt;" while running, "clean" after.
/// </summary>
public static class SafeMode
{
    public const int CrashLimit = 2;
    public const string Argument = "--safe-mode";

    private static string StatePath => Path.Combine(ConfigService.DataDir, "run-state.txt");

    public static bool IsOn { get; private set; }

    /// <summary>Why safe mode is on, as part of a sentence ("it closed unexpectedly 2 times in a row").</summary>
    public static string Reason { get; private set; } = "";

    /// <summary>Unclean exits in a row before this run, from the state file's text (null when there is none).</summary>
    public static int CrashesBefore(string? state)
    {
        var parts = (state ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts[0] != "running") return 0;   // missing, or the last run exited cleanly
        int earlier = parts.Length > 1 && int.TryParse(parts[1], out int n) && n >= 0 ? n : 0;
        return earlier + 1;                                          // the last run never got to its clean exit
    }

    /// <summary>Call once at startup, after the single-instance check.</summary>
    public static void Begin(bool requested)
    {
        string? state = null;
        try { if (File.Exists(StatePath)) state = EasyApp.Common.SharedSettingsFile.ReadWithRetry(StatePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not read {StatePath}: {ex.Message}"); }
        int crashes = CrashesBefore(state);
        if (requested) { IsOn = true; Reason = "it was started with the safe mode shortcut"; }
        else if (crashes >= CrashLimit) { IsOn = true; Reason = $"it closed unexpectedly {crashes} times in a row"; }
        Write($"running {crashes} {Environment.ProcessId}");
        if (crashes > 0) Log.Warn($"The last {crashes} run(s) ended without a clean exit");
        if (IsOn) Log.Warn($"Starting in safe mode because {Reason}: widgets and search plugins are off for this run");
    }

    /// <summary>Call on a clean exit. Only clears the state this process wrote (a replacement instance may already run).</summary>
    public static void End()
    {
        try
        {
            if (File.Exists(StatePath) && EasyApp.Common.SharedSettingsFile.ReadWithRetry(StatePath).Split(' ').LastOrDefault()?.Trim() == Environment.ProcessId.ToString())
                Write("clean");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not read {StatePath}: {ex.Message}"); }
    }

    private static void Write(string text)
    {
        try
        {
            WriteWithRetry(StatePath, text);
        }
        catch (Exception ex) { Log.Warn($"Could not write {StatePath}: {ex.Message}"); }
    }

    /// <summary>Writes the file, retrying for about a second while another program (a virus scanner, a backup) has it open.</summary>
    public static void WriteWithRetry(string path, string text)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { AtomicFile.WriteAllText(path, text); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 6) { Thread.Sleep(200); }
        }
    }
}
