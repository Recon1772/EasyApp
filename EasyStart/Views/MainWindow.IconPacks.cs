using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>Icon packs from Icon Studio: the per-item picker and the palette commands.</summary>
public partial class MainWindow
{
    private const string Check = "";

    private void RegisterIconPackCommands()
    {
        Reg("iconPack.choose", "Choose icon pack folder…", "Icon packs", "", ChooseIconPack, () => !SafeMode.IsOn, "icon studio theme style icons");
        Reg("iconPack.all", "Icon pack: use for every pinned item on or off", "Icon packs", "", ToggleIconPackAll,
            () => !SafeMode.IsOn && ConfigService.Current.IconPack.Length > 0, "icon studio automatic");
        Reg("iconPack.off", "Icon pack: stop using it", "Icon packs", "", () => SetIconPack(""),
            () => !SafeMode.IsOn && ConfigService.Current.IconPack.Length > 0, "icon studio original icons");
    }

    private void ChooseIconPack()
    {
        string? dir = WithDialog(() =>
        {
            try
            {
                var dlg = new OpenFolderDialog { Title = "Choose an icon pack exported by Icon Studio (IconStudio_…)" };
                return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
            }
            catch (Exception ex) { Log.Error("Folder picker failed", ex); return null; }
        });
        if (dir == null) return;
        if (!IconPackService.LooksLikePack(dir))
        {
            WithDialog(() => { ConfirmDialog.Info(this, "ICON PACK", "No Icon Studio icons were found in that folder. In Icon Studio, use \"Export full icon pack\", then pick the IconStudio_… folder it makes."); return 0; });
            return;
        }
        SetIconPack(dir);
    }

    private void SetIconPack(string dir)
    {
        if (SafeMode.IsOn) return;
        ConfigService.Current.IconPack = dir;
        ConfigService.Save();
        IconPackService.ClearCache();
        _vm.ApplyPackIcons();
    }

    private void ToggleIconPackAll()
    {
        if (SafeMode.IsOn) return;
        ConfigService.Current.IconPackAll = !ConfigService.Current.IconPackAll;
        ConfigService.Save();
        _vm.ApplyPackIcons();
    }

    /// <summary>
    /// "Icon from pack…" in a tile, folder or group menu (only while the profile has a pack). <paramref name="folderLike"/>
    /// limits the choices to folder icons (true) or app icons (false); null offers both (links, workspaces).
    /// </summary>
    private void AddPackIconItem(ContextMenu menu, string key, bool? folderLike, UIElement target)
    {
        if (ConfigService.Current.IconPack.Length == 0 || SafeMode.IsOn) return;
        menu.Items.Add(Item("Icon from pack…", "", () => Dispatcher.BeginInvoke(() => ShowPackPicker(key, folderLike, target))));
    }

    /// <summary>A menu of the pack's icons for one item, plus Automatic and Original.</summary>
    private void ShowPackPicker(string key, bool? folderLike, UIElement target)
    {
        var c = ConfigService.Current;
        c.IconOverrides.TryGetValue(key, out var chosen);
        var menu = new ContextMenu();
        menu.Items.Add(Item(c.IconPackAll ? "Automatic" : "Automatic (off for this profile)", chosen == null ? Check : "", () => SetPackIcon(key, null)));
        menu.Items.Add(Item("Original icon", chosen == IconPackService.Original ? Check : "", () => SetPackIcon(key, IconPackService.Original)));
        menu.Items.Add(new Separator());
        foreach (var icon in IconPackService.Icons.Where(i => folderLike == null || i.IsFolder == folderLike))
        {
            string id = icon.Id;
            menu.Items.Add(Item(icon.Name, chosen == id ? Check : "", () => SetPackIcon(key, id)));
        }
        if (!IsVisible || _hiding) return;
        ShowContextMenu(menu, target);
    }

    private void SetPackIcon(string key, string? id)
    {
        if (SafeMode.IsOn) return;
        var o = ConfigService.Current.IconOverrides;
        if (id == null) o.Remove(key); else o[key] = id;
        ConfigService.Save();
        _vm.ApplyPackIcons();
    }
}
