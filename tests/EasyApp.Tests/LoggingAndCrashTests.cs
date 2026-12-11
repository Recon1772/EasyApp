using System.Text.Json;
using EasyApp.Common;
using EasyFile.Services;

namespace EasyApp.Tests;

/// <summary>v2.22.0: rolling logs in one folder, the keep-running rule, tabs after a crash, diagnostic info.</summary>
public class LoggingAndCrashTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public void FileLog_keeps_four_old_files_and_drops_the_oldest()
    {
        string path = Path.Combine(_t.Path, "app.log");
        var log = new FileLog(path);
        for (int round = 1; round <= 6; round++)
        {
            File.WriteAllText(path, $"round {round}" + new string('x', 1_000_001));
            log.Info("after " + round);
        }
        Assert.StartsWith("round 6", File.ReadAllText(log.OldPath(1)));
        Assert.StartsWith("round 3", File.ReadAllText(log.OldPath(4)));
        Assert.False(File.Exists(log.OldPath(5)));
        Assert.Equal(5, Directory.GetFiles(_t.Path, "app*.log").Length);
    }

    [Fact]
    public void FileLog_RecentProblems_returns_the_last_warnings_and_errors()
    {
        var log = new FileLog(Path.Combine(_t.Path, "app.log"));
        log.Info("fine");
        for (int i = 0; i < 12; i++) log.Warn("w" + i);
        log.Fatal("dead", new InvalidOperationException("boom"));
        var lines = log.RecentProblems(10);
        Assert.Equal(10, lines.Count);
        Assert.Contains("[FATAL] dead: InvalidOperationException: boom", lines[^1]);
        Assert.DoesNotContain(lines, l => l.Contains("[INFO]"));
        Assert.Empty(new FileLog(Path.Combine(_t.Path, "missing.log")).RecentProblems(10));
    }

    [Fact]
    public void AppLog_puts_every_log_in_one_folder_under_local_app_data()
    {
        Assert.EndsWith(Path.Combine("EasyApp", "logs"), AppLog.Folder);
        Assert.Equal(AppLog.Folder, Path.GetDirectoryName(Log.LogPath));
        Assert.Equal(AppLog.Folder, Path.GetDirectoryName(EasyStart.Services.Log.LogPath));
        Assert.Equal("EasyFile.log", Path.GetFileName(Log.LogPath));
    }

    [Fact]
    public void ErrorGuard_keeps_going_until_out_of_memory_or_a_loop()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var guard = new ErrorGuard(() => now);
        Assert.True(guard.CanContinue(new InvalidOperationException(), out var reason));
        Assert.Null(reason);
        Assert.False(guard.CanContinue(new OutOfMemoryException(), out reason));
        Assert.Equal("out of memory", reason);

        for (int i = 0; i < ErrorGuard.MaxErrors - 2; i++) Assert.True(guard.CanContinue(new Exception(), out _));
        Assert.False(guard.CanContinue(new Exception(), out reason)); // 21st within 10 s
        Assert.Equal("errors repeating in a loop", reason);

        now = now.AddSeconds(11); // the burst is over
        Assert.True(guard.CanContinue(new Exception(), out _));
    }

    [Fact]
    public void ErrorGuard_LogFatal_marks_a_terminating_error()
    {
        var log = new FileLog(Path.Combine(_t.Path, "app.log"));
        ErrorGuard.LogFatal(log, new InvalidOperationException("boom"), isTerminating: true);
        ErrorGuard.LogFatal(log, "not an exception", isTerminating: false);
        string text = File.ReadAllText(log.Path);
        Assert.Contains("[FATAL] Unhandled exception; the app is closing: InvalidOperationException: boom", text);
        Assert.Contains("[ERROR] Unhandled exception: Exception: not an exception", text);
    }

    [Fact]
    public void Session_without_CleanExit_counts_as_clean_and_false_round_trips()
    {
        var old = JsonSerializer.Deserialize<StateService.Session>("{\"panes\":[],\"activePane\":0}", ConfigService.Json)!;
        Assert.True(old.CleanExit); // files from before v2.22.0 behave as before

        string path = Path.Combine(_t.Path, "session.json");
        StateService.WriteJson(path, new StateService.Session { CleanExit = false });
        Assert.False(JsonSerializer.Deserialize<StateService.Session>(File.ReadAllText(path), ConfigService.Json)!.CleanExit);
    }

    [Fact]
    public void DiagnosticInfo_names_the_version_folders_and_logs()
    {
        string text = EasyStart.Services.DiagnosticInfo.Build();
        Assert.StartsWith("EasyStart ", text);
        Assert.Contains("Log folder:  " + EasyStart.Services.DiagnosticInfo.HideUserName(AppLog.Folder), text); // user name hidden (security #18)
        Assert.Contains(".NET:", text);
        Assert.Contains("EasyStart.log", text);
        Assert.Contains("EasyFile.log", text);
    }
}
