using EasyApp.Common;

namespace EasyFile.Services;

/// <summary>Files' log: %LOCALAPPDATA%\EasyApp\logs\EasyFile.log (rolling, see <see cref="FileLog"/>).</summary>
public static class Log
{
    public static readonly FileLog Sink = AppLog.For("EasyFile");

    public static string LogPath => Sink.Path;

    public static void Info(string message) => Sink.Info(message);
    public static void Warn(string message) => Sink.Warn(message);
    public static void Error(string context, Exception? ex = null) => Sink.Error(context, ex);
    public static void Fatal(string context, Exception? ex = null) => Sink.Fatal(context, ex);
}
