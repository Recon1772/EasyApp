using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>Profiles: the pill in the top bar, palette commands, and the time-of-day switch on open.</summary>
public partial class MainWindow
{
    private const string ProfileSwitchPrefix = "profile.switch.";

    private void RegisterProfileCommands()
    {
        CommandService.RemoveWhere(c => c.Id.StartsWith(ProfileSwitchPrefix, StringComparison.Ordinal));
        Reg("profile.new", "New profile (copy of this one)…", "Profiles", "", NewProfileDialog, () => !SafeMode.IsOn, "study work personal setup");
        Reg("profile.edit", "Edit profiles", "Profiles", "", () => App.Current.OpenSettings("profiles"), keywords: "rename delete schedule time study work personal");
        foreach (var p in ConfigService.Current.Profiles)
        {
            string id = p.Id;
            Reg(ProfileSwitchPrefix + id, "Profile: " + p.Name, "Profiles", "", () => SwitchProfile(id),
                () => !SafeMode.IsOn && ConfigService.Current.ActiveProfile != id, "switch profile setup");
        }
        _vm.RefreshProfile();
    }

    /// <summary>Switches to another profile and re-applies theme, layout, pins and widgets.</summary>
    public void SwitchProfile(string id)
    {
        if (SafeMode.IsOn) return;
        if (App.Current.SettingsOpen)
        {
            // Settings holds an edited copy of this profile's values; saving it would write them into the other one.
            WithDialog(() => { ConfirmDialog.Info(this, "PROFILES", "Close Settings first, then switch profiles."); return 0; });
            return;
        }
        if (!ProfileService.Switch(ConfigService.Current, id)) return;
        ConfigService.Save();
        Log.Info($"Switched to profile '{ProfileService.Active(ConfigService.Current).Name}'");
        App.Current.ApplySettings(); // theme, pins, folders, widgets, layout, commands
    }

    private void NewProfileDialog()
    {
        if (SafeMode.IsOn) return;
        var answer = WithDialog(() => InputDialog.Ask(this, "NEW PROFILE", "Name (starts as a copy of this profile)", "", "Create"));
        if (answer is not { } a || a.First.Length == 0) return;
        var p = ProfileService.Create(ConfigService.Current, a.First);
        ConfigService.Save();
        SwitchProfile(p.Id);
    }

    /// <summary>Time-of-day rules, checked as the menu opens (no timer runs while it is closed).</summary>
    private void CheckProfileSchedule()
    {
        if (SafeMode.IsOn || App.Current.SettingsOpen) return;
        var c = ConfigService.Current;
        if (ProfileService.DueSwitch(c, DateTime.Now) is not { } id) return;
        if (id == c.ActiveProfile) ConfigService.Save(); // remembers this window, so a later manual switch sticks
        else SwitchProfile(id);
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        var c = ConfigService.Current;
        var menu = new ContextMenu();
        foreach (var p in c.Profiles)
        {
            string id = p.Id;
            bool active = id == c.ActiveProfile;
            menu.Items.Add(Item(p.Name, active ? "" : "", () => SwitchProfile(id), !active && !SafeMode.IsOn));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("New profile…", "", NewProfileDialog, !SafeMode.IsOn));
        menu.Items.Add(Item("Edit profiles…", "", () => App.Current.OpenSettings("profiles")));
        ShowContextMenu(menu, (UIElement)sender);
    }
}
