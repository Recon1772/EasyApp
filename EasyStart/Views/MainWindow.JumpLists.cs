using System.Windows;
using System.Windows.Controls;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>Jump lists of pinned apps: pinned items, recent documents and tasks in the tile menu.</summary>
public partial class MainWindow
{
    private const int MaxJumpRows = 8;

    private void RegisterJumpListCommands()
    {
        Reg("jumpList.toggle", "Jump lists on pinned apps: turn on or off", "Pins", "", () =>
        {
            ConfigService.Current.ShowJumpLists = !ConfigService.Current.ShowJumpLists;
            ConfigService.Save();
            _vm.RebuildPins(); // shows or hides the tiles' arrow
        }, keywords: "recent documents tasks jumplist");
        Reg("recent.clear", "Clear recent files…", "Pins", "", ClearRecentDialog, keywords: "history jump list documents privacy");
    }

    /// <summary>Adds the PINNED, RECENT and TASKS sections for <paramref name="app"/>, then a separator.</summary>
    private async Task AddJumpList(ContextMenu menu, AppEntry app)
    {
        JumpListData data;
        try { data = await JumpListService.GetAsync(app.Target, app.Name); }
        catch (Exception ex) { Log.Warn($"Jump list failed: {ex.Message}"); return; }

        var pins = ConfigService.Current.JumpListPins.TryGetValue(app.Target, out var list) ? list : new List<JumpPin>();
        bool IsPinned(JumpItem i) => pins.Any(p => Same(p, i));

        int before = menu.Items.Count;
        AddSection(menu, "PINNED", pins.Select(p => new JumpItem(p.Name, p.Path, p.Arguments)), app, data, true);
        AddSection(menu, "RECENT", data.Recent.Where(i => !IsPinned(i)), app, data, false);
        AddSection(menu, "TASKS", data.Tasks.Where(i => !IsPinned(i)), app, data, false);
        if (menu.Items.Count > before) menu.Items.Add(new Separator());
    }

    private void AddSection(ContextMenu menu, string title, IEnumerable<JumpItem> items, AppEntry app, JumpListData data, bool pinned)
    {
        var rows = items.Take(MaxJumpRows).ToList();
        if (rows.Count == 0) return;
        menu.Items.Add(new MenuItem
        {
            Header = new TextBlock { Text = title, Style = (Style)FindResource("Header"), FontSize = 11 },
            IsHitTestVisible = false,
            Focusable = false,
        });
        foreach (var i in rows) menu.Items.Add(JumpRow(app, i, data, pinned));
    }

    /// <summary>A row that opens the item, with a pin button on the right that keeps the menu open.</summary>
    private MenuItem JumpRow(AppEntry app, JumpItem item, JumpListData data, bool pinned)
    {
        var pinGlyph = new TextBlock { Style = (Style)FindResource("Glyph"), FontSize = 11, Foreground = (System.Windows.Media.Brush)FindResource("SubBrush") };
        var pin = new Button { Style = (Style)FindResource("GhostButton"), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(12, 0, 0, 0), Content = pinGlyph };
        void ShowPinState()
        {
            pinGlyph.Text = pinned ? "" : "";
            pin.ToolTip = pinned ? "Unpin from this list" : "Pin to this list";
        }
        ShowPinState();
        pin.Click += (_, e) =>
        {
            e.Handled = true;
            pinned = SetJumpPin(app, item, !pinned);
            ShowPinState();
        };

        var row = new DockPanel { MinWidth = 230, MaxWidth = 360 };
        DockPanel.SetDock(pin, Dock.Right);
        row.Children.Add(pin);
        var label = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = item.IsTask ? "" : "", Style = (Style)FindResource("Glyph"), FontSize = 13, Width = 18 });
        label.Children.Add(new TextBlock { Text = item.Name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270 });
        row.Children.Add(label);

        var mi = new MenuItem { Header = row, ToolTip = item.IsTask ? null : item.Path };
        mi.Click += (_, _) =>
        {
            try { if (OpenJumpItem(item, data.Exe)) HideMenu(); }
            catch (Exception ex) { Log.Error($"Jump list item '{item.Name}' failed", ex); }
        };
        return mi;
    }

    /// <summary>Tasks run their program; documents open with the app (or their default app for packaged apps).</summary>
    private static bool OpenJumpItem(JumpItem item, string? exe)
    {
        if (item.IsTask) return ShellService.Open(item.Path, item.Arguments);
        if (!File.Exists(item.Path) && !Directory.Exists(item.Path))
        {
            Log.Warn($"Jump list item is gone: {item.Path}");
            return false;
        }
        return exe != null ? ShellService.Open(exe, $"\"{item.Path}\"") : ShellService.Open(item.Path);
    }

    private static bool Same(JumpPin p, JumpItem i) =>
        string.Equals(p.Path, i.Path, StringComparison.OrdinalIgnoreCase) && (p.Arguments ?? "") == (i.Arguments ?? "");

    /// <summary>Pins or unpins an item in the app's jump list; returns the new state.</summary>
    private static bool SetJumpPin(AppEntry app, JumpItem item, bool pin)
    {
        var all = ConfigService.Current.JumpListPins;
        if (!all.TryGetValue(app.Target, out var list)) all[app.Target] = list = new List<JumpPin>();
        list.RemoveAll(p => Same(p, item));
        if (pin) list.Add(new JumpPin { Name = item.Name, Path = item.Path, Arguments = item.Arguments });
        if (list.Count == 0) all.Remove(app.Target);
        ConfigService.Save();
        return pin;
    }

    private void ClearRecentDialog()
    {
        bool ok = WithDialog(() => ConfirmDialog.Ask(this, "CLEAR RECENT FILES",
            "Clear Windows' list of recently opened files for every app? This empties the RECENT card, the recent part of every jump list " +
            "and File Explorer's Recent list. The files themselves are not touched, and items you pinned in EasyStart's jump lists stay. This can't be undone.",
            "Clear", destructive: true));
        if (!ok) return;
        try { JumpListService.ClearRecent(); }
        catch (Exception ex) { Log.Error("Clearing recent files failed", ex); }
        _ = _vm.RefreshRecentAsync(); // the RECENT card
    }
}
