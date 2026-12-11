using System.Windows;
using EasyStart.Services;
using EasyStart.Services.QuickToggles;
using EasyStart.ViewModels;

namespace EasyStart.Views;

/// <summary>Quick toggles in the right column, and their palette commands.</summary>
public partial class MainWindow
{
    private void RegisterQuickToggleCommands()
    {
        var q = _vm.Quick;
        Reg("toggle.wifi", "Wi-Fi: turn on or off", "Quick toggles", "", q.ToggleWifi, () => q.HasWifi, "wireless network radio");
        Reg("toggle.bluetooth", "Bluetooth: turn on or off", "Quick toggles", "", q.ToggleBluetooth, () => q.HasBluetooth, "radio headphones");
        Reg("toggle.focus", "Focus session: start or stop", "Quick toggles", "", q.ToggleFocus, () => q.HasFocus, "do not disturb dnd quiet notifications");
        Reg("toggle.darkMode", "Windows dark mode: on or off", "Quick toggles", "", q.ToggleDarkMode, keywords: "theme light colour");
        Reg("textExpansion.toggle", "Text expansion: turn on or off", "Quick toggles", "", q.ToggleExpansion, () => !SafeMode.IsOn,
            "snippets codes abbreviations autotext expand typing");
        Reg("volume.mute", "Mute or unmute", "Quick toggles", "", () => q.Muted = !q.Muted, () => q.HasVolume, "sound volume speakers");
        Reg("volume.up", "Volume up", "Quick toggles", "", () => q.StepVolume(5), () => q.HasVolume, "sound louder");
        Reg("volume.down", "Volume down", "Quick toggles", "", () => q.StepVolume(-5), () => q.HasVolume, "sound quieter");
        Reg("volume.mixer", "Volume mixer: show apps and output devices", "Quick toggles", "", q.OpenMixer, () => q.HasVolume,
            "sound per app application mixer speakers headphones");
        Reg("audio.output.next", "Switch audio output to the next device", "Quick toggles", "", q.NextOutput, () => q.HasVolume,
            "sound speakers headphones playback device default");
        Reg("brightness.up", "Brightness up", "Quick toggles", "", () => q.StepBrightness(10), () => q.HasBrightness, "screen display brighter");
        Reg("brightness.down", "Brightness down", "Quick toggles", "", () => q.StepBrightness(-10), () => q.HasBrightness, "screen display dimmer");
    }

    private void QuickWifi_Click(object sender, RoutedEventArgs e) => _vm.Quick.ToggleWifi();
    private void QuickBluetooth_Click(object sender, RoutedEventArgs e) => _vm.Quick.ToggleBluetooth();
    private void QuickFocus_Click(object sender, RoutedEventArgs e) => _vm.Quick.ToggleFocus();
    private void QuickDark_Click(object sender, RoutedEventArgs e) => _vm.Quick.ToggleDarkMode();
    private void QuickExpand_Click(object sender, RoutedEventArgs e) => _vm.Quick.ToggleExpansion();
    private void QuickMute_Click(object sender, RoutedEventArgs e) => _vm.Quick.Muted = !_vm.Quick.Muted;
    private void QuickMixer_Click(object sender, RoutedEventArgs e) => _vm.Quick.ToggleMixer();

    private void MixerMute_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MixerAppItem app) app.Muted = !app.Muted;
    }

    private void MixerOutput_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OutputDevice device) _vm.Quick.SetOutput(device);
    }
}
