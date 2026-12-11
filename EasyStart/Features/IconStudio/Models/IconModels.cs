using System.Windows.Media;

namespace EasyStart.IconStudio.Models;

public enum IconPackStyle
{
    NothingOS,
    Minimal
}

public enum IconCategory
{
    All,
    Folder,
    FileType,
    Desktop,
    App
}

public enum ContainerShape
{
    Squircle,
    Circle,
    RoundedSquare,
    FolderSilhouette,
    Frameless
}

public enum SurfaceFinish
{
    MatteFlat,
    DotMatrixGrid,
    SubtleGradient,
    OutlineOnly,
    GlassBorder
}

public enum AccentDotPosition
{
    None,
    TopRight,
    BottomRight,
    TopLeft
}

public enum PatchTargetType
{
    Folder,
    FileExtension,
    DesktopIcon,
    AppShortcut,
    Drive,
    DesktopVisibility // show/hide of a Desktop icon (TargetKey = CLSID); registry fields hold the original DWORD
}

public sealed class IconLookOptions
{
    public IconPackStyle PackStyle { get; set; } = IconPackStyle.NothingOS;
    public string PresetName { get; set; } = "Nothing Dark";
    public ContainerShape Shape { get; set; } = ContainerShape.Squircle;
    public SurfaceFinish Finish { get; set; } = SurfaceFinish.DotMatrixGrid;

    public string BackgroundHex { get; set; } = "#111215";
    public string ForegroundHex { get; set; } = "#F4F4F6";
    public string AccentHex { get; set; } = "#D71921";
    public string BorderHex { get; set; } = "#2A2B32";

    public double BorderThickness { get; set; } = 3.0;
    public double CornerRadiusPercent { get; set; } = 28.0;
    public double GlyphScale { get; set; } = 0.62;
    public double StrokeWeight { get; set; } = 1.0;
    public double DotMatrixIntensity { get; set; } = 0.45;
    public AccentDotPosition AccentDot { get; set; } = AccentDotPosition.TopRight;
    public bool DuotoneAccent { get; set; } = true;
    public bool FolderTabHeader { get; set; } = false;
    public bool DropShadow { get; set; } = true;

    public IconLookOptions Clone() => (IconLookOptions)MemberwiseClone();

