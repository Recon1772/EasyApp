using System.IO;
using EasyApp.Common;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// Icon Studio's log: %LOCALAPPDATA%\EasyApp\logs\IconStudio.log, next to the apps' logs.
/// The elevated helper writes here too, so failures it hits are not lost when it exits.
/// </summary>
public static class IconStudioLog
{
    private static readonly FileLog Sink = AppLog.For("IconStudio");

    public static string LogPath => Sink.Path;

    public static void Info(string message) => Sink.Info(message);
    public static void Warn(string message) => Sink.Warn(message);
    public static void Error(string context, Exception? ex = null) => Sink.Error(context, ex);
}
