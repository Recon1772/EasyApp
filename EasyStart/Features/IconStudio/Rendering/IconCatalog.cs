using EasyStart.IconStudio.Models;

namespace EasyStart.IconStudio.Rendering;

public static class IconCatalog
{
    public static IReadOnlyList<IconDefinition> All { get; } = new List<IconDefinition>
    {
        // --- FOLDERS (14) ---
        new() { Id = "folder_default", Name = "Folder", Category = IconCategory.Folder, Subtitle = "Standard Directory", Tags = "folder dir directory" },
        new() { Id = "folder_documents", Name = "Documents", Category = IconCategory.Folder, Subtitle = "Docs & Reports", Tags = "documents docs files paper" },
        new() { Id = "folder_downloads", Name = "Downloads", Category = IconCategory.Folder, Subtitle = "Incoming Files", Tags = "downloads arrow save" },
        new() { Id = "folder_pictures", Name = "Pictures", Category = IconCategory.Folder, Subtitle = "Photos & Gallery", Tags = "pictures photos images gallery" },
        new() { Id = "folder_music", Name = "Music", Category = IconCategory.Folder, Subtitle = "Audio & Tracks", Tags = "music audio songs sound" },
        new() { Id = "folder_videos", Name = "Videos", Category = IconCategory.Folder, Subtitle = "Movies & Clips", Tags = "videos movies film play" },
        new() { Id = "folder_code", Name = "Projects / Code", Category = IconCategory.Folder, Subtitle = "Dev Repositories", Tags = "code dev git projects programming" },
        new() { Id = "folder_games", Name = "Games", Category = IconCategory.Folder, Subtitle = "Game Library", Tags = "games gaming controller play" },
        new() { Id = "folder_archive", Name = "Archive / Vault", Category = IconCategory.Folder, Subtitle = "Compressed & Backups", Tags = "archive vault zip backup" },
        new() { Id = "folder_cloud", Name = "Cloud / Sync", Category = IconCategory.Folder, Subtitle = "OneDrive & Sync", Tags = "cloud onedrive drive sync" },
        new() { Id = "folder_locked", Name = "Private", Category = IconCategory.Folder, Subtitle = "Secured Folder", Tags = "private lock security vault" },
        new() { Id = "folder_desktop", Name = "Desktop Dir", Category = IconCategory.Folder, Subtitle = "Desktop Workspace", Tags = "desktop workspace monitor" },
        new() { Id = "folder_favorites", Name = "Favorites", Category = IconCategory.Folder, Subtitle = "Pinned & Starred", Tags = "favorites star pinned" },
        new() { Id = "folder_work", Name = "Work", Category = IconCategory.Folder, Subtitle = "Office & Business", Tags = "work briefcase office" },

        // --- FILE TYPES (12) ---
        new() { Id = "file_generic", Name = "Generic File", Category = IconCategory.FileType, Subtitle = "Any File", Tags = "file generic blank", DefaultExtension = ".dat" },
        new() { Id = "file_text", Name = "Text / Note", Category = IconCategory.FileType, Subtitle = ".txt  .md  .log", Tags = "text markdown txt md note", DefaultExtension = ".txt" },
        new() { Id = "file_code", Name = "Source Code", Category = IconCategory.FileType, Subtitle = ".cs  .py  .js  .ts", Tags = "code script py cs js ts html", DefaultExtension = ".py" },
        new() { Id = "file_json", Name = "Config / Data", Category = IconCategory.FileType, Subtitle = ".json  .yaml  .xml", Tags = "json yaml xml config data", DefaultExtension = ".json" },
        new() { Id = "file_image", Name = "Image", Category = IconCategory.FileType, Subtitle = ".png  .jpg  .svg", Tags = "image png jpg webp svg photo", DefaultExtension = ".png" },
        new() { Id = "file_audio", Name = "Audio Track", Category = IconCategory.FileType, Subtitle = ".mp3  .wav  .flac", Tags = "audio mp3 wav flac music", DefaultExtension = ".mp3" },
        new() { Id = "file_video", Name = "Video Clip", Category = IconCategory.FileType, Subtitle = ".mp4  .mkv  .mov", Tags = "video mp4 mkv mov movie", DefaultExtension = ".mp4" },
        new() { Id = "file_pdf", Name = "PDF / Doc", Category = IconCategory.FileType, Subtitle = ".pdf  .docx", Tags = "pdf docx document book", DefaultExtension = ".pdf" },
        new() { Id = "file_archive", Name = "Archive", Category = IconCategory.FileType, Subtitle = ".zip  .rar  .7z", Tags = "archive zip rar 7z tar", DefaultExtension = ".zip" },
        new() { Id = "file_exe", Name = "Executable", Category = IconCategory.FileType, Subtitle = ".exe  .msi  .bat", Tags = "exe msi app binary program", DefaultExtension = ".bat" },
        new() { Id = "file_sheet", Name = "Spreadsheet", Category = IconCategory.FileType, Subtitle = ".csv  .xlsx", Tags = "csv xlsx table sheet", DefaultExtension = ".csv" },
        new() { Id = "file_font", Name = "Font File", Category = IconCategory.FileType, Subtitle = ".ttf  .otf  .woff", Tags = "font ttf otf typography", DefaultExtension = ".ttf" },

        // --- DESKTOP SYSTEM ICONS (6) ---
        new() { Id = "desktop_thispc", Name = "This PC", Category = IconCategory.Desktop, Subtitle = "My Computer", Tags = "this pc computer monitor", DefaultClsid = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}" },
        new() { Id = "desktop_recycle_empty", Name = "Recycle Bin (Empty)", Category = IconCategory.Desktop, Subtitle = "Empty Trash", Tags = "recycle bin trash empty", DefaultClsid = "{645FF040-5081-101B-9F08-00AA002F954E}" },
        new() { Id = "desktop_recycle_full", Name = "Recycle Bin (Full)", Category = IconCategory.Desktop, Subtitle = "Full Trash", Tags = "recycle bin trash full", DefaultClsid = "{645FF040-5081-101B-9F08-00AA002F954E}" },
        new() { Id = "desktop_user", Name = "User Files", Category = IconCategory.Desktop, Subtitle = "Home Profile", Tags = "user home profile", DefaultClsid = "{59031A47-3F72-44A7-89C5-5595FE6B30EE}" },
        new() { Id = "desktop_network", Name = "Network", Category = IconCategory.Desktop, Subtitle = "LAN & Devices", Tags = "network globe wifi lan", DefaultClsid = "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}" },
        new() { Id = "desktop_control", Name = "Control Panel", Category = IconCategory.Desktop, Subtitle = "System Controls", Tags = "control panel sliders settings", DefaultClsid = "{5399E694-6CE5-4D6C-8FCE-1D8870FDFA75}" },
        new() { Id = "desktop_drive", Name = "Drive", Category = IconCategory.Desktop, Subtitle = "Disk & USB Drives", Tags = "drive disk ssd hdd usb storage" },

        // --- APPS & SHORTCUTS (16) ---
        new() { Id = "app_browser", Name = "Web Browser", Category = IconCategory.App, Subtitle = "Edge / Chrome / Firefox", Tags = "browser web internet chrome edge firefox" },
        new() { Id = "app_terminal", Name = "Terminal", Category = IconCategory.App, Subtitle = "PowerShell / CMD", Tags = "terminal powershell cmd shell console" },
        new() { Id = "app_editor", Name = "Code Editor", Category = IconCategory.App, Subtitle = "VS Code / IDE", Tags = "vscode code ide editor studio" },
        new() { Id = "app_explorer", Name = "File Explorer", Category = IconCategory.App, Subtitle = "Explorer / Finder", Tags = "explorer files finder" },
        new() { Id = "app_music", Name = "Music Player", Category = IconCategory.App, Subtitle = "Spotify / Player", Tags = "spotify music player audio" },
        new() { Id = "app_video", Name = "Media Player", Category = IconCategory.App, Subtitle = "VLC / Video", Tags = "vlc video media player" },
        new() { Id = "app_mail", Name = "Mail", Category = IconCategory.App, Subtitle = "Outlook / Email", Tags = "mail email outlook inbox" },
        new() { Id = "app_calendar", Name = "Calendar", Category = IconCategory.App, Subtitle = "Schedule & Events", Tags = "calendar date schedule" },
        new() { Id = "app_chat", Name = "Messages", Category = IconCategory.App, Subtitle = "Discord / Teams / Chat", Tags = "chat discord teams slack messages" },
        new() { Id = "app_camera", Name = "Camera", Category = IconCategory.App, Subtitle = "Photo & Capture", Tags = "camera lens photo" },
        new() { Id = "app_notes", Name = "Notes", Category = IconCategory.App, Subtitle = "Notepad / Obsidian", Tags = "notes notepad obsidian journal" },
        new() { Id = "app_settings", Name = "Settings", Category = IconCategory.App, Subtitle = "Preferences", Tags = "settings gear preferences" },
        new() { Id = "app_calculator", Name = "Calculator", Category = IconCategory.App, Subtitle = "Math & Calc", Tags = "calculator math numbers" },
        new() { Id = "app_launcher", Name = "Game Launcher", Category = IconCategory.App, Subtitle = "Steam / Epic / Xbox", Tags = "steam epic xbox games launcher" },
        new() { Id = "app_store", Name = "App Store", Category = IconCategory.App, Subtitle = "Microsoft Store / Pkg", Tags = "store shop bag package" },
        new() { Id = "app_ai", Name = "AI / Assistant", Category = IconCategory.App, Subtitle = "Copilot / LLM", Tags = "ai spark assistant copilot" },
    };

