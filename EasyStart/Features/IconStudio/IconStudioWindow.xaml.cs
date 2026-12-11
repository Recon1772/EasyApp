using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using EasyStart.IconStudio.Models;
using EasyStart.IconStudio.Patching;
using EasyStart.IconStudio.Rendering;

namespace EasyStart.IconStudio;

public partial class IconStudioWindow : Window
{
    private readonly IconPatchService _patchService = new();
    private IconLookOptions _look = IconLookOptions.CreatePreset("Nothing Dark");
    private IconDefinition _selectedIcon = IconCatalog.All[0];
    private ImageSource? _customImage;
    private string? _customImagePath; // so an elevated helper can load the same image
    private RawIconSource? _rawIcon; // when set, "Apply Selected Icon" uses this existing icon as-is
    private bool _suppressLookEvents;
    private bool _appsDiscovered;
    private readonly DispatcherTimer _galleryDebounceTimer;

    private List<FolderTargetItem> _folders = new();
    private List<DesktopTargetItem> _desktopIcons = new();
    private List<DriveTargetItem> _drives = new();
    private List<FileExtensionTargetItem> _fileExtensions = new();
    private List<AppShortcutTargetItem> _appShortcuts = new();
    private readonly List<string> _customExtensions = new();

    public IconStudioWindow()
    {
        InitializeComponent();
        _galleryDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _galleryDebounceTimer.Tick += (_, _) =>
        {
            _galleryDebounceTimer.Stop();
            RefreshStudioGallery();
        };
        SourceInitialized += (_, _) => ApplyThemeTitleBar();
        Loaded += MainWindow_Loaded;
    }

