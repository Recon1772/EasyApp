using System.Windows.Media;
using EasyStart.Search;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>Anything that can appear in search results and be launched.</summary>
public abstract class LaunchItem : ObservableObject
{
    public string Name { get; init; } = "";
    public string Keywords { get; init; } = "";
    public virtual string Kind => "";
    public virtual string? Glyph => null;
    public virtual ImageSource? Icon => null;
    public virtual bool CanRunAsAdmin => false;
    public virtual bool CanPin => false;
    public virtual bool CanOpenLocation => false;
    /// <summary>The search-results group this kind of item belongs to.</summary>
    public virtual SearchGroup DefaultGroup => SearchGroup.None;
    /// <summary>An information line: shown, but never selected or launched.</summary>
    public virtual bool IsNotice => false;
    /// <summary>
    /// Stable id for learned ranking and aliases ("app:…", "file:…", "settings:…", "shortcut:…"), saved in
    /// config, so never change the format. Null: the result neither learns nor takes an alias.
    /// </summary>
    public virtual string? HistoryKey => null;

    /// <summary>The group it is shown under in the current results (set by <see cref="SearchRanker.Rank"/>).</summary>
    public SearchGroup ShownGroup { get; set; }

    public string GroupTitle => ShownGroup switch
    {
        SearchGroup.Top => "TOP RESULT",
        SearchGroup.Processes => "RUNNING APPS",
        SearchGroup.Apps => "APPS",
        SearchGroup.Workspaces => "WORKSPACES",
        SearchGroup.Windows => "WINDOWS",
        SearchGroup.Settings => "SETTINGS",
        SearchGroup.System => "SYSTEM",
        SearchGroup.Documents => "DOCUMENTS",
        SearchGroup.Media => "PICTURES & MEDIA",
        SearchGroup.Folders => "FOLDERS",
        SearchGroup.Bookmarks => "BOOKMARKS",
        SearchGroup.Clipboard => "CLIPBOARD",
        SearchGroup.Calculator => "CALCULATOR",
        SearchGroup.Dates => "DATES",
        SearchGroup.Symbols => "EMOJI & SYMBOLS",
        SearchGroup.Colours => "COLOUR",
        SearchGroup.Plugins => "PLUGINS",
        SearchGroup.Commands => "RUN",
        SearchGroup.Web => "WEB",
        _ => "",
    };
}

/// <summary>An installed app: a Start-menu shortcut or a packaged (shell:AppsFolder) app.</summary>
public sealed class AppEntry : LaunchItem
{
    private IconService.IconPair? _icons;
    private bool _requested;

    /// <summary>Shortcut path, or "shell:AppsFolder\..." for packaged apps.</summary>
    public string Target { get; init; } = "";
    public string Folder { get; init; } = "";
    public bool IsShellApp => Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

    public override string Kind => "App";
    public override string Glyph => "";
    public override bool CanRunAsAdmin => !IsShellApp;
    public override bool CanPin => true;
    public override bool CanOpenLocation => !IsShellApp;
    public override SearchGroup DefaultGroup => SearchGroup.Apps;
    public override string HistoryKey => "app:" + Target;

    public char Letter
    {
        get
        {
            char c = Name.Length > 0 ? char.ToUpperInvariant(Name[0]) : '#';
            return c is >= 'A' and <= 'Z' ? c : '#';
        }
    }

    /// <summary>Lazily requests the icon the first time a view binds to it.</summary>
    public override ImageSource? Icon
    {
        get
        {
            if (!_requested)
            {
                _requested = true;
                IconService.Request(Target, pair => { _icons = pair; OnPropertyChanged(nameof(Icon)); });
            }
            if (_icons == null) return null;
            return IconService.Greyscale ? _icons.Grey : _icons.Color;
        }
    }

    public void RefreshIcon() => OnPropertyChanged(nameof(Icon));
}

/// <summary>A tile in the pinned grid: an app, a folder (opens in Files) or a web address.</summary>
public sealed class PinTile : LaunchItem
{
    private IconService.IconPair? _icons;
    private bool _requested;

    public PinEntry Entry { get; init; } = new();
    /// <summary>The installed app, for app pins.</summary>
    public AppEntry? App { get; init; }

    public bool IsApp => App != null;
    public bool IsFolder => Entry.Kind == PinLayout.Folder;
    public bool IsUrl => Entry.Kind == PinLayout.Url;
    /// <summary>A workspace pin: <see cref="Target"/> is the workspace id.</summary>
    public bool IsWorkspace => Entry.Kind == PinLayout.Workspace;
    public string Target => Entry.Target;
    public string Tip => IsApp ? Name : IsWorkspace ? Name + "\nWorkspace" : Name + "\n" + Target;
    /// <summary>The hover arrow that opens the jump list (apps only, when jump lists are on).</summary>
    public bool ShowJumpArrow => IsApp && ConfigService.Current.ShowJumpLists;

