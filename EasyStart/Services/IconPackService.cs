using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EasyStart.Services;

/// <summary>
/// Icon packs exported by Icon Studio ("Export full icon pack": a folder with ICO\&lt;id&gt;.ico and
/// PNG_512\&lt;id&gt;.png). The active profile picks a pack folder; pinned apps, folders and groups get the
/// pack icon that matches them (automatically, or one picked per item). Anything the pack lacks keeps its
/// original icon. Only reads files; Icon Studio itself is never loaded for this.
/// </summary>
public static class IconPackService
{
    /// <summary>An icon in a pack: Icon Studio's catalog id, its name, and words that match it.</summary>
    public sealed record PackIcon(string Id, string Name, bool IsFolder, string[] Words);

    /// <summary>Override value meaning "keep the original icon" for this item.</summary>
    public const string Original = "original";

    // The app and folder icons of Icon Studio's catalog (Rendering/IconCatalog.cs). Ids are file names in a pack.
    public static readonly PackIcon[] Icons =
    {
        new("folder_default", "Folder", true, new[] { "folder" }),
        new("folder_documents", "Documents", true, new[] { "documents", "docs", "paper" }),
        new("folder_downloads", "Downloads", true, new[] { "downloads", "download" }),
        new("folder_pictures", "Pictures", true, new[] { "pictures", "photos", "images", "gallery", "screenshots" }),
        new("folder_music", "Music", true, new[] { "music", "audio", "songs" }),
        new("folder_videos", "Videos", true, new[] { "videos", "movies", "films", "clips" }),
        new("folder_code", "Projects / Code", true, new[] { "code", "dev", "git", "projects", "repos", "source", "src" }),
        new("folder_games", "Games", true, new[] { "games", "gaming", "play" }),
        new("folder_archive", "Archive / Vault", true, new[] { "archive", "backup", "backups", "old" }),
        new("folder_cloud", "Cloud / Sync", true, new[] { "cloud", "onedrive", "dropbox", "sync", "google drive" }),
        new("folder_locked", "Private", true, new[] { "private", "secret", "vault" }),
        new("folder_desktop", "Desktop", true, new[] { "desktop" }),
        new("folder_favorites", "Favorites", true, new[] { "favorites", "favourites", "starred" }),
        new("folder_work", "Work", true, new[] { "work", "office", "business", "study", "school", "uni" }),
        new("desktop_drive", "Drive", true, new[] { "drive", "disk", "usb" }),
        new("app_browser", "Web Browser", false, new[] { "chrome", "edge", "firefox", "brave", "opera", "vivaldi", "browser" }),
        new("app_terminal", "Terminal", false, new[] { "terminal", "powershell", "cmd", "bash", "wsl", "console" }),
        new("app_editor", "Code Editor", false, new[] { "code", "studio", "idea", "pycharm", "cursor", "sublime", "rider", "notepad++" }),
        new("app_explorer", "File Explorer", false, new[] { "explorer", "files", "easyfile" }),
        new("app_music", "Music Player", false, new[] { "spotify", "music", "itunes", "foobar", "tidal" }),
        new("app_video", "Media Player", false, new[] { "vlc", "media", "mpv", "video", "obs", "netflix" }),
        new("app_mail", "Mail", false, new[] { "mail", "outlook", "thunderbird" }),
        new("app_calendar", "Calendar", false, new[] { "calendar" }),
        new("app_chat", "Messages", false, new[] { "discord", "teams", "slack", "telegram", "whatsapp", "signal", "chat", "zoom" }),
        new("app_camera", "Camera", false, new[] { "camera" }),
        new("app_notes", "Notes", false, new[] { "notepad", "obsidian", "notion", "onenote", "notes", "word", "anki" }),
        new("app_settings", "Settings", false, new[] { "settings", "control panel", "config" }),
        new("app_calculator", "Calculator", false, new[] { "calculator", "calc" }),
        new("app_launcher", "Game Launcher", false, new[] { "steam", "epic", "xbox", "game", "gog", "battle.net" }),
        new("app_store", "App Store", false, new[] { "store", "winget" }),
        new("app_ai", "AI / Assistant", false, new[] { "copilot", "gpt", "chatgpt", "claude", "gemini", "ai" }),
    };

    public static PackIcon? Get(string? id) => Icons.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    // ---- Matching (pure) ------------------------------------------------------------------------

    /// <summary>The pack icon for an app, from its name and program file, or null when nothing fits.</summary>
    public static string? MatchApp(string name, string target)
    {
        string exe = Path.GetFileNameWithoutExtension(target ?? "");
        return Match(false, (name ?? "") + " " + exe);
    }

    /// <summary>The pack icon for a folder: Windows' own folders by path, then by its name, else the plain folder.</summary>
    public static string MatchFolder(string path)
    {
        string p = (path ?? "").TrimEnd('\\');
        if (p.Length == 2 && p[1] == ':') return "desktop_drive";
        foreach (var (folder, id) in KnownFolders())
            if (folder.Length > 0 && string.Equals(folder.TrimEnd('\\'), p, StringComparison.OrdinalIgnoreCase)) return id;
        return Match(true, Path.GetFileName(p)) ?? "folder_default";
    }

