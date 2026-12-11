namespace EasyApp.Common;

/// <summary>
/// Where the apps keep their data. Normally %APPDATA% / %LOCALAPPDATA%; in portable mode (a file named
/// portable.txt next to the exe) everything goes in a Data folder next to the exe instead.
/// </summary>
public static class AppPaths
{
    public const string PortableMarker = "portable.txt";

    /// <summary>The Data folder next to the exe when portable.txt is there, otherwise null.</summary>
    public static readonly string? PortableRoot = PortableRootFor(AppContext.BaseDirectory);

    public static bool IsPortable => PortableRoot != null;

    public static string? PortableRootFor(string exeFolder) =>
        File.Exists(Path.Combine(exeFolder, PortableMarker)) ? Path.Combine(exeFolder, "Data") : null;

    /// <summary>%APPDATA%\&lt;app&gt; (settings, logs), or Data\&lt;app&gt; in portable mode.</summary>
    public static string Roaming(string app) =>
        Path.Combine(PortableRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), app);

    /// <summary>%LOCALAPPDATA%\&lt;app&gt; (caches), or Data\Local\&lt;app&gt; in portable mode.</summary>
    public static string Local(string app) =>
        Path.Combine(PortableRoot is { } p ? Path.Combine(p, "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), app);
}