    public static IconLookOptions CreatePreset(string presetName) => presetName switch
    {
        "Nothing Dark" => new IconLookOptions
        {
            PresetName = "Nothing Dark",
            PackStyle = IconPackStyle.NothingOS,
            Shape = ContainerShape.Squircle,
            Finish = SurfaceFinish.DotMatrixGrid,
            BackgroundHex = "#111215",
            ForegroundHex = "#F4F4F6",
            AccentHex = "#D71921",
            BorderHex = "#2B2C33",
            BorderThickness = 3.0,
            CornerRadiusPercent = 28.0,
            GlyphScale = 0.62,
            StrokeWeight = 1.0,
            DotMatrixIntensity = 0.45,
            AccentDot = AccentDotPosition.TopRight,
            DuotoneAccent = true,
            FolderTabHeader = false,
            DropShadow = true
        },
        "Nothing Light" => new IconLookOptions
        {
            PresetName = "Nothing Light",
            PackStyle = IconPackStyle.NothingOS,
            Shape = ContainerShape.Squircle,
            Finish = SurfaceFinish.DotMatrixGrid,
            BackgroundHex = "#EFEFE9",
            ForegroundHex = "#111215",
            AccentHex = "#D71921",
            BorderHex = "#D3D3CB",
            BorderThickness = 3.0,
            CornerRadiusPercent = 28.0,
            GlyphScale = 0.62,
            StrokeWeight = 1.05,
            DotMatrixIntensity = 0.35,
            AccentDot = AccentDotPosition.TopRight,
            DuotoneAccent = true,
            FolderTabHeader = false,
            DropShadow = true
        },
        "Nothing Red" => new IconLookOptions
        {
            PresetName = "Nothing Red",
            PackStyle = IconPackStyle.NothingOS,
            Shape = ContainerShape.Circle,
            Finish = SurfaceFinish.DotMatrixGrid,
            BackgroundHex = "#D71921",
            ForegroundHex = "#FFFFFF",
            AccentHex = "#111215",
            BorderHex = "#EA444B",
            BorderThickness = 2.5,
            CornerRadiusPercent = 50.0,
            GlyphScale = 0.60,
            StrokeWeight = 1.1,
            DotMatrixIntensity = 0.30,
            AccentDot = AccentDotPosition.BottomRight,
            DuotoneAccent = false,
            FolderTabHeader = false,
            DropShadow = true
        },
        "Minimal Dark" => new IconLookOptions
        {
            PresetName = "Minimal Dark",
            PackStyle = IconPackStyle.Minimal,
            Shape = ContainerShape.RoundedSquare,
            Finish = SurfaceFinish.SubtleGradient,
            BackgroundHex = "#1A1C22",
            ForegroundHex = "#EAECEF",
            AccentHex = "#7C8AA5",
            BorderHex = "#2E323D",
            BorderThickness = 2.5,
            CornerRadiusPercent = 24.0,
            GlyphScale = 0.58,
            StrokeWeight = 0.95,
            DotMatrixIntensity = 0.0,
            AccentDot = AccentDotPosition.None,
            DuotoneAccent = true,
            FolderTabHeader = false,
            DropShadow = true
        },
        "Minimal Light" => new IconLookOptions
        {
            PresetName = "Minimal Light",
            PackStyle = IconPackStyle.Minimal,
            Shape = ContainerShape.RoundedSquare,
            Finish = SurfaceFinish.MatteFlat,
            BackgroundHex = "#F7F8FA",
            ForegroundHex = "#1D2026",
            AccentHex = "#5A6578",
            BorderHex = "#E0E3E8",
            BorderThickness = 2.5,
            CornerRadiusPercent = 24.0,
            GlyphScale = 0.58,
            StrokeWeight = 0.95,
            DotMatrixIntensity = 0.0,
            AccentDot = AccentDotPosition.None,
            DuotoneAccent = true,
            FolderTabHeader = false,
            DropShadow = true
        },
        "Minimal Ghost" => new IconLookOptions
        {
            PresetName = "Minimal Ghost",
            PackStyle = IconPackStyle.Minimal,
            Shape = ContainerShape.Frameless,
            Finish = SurfaceFinish.OutlineOnly,
            BackgroundHex = "#00000000",
            ForegroundHex = "#F2F3F5",
            AccentHex = "#A0A8B8",
            BorderHex = "#00000000",
            BorderThickness = 0.0,
            CornerRadiusPercent = 24.0,
            GlyphScale = 0.78,
            StrokeWeight = 1.15,
            DotMatrixIntensity = 0.0,
            AccentDot = AccentDotPosition.None,
            DuotoneAccent = true,
            FolderTabHeader = false,
            DropShadow = true
        },
        _ => CreatePreset("Nothing Dark")
    };
}

public sealed class IconDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IconCategory Category { get; init; }
    public string Subtitle { get; init; } = string.Empty;
    public string Tags { get; init; } = string.Empty;
    public string? DefaultExtension { get; init; }
    public string? DefaultClsid { get; init; }
    public bool IsFolderLike => Category == IconCategory.Folder;
}

public sealed class IconGalleryItem
{
    public required IconDefinition Definition { get; init; }
    public ImageSource? Preview { get; set; }
}

public sealed class FolderTargetItem
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string SuggestedIconId { get; init; }
    public bool IsPatched { get; set; }
    public ImageSource? CurrentIcon { get; set; }
}

public sealed class DesktopTargetItem
{
    public required string Name { get; init; }
    public required string Clsid { get; init; }
    public string RegistryValueName { get; init; } = ""; // "", "empty", "full"
    public required string SuggestedIconId { get; init; }
    public string? CurrentIconLocation { get; set; }
    public bool IsVisibleOnDesktop { get; set; } = true;
    public bool IsPatched { get; set; }
    public ImageSource? CurrentIcon { get; set; }
}

public sealed class DriveTargetItem
{
    public required string Letter { get; init; } // "C"
    public required string Label { get; init; }  // "C:  Local Disk (Fixed)"
    public string CurrentIconLocation { get; set; } = string.Empty;
    public bool IsPatched { get; set; }
    public ImageSource? CurrentIcon { get; set; }
}

