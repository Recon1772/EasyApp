using System.Windows.Media;
using EasyFile.Core.Git;
using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.ViewModels;

public enum ItemSource { FileSystem, Archive, RecycleBin, Drive, Parent, Remote }

/// <summary>One row in a file list. Plain properties are set once; Icon, Size and Git change later.</summary>
public sealed class FileItem : ObservableObject
{
    private ImageSource? _icon;
    private bool _iconRequested;
    private long _size;
    private GitStatus _git;

    public FileItem(string name, string fullPath, bool isDirectory, long size, DateTime modified, DateTime created, FileAttributes attributes,
        ItemSource source = ItemSource.FileSystem)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        _size = size;
        Modified = modified;
        Created = created;
        Attributes = attributes;
        Source = source;
        Category = source == ItemSource.Drive ? FileCategory.Drive : FileTypes.Classify(name, isDirectory);
        Extension = isDirectory ? "" : Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
    }

    public string Name { get; }

    /// <summary>The name as shown in the list: without the extension when "show file name extensions" is off.</summary>
    public string DisplayName => NameShown(Name, IsDirectory || Source is ItemSource.Drive or ItemSource.Parent, ConfigService.Current.ShowExtensions);

    /// <summary>Drops the last extension of a file name; folders, ".gitignore"-style names and names without one stay whole.</summary>
    public static string NameShown(string name, bool isContainer, bool showExtensions)
    {
        if (showExtensions || isContainer) return name;
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[..dot] : name;
    }

    /// <summary>The extensions setting changed: rows on screen redraw their name.</summary>
    internal void ExtensionsChanged() { Raise(nameof(DisplayName)); Raise(nameof(AccessibleName)); }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public DateTime Modified { get; private set; }
    public DateTime Created { get; private set; }
    public FileAttributes Attributes { get; private set; }
    public ItemSource Source { get; }
    public FileCategory Category { get; }
    public string Extension { get; }

    /// <summary>Second line / extra column: search hit, original location, drive label…</summary>
    public string? Detail { get; init; }
    public string? ArchiveKey { get; init; }
    /// <summary>Content-search hit: the first matching line (1-based), 0 otherwise.</summary>
    public int SearchLine { get; init; }
    public RecycledItem? Recycled { get; init; }
    public long DriveTotal { get; init; }
    public long DriveFree { get; init; }
    public double DriveUsedFraction => DriveTotal > 0 ? 1 - (double)DriveFree / DriveTotal : 0;
    public bool IsDrive => Source == ItemSource.Drive;

    /// <summary>Folders and drives navigate; archive folders navigate inside the archive.</summary>
    public bool IsContainer => IsDirectory || Source == ItemSource.Drive;

    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;
    public bool IsLink => (Attributes & FileAttributes.ReparsePoint) != 0;
    public double RowOpacity => IsHidden || Git == GitStatus.Ignored ? 0.5 : 1;

    public long Size
    {
        get => _size;
        set { if (Set(ref _size, value)) { Raise(nameof(SizeText)); Raise(nameof(AccessibleName)); } }
    }

    public string SizeText => IsDrive ? $"{Format.Size(DriveFree)} free of {Format.Size(DriveTotal)}"
        : IsDirectory ? (_size >= 0 ? Format.Size(_size) : "") : Format.Size(_size);

    public string ModifiedText => Format.Date(Modified);

    public string TypeText => IsDrive ? "Drive" : IsDirectory ? (IsLink ? "Folder link" : "Folder")
        : Extension.Length == 0 ? "File" : Extension.ToUpperInvariant() + " file";

    /// <summary>What a screen reader says for the row: the list reports rows as single items, not cells.</summary>
    public string AccessibleName => IsDrive
        ? string.Join(", ", new[] { DisplayName, Detail }.Where(p => !string.IsNullOrEmpty(p)))
        : string.Join(", ", new[] { DisplayName, TypeText, SizeText, Modified > DateTime.MinValue ? "modified " + ModifiedText : "" }.Where(p => p.Length > 0));

    public string Glyph => IconService.GlyphFor(Category);

    public string CategoryBrushKey => "Cat" + Category + "Brush";

    public GitStatus Git
    {
        get => _git;
        set { if (Set(ref _git, value)) { Raise(nameof(GitMark)); Raise(nameof(RowOpacity)); } }
    }

    public string GitMark => _git switch
    {
        GitStatus.Modified => "M",
        GitStatus.New => "U",
        GitStatus.Conflict => "!",
        GitStatus.Ignored => "·",
        _ => "",
    };

    private CloudState _cloud;
    /// <summary>Sync status in a cloud-synced folder (OneDrive…); None elsewhere.</summary>
    public CloudState Cloud
    {
        get => _cloud;
        set { if (Set(ref _cloud, value)) { Raise(nameof(CloudGlyph)); Raise(nameof(CloudTip)); } }
    }

    public string CloudGlyph => _cloud switch
    {
        CloudState.Available => "",   // circle with tick
        CloudState.AlwaysKeep => "",  // filled circle with tick
        CloudState.OnlineOnly => "",  // cloud
        CloudState.Syncing => "",     // sync arrows
        CloudState.Error => "",       // error
        _ => "",
    };

    public string? CloudTip => _cloud == CloudState.None ? null : CloudFiles.Describe(_cloud);

    /// <summary>Real shell icon. Loaded on first access, so only rows that are on screen pay for it.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (!_iconRequested && IconService.UseRealIcons)
            {
                _iconRequested = true;
                IconService.Request(this);
            }
            return _icon;
        }
        set => Set(ref _icon, value);
    }

    /// <summary>Same entry as <paramref name="fresh"/> (same name and kind)? Then nothing on screen needs to change.</summary>
    internal bool SameAs(FileItem fresh) =>
        IsDirectory == fresh.IsDirectory && Modified == fresh.Modified && Created == fresh.Created && Attributes == fresh.Attributes
        && (IsDirectory || _size == fresh._size);

    /// <summary>
    /// Takes the newer details of the same file (auto-refresh), so the row object, its selection and its icon stay.
    /// A folder keeps a size already worked out for it.
    /// </summary>
    internal void UpdateFrom(FileItem fresh)
    {
        Modified = fresh.Modified;
        Created = fresh.Created;
        Attributes = fresh.Attributes;
        if (!IsDirectory || fresh._size >= 0) Size = fresh._size;
        Raise(nameof(Modified)); Raise(nameof(ModifiedText)); Raise(nameof(Created)); Raise(nameof(Attributes));
        Raise(nameof(IsHidden)); Raise(nameof(IsLink)); Raise(nameof(RowOpacity)); Raise(nameof(TypeText)); Raise(nameof(AccessibleName));
    }

    /// <summary>The queued icon load was dropped (the tab moved on); a row still on screen asks again.</summary>
    internal void IconDropped()
    {
        if (_icon != null) return;
        _iconRequested = false;
        Raise(nameof(Icon));
    }

    public void ResetIcon()
    {
        _iconRequested = false;
        _icon = null;
        Raise(nameof(Icon));
        Raise(nameof(ShowGlyph));
    }

    public bool ShowGlyph => !IconService.UseRealIcons;

    public override string ToString() => Name;
}