    /// <summary>The pack icon for a group (by its name), or null: groups have no icon of their own.</summary>
    public static string? MatchGroup(string name) => Match(true, name);

    private static IEnumerable<(string, string)> KnownFolders()
    {
        static string F(Environment.SpecialFolder f) { try { return Environment.GetFolderPath(f); } catch { return ""; } }
        yield return (F(Environment.SpecialFolder.MyDocuments), "folder_documents");
        yield return (F(Environment.SpecialFolder.MyPictures), "folder_pictures");
        yield return (F(Environment.SpecialFolder.MyMusic), "folder_music");
        yield return (F(Environment.SpecialFolder.MyVideos), "folder_videos");
        yield return (F(Environment.SpecialFolder.DesktopDirectory), "folder_desktop");
        yield return (Path.Combine(F(Environment.SpecialFolder.UserProfile), "Downloads"), "folder_downloads");
    }

    /// <summary>
    /// First icon of the kind with a word that starts a word of <paramref name="text"/> ("calc" → "Calculator");
    /// words of up to 4 letters must match a whole word ("chat" not in "ChatGPT"), and two-word entries ("control panel") the phrase.
    /// </summary>
    private static string? Match(bool folder, string text)
    {
        var tokens = (text ?? "").ToLowerInvariant().Split(new[] { ' ', '-', '_', '(', ')', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return null;
        string phrase = " " + string.Join(' ', tokens) + " ";
        foreach (var icon in Icons.Where(i => i.IsFolder == folder && i.Id != "folder_default"))
            foreach (var w in icon.Words)
            {
                bool hit = w.Contains(' ') ? phrase.Contains(" " + w + " ")
                    : w.Length <= 4 ? tokens.Contains(w)
                    : tokens.Any(t => t.StartsWith(w, StringComparison.Ordinal));
                if (hit) return icon.Id;
            }
        return null;
    }

    /// <summary>
    /// The icon id to show for an item: its own choice when it has one (<see cref="Original"/> = none),
    /// else the automatic match when the pack is used for the whole profile, else none.
    /// </summary>
    public static string? Resolve(IReadOnlyDictionary<string, string>? overrides, bool all, string key, Func<string?> auto)
    {
        if (overrides != null && overrides.TryGetValue(key, out var chosen))
            return chosen == Original ? null : chosen;
        return all ? auto() : null;
    }

    public static string PinKey(PinEntry p) => "pin:" + p.Target;
    public static string FolderKey(string path) => "folder:" + path;
    public static string GroupKey(PinGroup g) => "group:" + g.Id;

    /// <summary>The file for an icon in a pack folder (PNG first, it is sharper), or null when the pack lacks it.</summary>
    public static string? IconFile(string? packDir, string? id)
    {
        if (string.IsNullOrWhiteSpace(packDir) || string.IsNullOrEmpty(id)) return null;
        foreach (var f in new[]
                 {
                     Path.Combine(packDir, "PNG_512", id + ".png"), Path.Combine(packDir, "ICO", id + ".ico"),
                     Path.Combine(packDir, id + ".png"), Path.Combine(packDir, id + ".ico"),
                 })
        {
            try { if (File.Exists(f)) return f; } catch { }
        }
        return null;
    }

    /// <summary>A folder looks like an Icon Studio pack when it has at least one known icon in it.</summary>
    public static bool LooksLikePack(string dir) => Icons.Any(i => IconFile(dir, i.Id) != null);

    // ---- Loading ------------------------------------------------------------------------------

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Loads a pack icon off the UI thread; <paramref name="done"/> runs on the UI thread with the image, or with
    /// null when the file is missing or unreadable (the item then keeps its original icon).
    /// </summary>
    public static void Load(string? packDir, string? id, Action<ImageSource?> done)
    {
        string? file = id == null || string.IsNullOrWhiteSpace(packDir) ? null : Path.Combine(packDir, id); // cheap key; the real file is found off the UI thread
        if (file == null) { done(null); return; }
        if (Cache.TryGetValue(file, out var hit)) { done(hit); return; }
        var dispatcher = Application.Current.Dispatcher;
        Task.Run(() =>
        {
            var img = Cache.GetOrAdd(file, _ => Decode(IconFile(packDir, id)));
            dispatcher.BeginInvoke(() => done(img));
        });
    }

    /// <summary>Forget loaded icons (another pack picked, or the pack's files changed).</summary>
    public static void ClearCache() => Cache.Clear();

    private static ImageSource? Decode(string? file)
    {
        if (file == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(file);
            bmp.DecodePixelWidth = 96; // tiles show at most 40 DIP; 96 px stays sharp at 200 % scaling
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Log.Warn($"Icon pack image unreadable, using the original icon: {file}: {ex.Message}");
            return null;
        }
    }
}