    /// <summary>What the icon template binds to: the app itself, so its lazily loaded icon updates the tile.</summary>
    public LaunchItem IconSource => (LaunchItem?)App ?? this;

    public override string Kind => IsFolder ? "Folder" : IsUrl ? "Link" : IsWorkspace ? "Workspace" : "App";
    public override string Glyph => IsFolder ? "" : IsWorkspace ? "" : ""; // folder / view all / globe

    /// <summary>Folders get their shell icon; links keep the globe glyph.</summary>
    public override ImageSource? Icon
    {
        get
        {
            if (!IsFolder) return null;
            if (!_requested)
            {
                _requested = true;
                IconService.Request(Entry.Target, pair => { _icons = pair; OnPropertyChanged(nameof(Icon)); });
            }
            if (_icons == null) return null;
            return IconService.Greyscale ? _icons.Grey : _icons.Color;
        }
    }

    public void RefreshIcon() => OnPropertyChanged(nameof(Icon));

    private ImageSource? _packIcon;
    /// <summary>The icon pack's icon for this tile, shown instead of its own; null keeps the original.</summary>
    public ImageSource? PackIcon
    {
        get => _packIcon;
        set { if (Set(ref _packIcon, value)) { OnPropertyChanged(nameof(HasPackIcon)); OnPropertyChanged(nameof(ShowOriginalIcon)); } }
    }
    public bool HasPackIcon => _packIcon != null;
    public bool ShowOriginalIcon => _packIcon == null;
}

/// <summary>One page dot under the pinned grid.</summary>
public sealed class PageDot
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public bool IsCurrent { get; init; }
}

public sealed class ShortcutItem : LaunchItem
{
    public string Id { get; init; } = "";
    public string Group { get; init; } = "";
    public string GlyphCode { get; init; } = "";
    public Action Execute { get; init; } = () => { };
    /// <summary>When set, a confirmation dialog with this text is shown before running.</summary>
    public string? Confirm { get; init; }
    /// <summary>Run after the menu has hidden and focus has returned to the previous window.</summary>
    public bool NeedsPreviousFocus { get; init; }
    public bool IsPower => Group == "Power";
    /// <summary>Optional shorter label for tight spaces (power grid).</summary>
    public string? Short { get; init; }
    public string Label => Short ?? Name;

    public override string Kind => Group == "Power" ? "Power" : "System";
    public override string Glyph => GlyphCode;
    public override SearchGroup DefaultGroup => SearchGroup.System;
    public override string HistoryKey => "shortcut:" + Id;
}

/// <summary>A row in the command palette (Ctrl+Shift+P).</summary>
public sealed class CommandItem : LaunchItem
{
    public EasyApp.Common.Command Command { get; init; } = null!;
    /// <summary>Shows the shortcut, or the category when there is none.</summary>
    public override string Kind => Command.GestureText.Length > 0 ? Command.GestureText : Command.Category.ToUpperInvariant();
    public override string Glyph => "";
}

public sealed class SettingsPageItem : LaunchItem
{
    public string Uri { get; init; } = "";
    public override string Kind => "Settings";
    public override SearchGroup DefaultGroup => SearchGroup.Settings;
    public override string HistoryKey => "settings:" + Uri;
    public override string Glyph => "";
}

/// <summary>One clipboard-history entry, shown in the Clipboard view and in search results.</summary>
public sealed class ClipItem : LaunchItem
{
    public ClipEntry Entry { get; init; } = new();
    public string When { get; init; } = "";
    public bool Pinned => Entry.Pinned;

    public override string Kind => "Clip";
    public override string Glyph => Entry.Pinned ? "" : ""; // pin / paste
    public override SearchGroup DefaultGroup => SearchGroup.Clipboard;

    /// <summary>One line: whitespace collapsed, cut to a sensible length.</summary>
    public static string Preview(string text)
    {
        string s = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 160 ? s[..160] + "…" : s;
    }
}

public sealed class FolderItem : ObservableObject
{
    private ImageSource? _packIcon;
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public string Glyph { get; init; } = "";
    public bool IsUser { get; init; }
    /// <summary>The icon pack's icon, shown instead of the glyph; null keeps the glyph.</summary>
    public ImageSource? PackIcon
    {
        get => _packIcon;
        set { if (Set(ref _packIcon, value)) { OnPropertyChanged(nameof(HasPackIcon)); OnPropertyChanged(nameof(ShowGlyph)); } }
    }
    public bool HasPackIcon => _packIcon != null;
    public bool ShowGlyph => _packIcon == null;
}

public sealed class RecentItem
{
    public string Name { get; init; } = "";
    public string LinkPath { get; init; } = "";
    public string Target { get; init; } = "";
    public string When { get; init; } = "";
}

public sealed class LetterHeader
{
    public string Letter { get; init; } = "";
}

public sealed class LetterItem
{
    public string Letter { get; init; } = "";
    public bool Enabled { get; init; }
}

public sealed class ShortcutGroup
{
    public string Title { get; init; } = "";
    public List<ShortcutItem> Items { get; init; } = new();
}
