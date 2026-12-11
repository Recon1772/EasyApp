namespace EasyApp.Common;

/// <summary>
/// Decides whether the app can carry on after an error nothing else caught on the UI thread (the action that threw
/// has already stopped). Going on isn't safe when memory has run out or errors repeat in a loop
/// (more than 20 in 10 seconds): then the app should be allowed to crash.
/// </summary>
public sealed class ErrorGuard
{
    public const int MaxErrors = 20;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly Queue<DateTime> _recent = new();
    private readonly Func<DateTime> _now;

    public ErrorGuard(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.UtcNow);

    /// <summary>True to keep running; false (with <paramref name="reason"/>) when the app should stop.</summary>
    public bool CanContinue(Exception ex, out string? reason)
    {
        var now = _now();
        _recent.Enqueue(now);
        while (_recent.Peek() < now - Window) _recent.Dequeue();
        reason = ex is OutOfMemoryException ? "out of memory"
            : _recent.Count > MaxErrors ? "errors repeating in a loop"
            : null;
        return reason == null;
    }

    /// <summary>Logs an error that will end the process (AppDomain.UnhandledException); nothing can keep it alive there.</summary>
    public static void LogFatal(FileLog log, object exceptionObject, bool isTerminating) =>
        (isTerminating ? (Action<string, Exception?>)log.Fatal : log.Error)(
            isTerminating ? "Unhandled exception; the app is closing" : "Unhandled exception",
            exceptionObject as Exception ?? new Exception(exceptionObject?.ToString()));
}