    public static IconDefinition GetById(string? id)
        => All.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static string SuggestIconForAppName(string appName)
    {
        var lower = appName.ToLowerInvariant();
        if (lower.Contains("chrome") || lower.Contains("edge") || lower.Contains("firefox") || lower.Contains("brave") || lower.Contains("opera") || lower.Contains("browser")) return "app_browser";
        if (lower.Contains("terminal") || lower.Contains("powershell") || lower.Contains("cmd") || lower.Contains("bash") || lower.Contains("git bash")) return "app_terminal";
        if (lower.Contains("code") || lower.Contains("studio") || lower.Contains("idea") || lower.Contains("pycharm") || lower.Contains("cursor") || lower.Contains("sublime")) return "app_editor";
        if (lower.Contains("spotify") || lower.Contains("music") || lower.Contains("itunes") || lower.Contains("foobar")) return "app_music";
        if (lower.Contains("vlc") || lower.Contains("media") || lower.Contains("mpv") || lower.Contains("video") || lower.Contains("obs")) return "app_video";
        if (lower.Contains("mail") || lower.Contains("outlook") || lower.Contains("thunderbird")) return "app_mail";
        if (lower.Contains("calendar")) return "app_calendar";
        if (lower.Contains("discord") || lower.Contains("teams") || lower.Contains("slack") || lower.Contains("telegram") || lower.Contains("whatsapp") || lower.Contains("chat")) return "app_chat";
        if (lower.Contains("camera")) return "app_camera";
        if (lower.Contains("notepad") || lower.Contains("obsidian") || lower.Contains("notion") || lower.Contains("onenote")) return "app_notes";
        if (lower.Contains("setting") || lower.Contains("control") || lower.Contains("config")) return "app_settings";
        if (lower.Contains("calc")) return "app_calculator";
        if (lower.Contains("steam") || lower.Contains("epic") || lower.Contains("xbox") || lower.Contains("game") || lower.Contains("gog")) return "app_launcher";
        if (lower.Contains("store") || lower.Contains("market")) return "app_store";
        // "ai" only as a whole word, so names like "Paint" or "Maintenance" don't match.
        bool aiWord = lower.Split(' ', '-', '_', '.', '(', ')').Contains("ai");
        if (lower.Contains("copilot") || lower.Contains("gpt") || lower.Contains("claude") || lower.Contains("gemini") || aiWord) return "app_ai";
        if (lower.Contains("explorer") || lower.Contains("files")) return "app_explorer";
        return "app_store";
    }
}