    /// <summary>
    /// Title bar follows EasyStart's light/dark theme. This assembly can't see EasyStart's
    /// ThemeService, but Background is DynamicResource SolidBgBrush, so it changes with every theme switch.
    /// </summary>
    private void ApplyThemeTitleBar()
    {
        bool light = (Background as SolidColorBrush)?.Color == Colors.White;
        EasyApp.Theme.Palette.ApplyTitleBar(this, light);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == BackgroundProperty && IsInitialized) ApplyThemeTitleBar();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        SyncControlsFromLook();
        RefreshStudioGallery();
        RefreshSelectedPreviews();
        ReloadAllTargets();
        UpdateBackupStatus();
        ShowBackupLoadProblem();
        // An unfinished batch, missing icon files, icons a Windows/app update put back.
        IconStudioHost.CheckHealth(this, _patchService);
        ReloadAllTargets();
    }

    /// <summary>P1: tells the user when backups.json was damaged; pressing OK allows new patches again.</summary>
    private void ShowBackupLoadProblem()
    {
        var store = _patchService.Backups;
        if (store.LoadProblem == null) return;
        MessageBox.Show(this, store.LoadProblem, "Icon Studio: backup list", MessageBoxButton.OK,
            store.IsBlocked ? MessageBoxImage.Error : MessageBoxImage.Warning);
        store.AcknowledgeLoadProblem();
        if (store.IsBlocked) SetStatus("Patching is off: the damaged backup list could not be moved aside.");
    }

    private void ReloadAllTargets()
    {
        _folders = _patchService.GetStandardUserFolders();
        StandardFoldersControl.ItemsSource = _folders;

        _drives = _patchService.GetDrives();
        DrivesControl.ItemsSource = _drives;

        _desktopIcons = _patchService.GetDesktopSystemIcons();
        DesktopIconsControl.ItemsSource = _desktopIcons;

        _fileExtensions = _patchService.GetCommonFileExtensions(_customExtensions);
        ApplyFileExtensionFilter();

        if (_appsDiscovered)
            ApplyAppFilter();

        BackupsControl.ItemsSource = _patchService.Backups.Entries.ToList();
        UpdateBackupStatus();
    }

    private void EnsureAppsDiscovered()
    {
        if (_appsDiscovered) return;
        _appsDiscovered = true;
        _appShortcuts = _patchService.DiscoverAppShortcuts();
        ApplyAppFilter();
    }

    private void UpdateBackupStatus()
    {
        int count = _patchService.Backups.Entries.Count;
        BackupCountText.Text = count == 1 ? "1 active patch backed up" : $"{count} active patches backed up";
        bool hasAny = count > 0;
        BtnUndoSingle.IsEnabled = hasAny;
        BtnUndoWhole.IsEnabled = hasAny;
        BtnRevertAll.IsEnabled = hasAny;
        if (hasAny)
        {
            var latest = _patchService.Backups.Entries[0];
            BtnUndoSingle.ToolTip = $"Revert single item: {latest.TargetDisplayName}";
            BtnUndoWhole.ToolTip = $"Revert whole action: {latest.ActionLabel}";
        }
        else
        {
            BtnUndoSingle.ToolTip = "No active patches to revert";
            BtnUndoWhole.ToolTip = "No active patches to revert";
        }
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    // ==================== PRESELECT (from the file manager's "Change icon…") ====================

    /// <summary>Shows the right tab with this folder, drive, shortcut or file type ready to patch.</summary>
    public void Preselect(string target)
    {
        target = target.Trim().Trim('"');
        string ext = Path.GetExtension(target);

        if (Directory.Exists(target))
        {
            NavFolders.IsChecked = true;
            string full = Path.GetFullPath(target);
            if (string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase))
            {
                var drive = _drives.FirstOrDefault(d => string.Equals(d.Letter, full[..1], StringComparison.OrdinalIgnoreCase));
                if (drive != null)
                {
                    Dispatcher.BeginInvoke(() => (DrivesControl.ItemContainerGenerator.ContainerFromItem(drive) as FrameworkElement)?.BringIntoView(),
                        DispatcherPriority.Loaded);
                    SetStatus($"Drive {drive.Letter}: pick an icon (or Auto-Match), then use its row under DRIVES.");
                    return;
                }
            }
            CustomFolderPathBox.Text = full;
            SetStatus($"Folder '{full}' is ready: pick an icon in Icon Studio & Packs, then 'Apply Selected Icon to Path'.");
        }
        else if (File.Exists(target) && (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase)))
        {
            NavApps.IsChecked = true;
            EnsureAppsDiscovered();
            string name = Path.GetFileNameWithoutExtension(target);
            if (!_appShortcuts.Any(a => string.Equals(a.ShortcutPath, target, StringComparison.OrdinalIgnoreCase)))
            {
                _appShortcuts.Insert(0, new AppShortcutTargetItem
                {
                    Name = name,
                    ShortcutPath = target,
                    LocationGroup = "Custom",
                    SuggestedIconId = IconCatalog.SuggestIconForAppName(name),
                    IsPatched = _patchService.Backups.FindActiveBackup(PatchTargetType.AppShortcut, target) != null,
                });
            }
            AppLocAll.IsChecked = true;
            SearchAppsBox.Text = name;
            ApplyAppFilter();
            SetStatus($"Shortcut '{name}' is ready: pick an icon, then 'Apply Selected Icon' (or Auto-Match).");
        }
        else if (File.Exists(target) && ext.Length > 1)
        {
            NavFileTypes.IsChecked = true;
            if (!_fileExtensions.Any(x => string.Equals(x.Extension, ext, StringComparison.OrdinalIgnoreCase)))
            {
                _customExtensions.Add(ext);
                _fileExtensions = _patchService.GetCommonFileExtensions(_customExtensions);
            }
            SearchExtBox.Text = ext;
            ApplyFileExtensionFilter();
            SetStatus($"File type {ext} is ready: icons change for every {ext} file. Pick an icon, then 'Apply Selected Icon'.");
        }
        else
        {
            SetStatus($"Icon Studio can't change the icon of '{target}'.");
        }
    }

    // ==================== ELEVATION ====================

    /// <summary>
    /// When a single change failed only for lack of admin rights, offer to do just that change
    /// through the elevated helper (one UAC prompt). EasyStart itself stays non-elevated.
    /// </summary>
    private PatchResult ElevateIfNeeded(PatchResult res, Func<ElevatedJob> makeJob)
    {
        if (!res.NeedsAdmin) return res;
        var answer = MessageBox.Show(this,
            res.Message + "\n\nDo just this change as administrator? Windows will ask for permission; the rest of EasyStart keeps running normally.",
            "Icon Studio", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return res;

        var job = makeJob();
        job.DataDir = _patchService.Backups.BaseDataDirectory;
        var result = Elevation.Run(job);
        _patchService.Backups.Load();
        ShowBackupLoadProblem();
        return result;
    }

    /// <summary>
    /// Before a batch: items that need administrator rights can't be part of an all-or-nothing batch, so list them
    /// and let the user skip them or cancel. Null = cancelled.
    /// </summary>
    private List<T>? SkipProtected<T>(IReadOnlyList<T> items, Func<T, bool> needsAdmin, Func<T, string> describe)
    {
        var blocked = items.Where(needsAdmin).ToList();
        if (blocked.Count == 0) return items.ToList();
        int answer = ReportDialog.Show(this, "Icon Studio",
            $"{blocked.Count} item(s) are protected and need administrator rights:\n\n" +
            string.Join("\n", blocked.Select(b => "• " + describe(b))) +
            "\n\nSkip them: the batch patches the rest, all or nothing. You can patch protected items one at a time (Windows asks for permission).\n" +
            "Cancel: nothing is changed.",
            "Skip them", "Cancel");
        if (answer != 0) return null;
        var rest = items.Where(i => !blocked.Contains(i)).ToList();
        if (rest.Count == 0) SetStatus("Nothing to patch: every item needs administrator rights.");
        return rest.Count == 0 ? null : rest;
    }

    /// <summary>Job for "apply this icon" with the current look, custom image and Windows icon.</summary>
    private ElevatedJob PatchJob(string op, string target, string name, IconDefinition icon, bool useSelection = true) => new()
    {
        Op = op,
        Target = target,
        DisplayName = name,
        IconId = icon.Id,
        Look = _look.Clone(),
        CustomImagePath = useSelection ? _customImagePath : null,
        TintCustomImage = useSelection && TintCustomCheck.IsChecked == true,
        RawIconPath = useSelection ? _rawIcon?.Path : null,
        RawIconIndex = useSelection ? _rawIcon?.Index ?? 0 : 0,
        Portable = PortableFolderIconCheck.IsChecked == true,
    };

    private PatchResult RestoreWithElevation(PatchBackupEntry? entry, PatchResult res) =>
        entry == null ? res : ElevateIfNeeded(res, () => new ElevatedJob { Op = "Restore", Target = entry.TargetKey, EntryId = entry.Id, DisplayName = entry.TargetDisplayName });

    // ==================== NAVIGATION ====================

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        PanelStudio.Visibility = NavStudio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelFolders.Visibility = NavFolders.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDesktop.Visibility = NavDesktop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelFileTypes.Visibility = NavFileTypes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelApps.Visibility = NavApps.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelBackups.Visibility = NavBackups.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavApps.IsChecked == true)
        {
            EnsureAppsDiscovered();
        }
        else if (NavBackups.IsChecked == true)
        {
            BackupsControl.ItemsSource = _patchService.Backups.Entries.ToList();
        }
    }

    // ==================== STUDIO GALLERY ====================

    private void CategoryFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RefreshStudioGallery();
    }

    private void SearchIconsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) RefreshStudioGallery();
    }

    private void RefreshStudioGallery()
    {
        IconCategory? filter = null;
        if (CatFolder.IsChecked == true) filter = IconCategory.Folder;
        else if (CatFileType.IsChecked == true) filter = IconCategory.FileType;
        else if (CatDesktop.IsChecked == true) filter = IconCategory.Desktop;
        else if (CatApp.IsChecked == true) filter = IconCategory.App;

        string query = (SearchIconsBox.Text ?? string.Empty).Trim().ToLowerInvariant();

        var items = IconCatalog.All
            .Where(def => filter == null || def.Category == filter.Value)
            .Where(def => string.IsNullOrEmpty(query) ||
                          def.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          def.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          def.Tags.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(def => new IconGalleryItem
            {
                Definition = def,
                Preview = IconRenderer.RenderToBitmap(def, _look, 96, _customImage, TintCustomCheck.IsChecked == true)
            })
            .ToList();

        IconGalleryControl.ItemsSource = items;
    }

    private void IconTile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string iconId)
        {
            _selectedIcon = IconCatalog.GetById(iconId);
            // Picking a designed icon replaces any Windows icon chosen as-is.
            _rawIcon = null;
            RawIconText.Text = "Not set: 'Apply Selected Icon' uses the designed icon.";
            RefreshSelectedPreviews();
            SetStatus($"Selected icon '{_selectedIcon.Name}' ({_look.PackStyle}). Switch to Folders, Desktop, File Types, or Apps to apply it.");
        }
    }

    // ==================== LOOK CUSTOMIZER ====================

    private void SyncControlsFromLook()
    {
        _suppressLookEvents = true;
        try
        {
            StyleNothingRadio.IsChecked = _look.PackStyle == IconPackStyle.NothingOS;
            StyleMinimalRadio.IsChecked = _look.PackStyle == IconPackStyle.Minimal;

            ShapeSquircle.IsChecked = _look.Shape == ContainerShape.Squircle;
            ShapeCircle.IsChecked = _look.Shape == ContainerShape.Circle;
            ShapeRounded.IsChecked = _look.Shape == ContainerShape.RoundedSquare;
            ShapeFolder.IsChecked = _look.Shape == ContainerShape.FolderSilhouette;
            ShapeFrameless.IsChecked = _look.Shape == ContainerShape.Frameless;

            FinishDotMatrix.IsChecked = _look.Finish == SurfaceFinish.DotMatrixGrid;
            FinishFlat.IsChecked = _look.Finish == SurfaceFinish.MatteFlat;
            FinishGrad.IsChecked = _look.Finish == SurfaceFinish.SubtleGradient;
            FinishOutline.IsChecked = _look.Finish == SurfaceFinish.OutlineOnly;
            FinishGlass.IsChecked = _look.Finish == SurfaceFinish.GlassBorder;

            BgHexBox.Text = _look.BackgroundHex;
            FgHexBox.Text = _look.ForegroundHex;
            AccentHexBox.Text = _look.AccentHex;

            GlyphScaleSlider.Value = _look.GlyphScale;
            StrokeWeightSlider.Value = _look.StrokeWeight;
            CornerRadiusSlider.Value = _look.CornerRadiusPercent;
            BorderWidthSlider.Value = _look.BorderThickness;
            DotMatrixSlider.Value = _look.DotMatrixIntensity;

            DotNone.IsChecked = _look.AccentDot == AccentDotPosition.None;
            DotTopRight.IsChecked = _look.AccentDot == AccentDotPosition.TopRight;
            DotBottomRight.IsChecked = _look.AccentDot == AccentDotPosition.BottomRight;
            DotTopLeft.IsChecked = _look.AccentDot == AccentDotPosition.TopLeft;

            DuotoneCheck.IsChecked = _look.DuotoneAccent;
            FolderTabCheck.IsChecked = _look.FolderTabHeader;
            DropShadowCheck.IsChecked = _look.DropShadow;

            UpdateSliderLabels();
        }
        finally
        {
            _suppressLookEvents = false;
        }
    }

    private void ReadLookFromControls()
    {
        _look.PackStyle = StyleMinimalRadio.IsChecked == true ? IconPackStyle.Minimal : IconPackStyle.NothingOS;

        if (ShapeCircle.IsChecked == true) _look.Shape = ContainerShape.Circle;
        else if (ShapeRounded.IsChecked == true) _look.Shape = ContainerShape.RoundedSquare;
        else if (ShapeFolder.IsChecked == true) _look.Shape = ContainerShape.FolderSilhouette;
        else if (ShapeFrameless.IsChecked == true) _look.Shape = ContainerShape.Frameless;
        else _look.Shape = ContainerShape.Squircle;

        if (FinishFlat.IsChecked == true) _look.Finish = SurfaceFinish.MatteFlat;
        else if (FinishGrad.IsChecked == true) _look.Finish = SurfaceFinish.SubtleGradient;
        else if (FinishOutline.IsChecked == true) _look.Finish = SurfaceFinish.OutlineOnly;
        else if (FinishGlass.IsChecked == true) _look.Finish = SurfaceFinish.GlassBorder;
        else _look.Finish = SurfaceFinish.DotMatrixGrid;

        _look.BackgroundHex = BgHexBox.Text.Trim();
        _look.ForegroundHex = FgHexBox.Text.Trim();
        _look.AccentHex = AccentHexBox.Text.Trim();

        _look.GlyphScale = GlyphScaleSlider.Value;
        _look.StrokeWeight = StrokeWeightSlider.Value;
        _look.CornerRadiusPercent = CornerRadiusSlider.Value;
        _look.BorderThickness = BorderWidthSlider.Value;
        _look.DotMatrixIntensity = DotMatrixSlider.Value;

        if (DotNone.IsChecked == true) _look.AccentDot = AccentDotPosition.None;
        else if (DotBottomRight.IsChecked == true) _look.AccentDot = AccentDotPosition.BottomRight;
        else if (DotTopLeft.IsChecked == true) _look.AccentDot = AccentDotPosition.TopLeft;
        else _look.AccentDot = AccentDotPosition.TopRight;

        _look.DuotoneAccent = DuotoneCheck.IsChecked == true;
        _look.FolderTabHeader = FolderTabCheck.IsChecked == true;
        _look.DropShadow = DropShadowCheck.IsChecked == true;

        UpdateSliderLabels();
    }

    private void UpdateSliderLabels()
    {
        GlyphScaleVal.Text = GlyphScaleSlider.Value.ToString("0.00");
        StrokeWeightVal.Text = StrokeWeightSlider.Value.ToString("0.00");
        CornerRadiusVal.Text = $"{CornerRadiusSlider.Value:0}%";
        BorderWidthVal.Text = BorderWidthSlider.Value.ToString("0.0");
        DotMatrixVal.Text = DotMatrixSlider.Value.ToString("0.00");
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string presetName)
        {
            _look = IconLookOptions.CreatePreset(presetName);
            SyncControlsFromLook();
            RefreshSelectedPreviews();
            RefreshStudioGallery();
            SetStatus($"Loaded '{presetName}' icon pack look.");
        }
    }

    private void ScheduleGalleryRefresh()
    {
        _galleryDebounceTimer.Stop();
        _galleryDebounceTimer.Start();
    }

    private void HarmonizeBorderFromBackground()
    {
        var bg = IconRenderer.ParseHex(_look.BackgroundHex, Color.FromRgb(17, 18, 21));
        if (bg.A == 0)
        {
            _look.BorderHex = "#00000000";
            return;
        }

        double lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
        byte delta = 28;
        byte r = lum < 0.5 ? (byte)Math.Min(255, bg.R + delta) : (byte)Math.Max(0, bg.R - delta);
        byte g = lum < 0.5 ? (byte)Math.Min(255, bg.G + delta) : (byte)Math.Max(0, bg.G - delta);
        byte b = lum < 0.5 ? (byte)Math.Min(255, bg.B + delta) : (byte)Math.Max(0, bg.B - delta);
        _look.BorderHex = $"#{r:X2}{g:X2}{b:X2}";
    }

    private void LookControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressLookEvents) return;
        _look.PresetName = "Custom";
        ReadLookFromControls();
        RefreshSelectedPreviews();
        ScheduleGalleryRefresh();
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressLookEvents) return;
        _look.PresetName = "Custom";
        ReadLookFromControls();
        RefreshSelectedPreviews();
        ScheduleGalleryRefresh();
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _suppressLookEvents) return;
        _look.PresetName = "Custom";
        ReadLookFromControls();
        if (sender == BgHexBox) HarmonizeBorderFromBackground();
        RefreshSelectedPreviews();
        ScheduleGalleryRefresh();
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var parts = tag.Split(':', 2);
        if (parts.Length != 2) return;

        _suppressLookEvents = true;
        switch (parts[0])
        {
            case "BG": BgHexBox.Text = parts[1]; break;
            case "FG": FgHexBox.Text = parts[1]; break;
            case "AC": AccentHexBox.Text = parts[1]; break;
        }
        _suppressLookEvents = false;

        _look.PresetName = "Custom";
        ReadLookFromControls();
        if (parts[0] == "BG") HarmonizeBorderFromBackground();
        RefreshSelectedPreviews();
        ScheduleGalleryRefresh();
    }

    private void Backdrop_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (BackdropLight.IsChecked == true)
        {
            PreviewStageBorder.Background = new SolidColorBrush(Color.FromRgb(236, 238, 242));
            SelectedIconTitle.Foreground = new SolidColorBrush(Color.FromRgb(18, 20, 26));
            SelectedIconSubtitle.Foreground = new SolidColorBrush(Color.FromRgb(85, 90, 102));
        }
        else
        {
            PreviewStageBorder.Background = new SolidColorBrush(Color.FromRgb(9, 10, 13));
            SelectedIconTitle.Foreground = new SolidColorBrush(Color.FromRgb(243, 244, 246));
            SelectedIconSubtitle.Foreground = new SolidColorBrush(Color.FromRgb(139, 143, 160));
        }
    }

    private void RefreshSelectedPreviews()
    {
        if (_rawIcon != null)
        {
            var img = ShellInterop.ExtractIconFromResourceString($"{_rawIcon.Path},{_rawIcon.Index}");
            SelectedIconTitle.Text = Path.GetFileName(_rawIcon.Path);
            SelectedIconSubtitle.Text = $"Windows icon #{_rawIcon.Index}  •  applied as-is";
            PreviewHeroImage.Source = Preview48Image.Source = Preview32Image.Source = Preview16Image.Source = img;
            return;
        }

        bool tintCustom = TintCustomCheck.IsChecked == true;
        SelectedIconTitle.Text = _selectedIcon.Name;
        SelectedIconSubtitle.Text = $"{_selectedIcon.Subtitle}  •  {_look.PackStyle}";

        PreviewHeroImage.Source = IconRenderer.RenderToBitmap(_selectedIcon, _look, 192, _customImage, tintCustom);
        Preview48Image.Source = IconRenderer.RenderToBitmap(_selectedIcon, _look, 48, _customImage, tintCustom);
        Preview32Image.Source = IconRenderer.RenderToBitmap(_selectedIcon, _look, 32, _customImage, tintCustom);
        Preview16Image.Source = IconRenderer.RenderToBitmap(_selectedIcon, _look, 16, _customImage, tintCustom);
    }

    private void LoadCustomImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Custom PNG or ICO Image",
            Filter = "Image Files (*.png;*.ico;*.jpg;*.bmp)|*.png;*.ico;*.jpg;*.bmp|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(dlg.FileName, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            _customImage = bmp;
            _customImagePath = dlg.FileName;
            RefreshSelectedPreviews();
            RefreshStudioGallery();
            SetStatus($"Loaded custom image overlay: {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not load image: {ex.Message}", "Icon Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ClearCustomImage_Click(object sender, RoutedEventArgs e)
    {
        _customImage = null;
        _customImagePath = null;
        SetRawIcon(null);
        RefreshStudioGallery();
        SetStatus("Cleared custom image and Windows icon. Using built-in vector glyphs.");
    }

    private void PickRawIcon_Click(object sender, RoutedEventArgs e)
    {
        string path = _rawIcon?.Path ?? Path.Combine(Environment.SystemDirectory, "imageres.dll");
        int index = _rawIcon?.Index ?? 0;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!ShellInterop.ShowPickIconDialog(hwnd, ref path, ref index)) return;

        SetRawIcon(new RawIconSource(path, index));
        SetStatus($"Using Windows icon {Path.GetFileName(path)},{index} as-is. 'Apply Selected Icon' buttons now apply it; Clear to go back.");
    }

    private void SetRawIcon(RawIconSource? raw)
    {
        _rawIcon = raw;
        RawIconText.Text = raw == null
            ? "Not set: 'Apply Selected Icon' uses the designed icon."
            : $"In use: {raw.Path},{raw.Index}";
        RefreshSelectedPreviews();
    }

    // ==================== EXPORT ACTIONS ====================

    private void SaveIco_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            FileName = $"{_selectedIcon.Id}_{_look.PackStyle.ToString().ToLowerInvariant()}.ico",
            Filter = "Windows Icon (*.ico)|*.ico"
        };
        if (dlg.ShowDialog() != true) return;

        IcoEncoder.SaveIco(dlg.FileName, _selectedIcon, _look, _customImage, TintCustomCheck.IsChecked == true);
        SetStatus($"Exported multi-resolution .ICO (16–256px) to {dlg.FileName}");
    }

    private void SavePng_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            FileName = $"{_selectedIcon.Id}_{_look.PackStyle.ToString().ToLowerInvariant()}.png",
            Filter = "PNG Image (*.png)|*.png"
        };
        if (dlg.ShowDialog() != true) return;

        IcoEncoder.SavePng(dlg.FileName, _selectedIcon, _look, 512, _customImage, TintCustomCheck.IsChecked == true);
        SetStatus($"Exported 512x512 .PNG to {dlg.FileName}");
    }

    private void BatchExportPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose Destination Folder to Export Full Icon Pack (.ICO + .PNG)"
        };
        if (dlg.ShowDialog() != true) return;

        string packDir = Path.Combine(dlg.FolderName, $"IconStudio_{_look.PackStyle}_{DateTime.Now:yyyyMMdd_HHmm}");
        string icoDir = Path.Combine(packDir, "ICO");
        string pngDir = Path.Combine(packDir, "PNG_512");
        Directory.CreateDirectory(icoDir);
        Directory.CreateDirectory(pngDir);

        foreach (var def in IconCatalog.All)
        {
            IcoEncoder.SaveIco(Path.Combine(icoDir, $"{def.Id}.ico"), def, _look);
            IcoEncoder.SavePng(Path.Combine(pngDir, $"{def.Id}.png"), def, _look, 512);
        }

        SetStatus($"Exported all {IconCatalog.All.Count} icons (.ICO & .PNG) to {packDir}");
    }

    // ==================== FOLDER PATCHING ====================

    private void BrowseAndPatchFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Folder to Patch with Current Icon" };
        if (dlg.ShowDialog() != true) return;

        CustomFolderPathBox.Text = dlg.FolderName;
        var res = _patchService.PatchFolder(
            dlg.FolderName,
            _selectedIcon,
            _look,
            PortableFolderIconCheck.IsChecked == true,
            _customImage,
            TintCustomCheck.IsChecked == true,
            raw: _rawIcon);
        res = ElevateIfNeeded(res, () => PatchJob("PatchFolder", dlg.FolderName, dlg.FolderName, _selectedIcon));

        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchTypedFolder_Click(object sender, RoutedEventArgs e)
    {
        string path = CustomFolderPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrEmpty(path))
        {
            SetStatus("Enter or browse a folder path first.");
            return;
        }

        var res = _patchService.PatchFolder(
            path,
            _selectedIcon,
            _look,
            PortableFolderIconCheck.IsChecked == true,
            _customImage,
            TintCustomCheck.IsChecked == true,
            raw: _rawIcon);
        res = ElevateIfNeeded(res, () => PatchJob("PatchFolder", path, path, _selectedIcon));

        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchFolderAutoMatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FolderTargetItem folder) return;
        var icon = IconCatalog.GetById(folder.SuggestedIconId);
        var res = _patchService.PatchFolder(folder.Path, icon, _look, PortableFolderIconCheck.IsChecked == true);
        res = ElevateIfNeeded(res, () => PatchJob("PatchFolder", folder.Path, folder.Name, icon, useSelection: false));
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchFolderWithSelected_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FolderTargetItem folder) return;
        var res = _patchService.PatchFolder(
            folder.Path,
            _selectedIcon,
            _look,
            PortableFolderIconCheck.IsChecked == true,
            _customImage,
            TintCustomCheck.IsChecked == true,
            raw: _rawIcon);
        res = ElevateIfNeeded(res, () => PatchJob("PatchFolder", folder.Path, folder.Name, _selectedIcon));
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchAllStandardFolders_Click(object sender, RoutedEventArgs e)
    {
        bool portable = PortableFolderIconCheck.IsChecked == true;
        var folders = SkipProtected(_folders, f => IconPatchService.FolderNeedsAdmin(f.Path), f => $"{f.Name}  ({f.Path})");
        if (folders == null) return;
        string label = $"Batch: Standard Folders ({folders.Count})";
        var res = _patchService.RunBatch(label, folders, (folder, groupId) =>
            _patchService.PatchFolder(folder.Path, IconCatalog.GetById(folder.SuggestedIconId), _look, portable, actionGroupId: groupId, actionLabel: label));
        SetStatus(res.Success ? $"Auto-patched {folders.Count} standard user folders using '{_look.PackStyle}' style." : res.Message);
        ReloadAllTargets();
    }

    private void RevertTypedFolder_Click(object sender, RoutedEventArgs e)
    {
        string path = CustomFolderPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrEmpty(path))
        {
            SetStatus("Enter a folder path to revert.");
            return;
        }
        var entry = _patchService.Backups.FindActiveBackup(PatchTargetType.Folder, IconPatchService.NormalizeFolderPath(path));
        var res = RestoreWithElevation(entry, _patchService.RevertSingleTarget(PatchTargetType.Folder, path));
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void RevertSingleFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FolderTargetItem folder) return;
        var entry = _patchService.Backups.FindActiveBackup(PatchTargetType.Folder, IconPatchService.NormalizeFolderPath(folder.Path));
        var res = RestoreWithElevation(entry, _patchService.RevertSingleTarget(PatchTargetType.Folder, folder.Path));
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void RevertAllFolders_Click(object sender, RoutedEventArgs e)
    {
        int count = _patchService.RevertCategory(PatchTargetType.Folder);
        SetStatus(count < 0 ? PatcherLock.BusyMessage : count > 0 ? $"Reverted {count} patched folder(s) to original icons." : "No patched folders to revert.");
        ReloadAllTargets();
    }

    // ==================== DRIVE PATCHING ====================

    private void PatchDriveAutoMatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DriveTargetItem drive) return;
        var res = _patchService.PatchDrive(drive, IconCatalog.GetById("desktop_drive"), _look);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchDriveWithSelected_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DriveTargetItem drive) return;
        var res = _patchService.PatchDrive(drive, _selectedIcon, _look, _customImage, TintCustomCheck.IsChecked == true, raw: _rawIcon);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchAllDrives_Click(object sender, RoutedEventArgs e)
    {
        string label = $"Batch: Drives ({_drives.Count})";
        var icon = IconCatalog.GetById("desktop_drive");
        var res = _patchService.RunBatch(label, _drives, (drive, groupId) =>
            _patchService.PatchDrive(drive, icon, _look, actionGroupId: groupId, actionLabel: label));
        SetStatus(res.Success ? $"Patched {_drives.Count} drive icons." : res.Message);
        ReloadAllTargets();
    }

    private void RevertSingleDrive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DriveTargetItem drive) return;
        var res = _patchService.RevertSingleTarget(PatchTargetType.Drive, drive.Letter);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void RevertAllDrives_Click(object sender, RoutedEventArgs e)
    {
        int count = _patchService.RevertCategory(PatchTargetType.Drive);
        SetStatus(count < 0 ? PatcherLock.BusyMessage : count > 0 ? $"Reverted {count} drive icon(s) to Windows defaults." : "No patched drives to revert.");
        ReloadAllTargets();
    }

    // ==================== DESKTOP ICON PATCHING ====================

    private void DesktopVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is CheckBox cb && cb.Tag is DesktopTargetItem item)
        {
            bool visible = cb.IsChecked == true;
            SetStatus(_patchService.SetDesktopIconVisibility(item.Clsid, visible, item.Name).Message);
            UpdateBackupStatus();
            BackupsControl.ItemsSource = _patchService.Backups.Entries.ToList();
            // Keep sibling entries sharing the same CLSID (e.g. Recycle Bin Empty & Full) in sync
            _desktopIcons = _patchService.GetDesktopSystemIcons();
            DesktopIconsControl.ItemsSource = _desktopIcons;
        }
    }

    private void PatchDesktopAutoMatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DesktopTargetItem item) return;
        var icon = IconCatalog.GetById(item.SuggestedIconId);
        var res = _patchService.PatchDesktopIcon(item, icon, _look);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchDesktopWithSelected_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DesktopTargetItem item) return;
        var res = _patchService.PatchDesktopIcon(item, _selectedIcon, _look, _customImage, TintCustomCheck.IsChecked == true, raw: _rawIcon);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchAllDesktopIcons_Click(object sender, RoutedEventArgs e)
    {
        string label = $"Batch: Desktop Icons ({_desktopIcons.Count})";
        var res = _patchService.RunBatch(label, _desktopIcons, (item, groupId) =>
            _patchService.PatchDesktopIcon(item, IconCatalog.GetById(item.SuggestedIconId), _look, actionGroupId: groupId, actionLabel: label));
        SetStatus(res.Success ? $"Patched {_desktopIcons.Count} Desktop system icons." : res.Message);
        ReloadAllTargets();
    }

    private void RevertSingleDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DesktopTargetItem item) return;
        var res = _patchService.RevertSingleTarget(PatchTargetType.DesktopIcon, $"{item.Clsid}|{item.RegistryValueName}");
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void RevertAllDesktop_Click(object sender, RoutedEventArgs e)
    {
        int count = _patchService.RevertCategory(PatchTargetType.DesktopIcon);
        SetStatus(count < 0 ? PatcherLock.BusyMessage : count > 0 ? $"Reverted {count} Desktop icon(s) to original Windows icons." : "No patched Desktop icons to revert.");
        ReloadAllTargets();
    }

    // ==================== FILE EXTENSION PATCHING ====================

    private void SearchExtBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ApplyFileExtensionFilter();
    }

    private void ApplyFileExtensionFilter()
    {
        string q = (SearchExtBox.Text ?? string.Empty).Trim().ToLowerInvariant();
        FileTypesControl.ItemsSource = _fileExtensions
            .Where(x => string.IsNullOrEmpty(q) ||
                        x.Extension.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        x.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        x.ResolvedProgId.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void PatchCustomExtension_Click(object sender, RoutedEventArgs e)
    {
        string ext = CustomExtBox.Text.Trim();
        if (string.IsNullOrEmpty(ext))
        {
            SetStatus("Enter an extension like .log or .toml first.");
            return;
        }
        if (!ext.StartsWith(".")) ext = "." + ext;
        if (!_customExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            _customExtensions.Add(ext);

        var res = _patchService.PatchFileExtension(ext, _selectedIcon, _look, _customImage, TintCustomCheck.IsChecked == true, raw: _rawIcon);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchFileExtAutoMatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FileExtensionTargetItem item) return;
        var icon = IconCatalog.GetById(item.SuggestedIconId);
        var res = _patchService.PatchFileExtension(item.Extension, icon, _look);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchFileExtWithSelected_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FileExtensionTargetItem item) return;
        var res = _patchService.PatchFileExtension(item.Extension, _selectedIcon, _look, _customImage, TintCustomCheck.IsChecked == true, raw: _rawIcon);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void PatchAllFileTypes_Click(object sender, RoutedEventArgs e)
    {
        var visible = (FileTypesControl.ItemsSource as IEnumerable<FileExtensionTargetItem>)?.ToList() ?? _fileExtensions;
        string label = $"Batch: File Extensions ({visible.Count})";
        var res = _patchService.RunBatch(label, visible, (item, groupId) =>
            _patchService.PatchFileExtension(item.Extension, IconCatalog.GetById(item.SuggestedIconId), _look, actionGroupId: groupId, actionLabel: label));
        SetStatus(res.Success ? $"Patched {visible.Count} file extension icons." : res.Message);
        ReloadAllTargets();
    }

    private void RevertSingleFileExt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FileExtensionTargetItem item) return;
        var res = _patchService.RevertSingleTarget(PatchTargetType.FileExtension, item.Extension);
        SetStatus(res.Message);
        ReloadAllTargets();
    }

    private void RevertAllFileTypes_Click(object sender, RoutedEventArgs e)
    {
        int count = _patchService.RevertCategory(PatchTargetType.FileExtension);
        SetStatus(count < 0 ? PatcherLock.BusyMessage : count > 0 ? $"Reverted {count} file extension icon(s) to original defaults." : "No patched file extensions to revert.");
        ReloadAllTargets();
    }

    // ==================== APP SHORTCUT PATCHING ====================

    private void AppLocationFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyAppFilter();
    }

    private void SearchAppsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ApplyAppFilter();
    }

    private void ApplyAppFilter()
    {
        string q = (SearchAppsBox.Text ?? string.Empty).Trim().ToLowerInvariant();
        string? loc = null;
        if (AppLocDesktop.IsChecked == true) loc = "Desktop";
        else if (AppLocTaskbar.IsChecked == true) loc = "Taskbar";
        else if (AppLocStart.IsChecked == true) loc = "Start Menu";

        AppsControl.ItemsSource = _appShortcuts
            .Where(a => loc == null || a.LocationGroup.Contains(loc, StringComparison.OrdinalIgnoreCase))
            .Where(a => string.IsNullOrEmpty(q) ||
                        a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        a.ShortcutPath.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void RescanApps_Click(object sender, RoutedEventArgs e)
    {
        _appsDiscovered = true;
        _appShortcuts = _patchService.DiscoverAppShortcuts();
        ApplyAppFilter();
        SetStatus($"Discovered {_appShortcuts.Count} app shortcuts across Desktop, Taskbar & Start Menu.");
    }

    private void BrowseShortcut_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select App or Web Shortcut",
            Filter = "Shortcuts (*.lnk;*.url)|*.lnk;*.url"
        };
        if (dlg.ShowDialog() != true) return;

        var item = new AppShortcutTargetItem
        {
            Name = Path.GetFileNameWithoutExtension(dlg.FileName),
            ShortcutPath = dlg.FileName,
            LocationGroup = "Custom",
            SuggestedIconId = IconCatalog.SuggestIconForAppName(Path.GetFileNameWithoutExtension(dlg.FileName))
        };

        var res = _patchService.PatchAppShortcut(item, _selectedIcon, _look, true, _customImage, TintCustomCheck.IsChecked == true, raw: _rawIcon);
        res = ElevateIfNeeded(res, () => PatchJob("PatchAppShortcut", item.ShortcutPath, item.Name, _selectedIcon));
        SetStatus(res.Message);
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void PatchAppAutoMatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not AppShortcutTargetItem item) return;
        var icon = IconCatalog.GetById(item.SuggestedIconId);
        var res = _patchService.PatchAppShortcut(item, icon, _look);
        res = ElevateIfNeeded(res, () => PatchJob("PatchAppShortcut", item.ShortcutPath, item.Name, icon, useSelection: false));
        SetStatus(res.Message);
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void PatchAppWithSelected_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not AppShortcutTargetItem item) return;
        var res = _patchService.PatchAppShortcut(item, _selectedIcon, _look, true, _customImage, TintCustomCheck.IsChecked == true, raw: _rawIcon);
        res = ElevateIfNeeded(res, () => PatchJob("PatchAppShortcut", item.ShortcutPath, item.Name, _selectedIcon));
        SetStatus(res.Message);
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void PatchAllApps_Click(object sender, RoutedEventArgs e)
    {
        EnsureAppsDiscovered();
        var visible = (AppsControl.ItemsSource as IEnumerable<AppShortcutTargetItem>)?.ToList() ?? _appShortcuts;
        if (visible.Count == 0)
        {
            SetStatus("No app shortcuts listed to patch.");
            return;
        }

        var confirm = MessageBox.Show(
            $"Auto-match and patch all {visible.Count} listed shortcut(s)?\n\nYou can undo this as one action from Backups.",
            "Patch All Listed Apps", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var apps = SkipProtected(visible, a => IconPatchService.ShortcutNeedsAdmin(a.ShortcutPath), a => $"{a.Name}  ({a.ShortcutPath})");
        if (apps == null) return;
        string label = $"Batch: App Shortcuts ({apps.Count})";
        var res = _patchService.RunBatch(label, apps, (item, groupId) =>
            _patchService.PatchAppShortcut(item, IconCatalog.GetById(item.SuggestedIconId), _look, actionGroupId: groupId, actionLabel: label));
        _appShortcuts = _patchService.DiscoverAppShortcuts();
        SetStatus(res.Success ? $"Patched {apps.Count} app shortcuts (protected Start-menu ones as your own copy)." : res.Message);
        ReloadAllTargets();
    }

    private void RevertSingleApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not AppShortcutTargetItem item) return;
        var entry = _patchService.Backups.FindActiveBackup(PatchTargetType.AppShortcut, item.ShortcutPath);
        var res = RestoreWithElevation(entry, _patchService.RevertSingleTarget(PatchTargetType.AppShortcut, item.ShortcutPath));
        SetStatus(res.Message);
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void RevertAllApps_Click(object sender, RoutedEventArgs e)
    {
        int count = _patchService.RevertCategory(PatchTargetType.AppShortcut);
        SetStatus(count < 0 ? PatcherLock.BusyMessage : count > 0 ? $"Reverted {count} app shortcut icon(s) to original defaults." : "No patched app shortcuts to revert.");
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    // ==================== BACKUPS & CACHE ====================

    private void UndoLastSingle_Click(object sender, RoutedEventArgs e)
    {
        var latest = _patchService.Backups.Entries.FirstOrDefault();
        var res = RestoreWithElevation(latest, _patchService.RevertLastSingleAction());
        SetStatus(res.Message);
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void UndoLastWholeAction_Click(object sender, RoutedEventArgs e)
    {
        var res = _patchService.RevertLastWholeAction();
        SetStatus(res.Message);
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void RevertBatchGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not PatchBackupEntry entry) return;
        int count = _patchService.RevertBatchGroup(entry.ActionGroupId);
        SetStatus(count < 0 ? PatcherLock.BusyMessage : $"Reverted whole action '{entry.ActionLabel}' ({count} item{(count == 1 ? "" : "s")}).");
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void RestoreSingle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not PatchBackupEntry entry) return;
        var res = RestoreWithElevation(entry, _patchService.RestoreEntry(entry));
        SetStatus(res.Message);
        if (_appsDiscovered && entry.TargetType == PatchTargetType.AppShortcut)
            _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        if (_patchService.Backups.Entries.Count == 0)
        {
            SetStatus("No active patched icons to restore.");
            return;
        }
        var outcomes = RestoreFlow.Run(this, _patchService, _patchService.Backups.Entries.ToList());
        ShowBackupLoadProblem();
        int restored = outcomes.Count(o => o.Result.Success);
        string refresh = _patchService.RefreshWindowsIconCache(restartExplorer: false);
        SetStatus($"Restored {restored} of {outcomes.Count} patched item(s) back to their original Windows icons. {refresh}");
        if (_appsDiscovered) _appShortcuts = _patchService.DiscoverAppShortcuts();
        ReloadAllTargets();
    }

    private void RefreshCache_Click(object sender, RoutedEventArgs e)
    {
        SetStatus(_patchService.RefreshWindowsIconCache(restartExplorer: false));
    }

    private void HardClearCache_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "This will briefly restart Windows Explorer (explorer.exe) and clear iconcache_*.db to force Windows 11 to reload all updated icons immediately.\n\nProceed?",
            "Restart Explorer & Clear Icon Cache",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;
        SetStatus(_patchService.RefreshWindowsIconCache(restartExplorer: true));
    }
}
