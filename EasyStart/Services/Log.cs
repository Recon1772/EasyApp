using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>EasyStart's log: %LOCALAPPDATA%\EasyApp\logs\EasyStart.log (rolling, see <see cref="FileLog"/>).</summary>
public static class Log
{
    internal static readonly FileLog Sink = AppLog.For("EasyStart");

    public static string LogPath => Sink.Path;

    /// <summary>EASYSTART_PERF=1 logs every menu open and search key press with its timing.</summary>
    public static readonly bool Verbose = Environment.GetEnvironmentVariable("EASYSTART_PERF") == "1";

    public static void Info(string message) => Sink.Info(message);
    public static void Warn(string message) => Sink.Warn(message);
    public static void Error(string context, Exception? ex = null) => Sink.Error(context, ex);
    public static void Fatal(string context, Exception? ex = null) => Sink.Fatal(context, ex);
}