public sealed class FileExtensionTargetItem
{
    public required string Extension { get; init; }
    public required string Description { get; init; }
    public required string SuggestedIconId { get; init; }
    public string ResolvedProgId { get; set; } = string.Empty;
    public string CurrentIconLocation { get; set; } = string.Empty;
    public bool IsUwpStoreProgId => ResolvedProgId.StartsWith("AppX", StringComparison.OrdinalIgnoreCase);
    public bool IsPatched { get; set; }
    public ImageSource? CurrentIcon { get; set; }
}

public sealed class AppShortcutTargetItem
{
    public required string Name { get; init; }
    public required string ShortcutPath { get; init; }
    public required string LocationGroup { get; init; } // "Desktop", "Start Menu", "Taskbar", "Custom"
    public string TargetExePath { get; set; } = string.Empty;
    public string CurrentIconLocation { get; set; } = string.Empty;
    public string SuggestedIconId { get; init; } = "app_explorer";
    public bool RequiresElevation { get; set; }
    public bool IsPatched { get; set; }
    public ImageSource? CurrentIcon { get; set; }
}

public sealed class PatchBackupEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string ActionGroupId { get; set; } = Guid.NewGuid().ToString("N");
    public string ActionLabel { get; set; } = "Single Patch";
    public PatchTargetType TargetType { get; set; }
    public string TargetKey { get; set; } = string.Empty;
    public string TargetDisplayName { get; set; } = string.Empty;
    public string IconId { get; set; } = string.Empty;
    public string PackStyleName { get; set; } = string.Empty;
    public string AppliedIconPath { get; set; } = string.Empty;
    // Exactly what the patch wrote ("path,index", or ".win11icon.ico,0" for portable folders), to tell whether the
    // live icon is still ours (restore, reverted check). Null in backups made before 2.20.0.
    public string? AppliedIconRef { get; set; }

    // How the icon in AppliedIconPath was made, so it can be re-created if the store file is lost (P8).
    // Null in backups made before 2.13.8.
    public IconLookOptions? Look { get; set; }
    public string? CustomImagePath { get; set; }
    public bool TintCustomImage { get; set; }
    // The user's .ico that AppliedIconPath is a private copy of
    public string? RawIconSourcePath { get; set; }

    // Folder backup fields
    public bool HadDesktopIni { get; set; }
    public string? OriginalDesktopIniBase64 { get; set; }
    // desktop.ini's own attributes before the patch (P7); null in backups made before 2.13.8
    public int? OriginalDesktopIniAttributes { get; set; }
    public int OriginalFolderAttributes { get; set; }
    public string? LocalPortableIconPath { get; set; }

    // Registry backup fields (DesktopIcon / FileExtension)
    public string? RegistrySubKey { get; set; }
    public string? RegistryValueName { get; set; }
    public bool HadRegistryKey { get; set; }
    public bool HadRegistryValue { get; set; }
    public string? OriginalRegistryValue { get; set; }
    public string? OriginalRegistryValueKind { get; set; } // e.g. "ExpandString"
    // Topmost HKCU key we had to create; empty keys up to it are removed on restore
    public string? CreatedRegistryRoot { get; set; }
    public string? CreatedCustomExtKey { get; set; }
    public string? CreatedCustomProgIdRootKey { get; set; }
    // True when HKCU\Software\Classes\<ext> already existed before we bound it (old backups: false)
    public bool ExtKeyExistedBefore { get; set; }
    // Recycle Bin: the "current state" default value we also set, so the icon changes at once
    public bool PatchedRecycleDefaultValue { get; set; }
    public bool HadRecycleDefaultValue { get; set; }
    public string? OriginalRecycleDefaultValue { get; set; }

    // Shortcut (.lnk / .url) backup fields
    public string? OriginalShortcutIconPath { get; set; }
    public int OriginalShortcutIconIndex { get; set; }
    public bool CreatedUserShortcutCopy { get; set; }
    // The All-Users shortcut the user copy was made from (TargetKey is the copy)
    public string? SourceShortcutPath { get; set; }
}
