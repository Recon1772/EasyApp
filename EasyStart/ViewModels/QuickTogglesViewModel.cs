using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using EasyStart.Services;
using EasyStart.Services.QuickToggles;

namespace EasyStart.ViewModels;

/// <summary>
/// The quick toggles at the top of the right column: Wi-Fi, Bluetooth, Focus, dark mode, volume and
/// brightness. A control this PC doesn't have is hidden. Changes made elsewhere (tray, Settings,
/// keyboard keys) show up through each API's own change notification, or when the menu opens.
/// </summary>
public sealed class QuickTogglesViewModel : ObservableObject
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly DispatcherTimer _brightnessSet;
    private bool? _wifi, _bluetooth, _focus;
    private bool _dark, _muted, _hasVolume, _hasBrightness;
    private int _volume, _brightness, _pendingBrightness;
    private bool _updating; // true while values come from the system, so setters don't write them back
    private static readonly object DarkLock = new(); // quick double clicks flip twice, in order

    public QuickTogglesViewModel()
    {
        _brightnessSet = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _brightnessSet.Tick += (_, _) =>
        {
            _brightnessSet.Stop();
            int level = _pendingBrightness;
            Task.Run(() => BrightnessService.Set(level));
        };
        RadioService.Changed += () => _ui.BeginInvoke(ReadRadios);
        VolumeService.Changed += () => _ui.BeginInvoke(ReadVolume);
        ThemeService.ThemeChanged += ReadDarkMode; // Windows' colour mode changed (or EasyStart's theme)
        SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == UserPreferenceCategory.General) _ui.BeginInvoke(ReadDarkMode); };
    }

    /// <summary>Re-reads everything; called each time the menu opens.</summary>
    public void Refresh()
    {
        // Loading the WinRT radio and focus APIs takes a moment the first time: keep it off the UI thread.
        Task.Run(RadioService.StartAsync);
        VolumeService.Refresh();
        ReadVolume();
        ReadRadios();
        ReadDarkMode();
        OnPropertyChanged(nameof(ExpansionOn));
        Task.Run(BrightnessService.Read).ContinueWith(t => _ui.BeginInvoke(() =>
        {
            int? b = t.IsCompletedSuccessfully ? t.Result : null;
            // WMI now and then fails one read ("Unspecified error"): once brightness has worked, keep the slider.
            if (b.HasValue) HasBrightness = true;
            if (b.HasValue && !_brightnessSet.IsEnabled) FromSystem(() => Brightness = b.Value);
        }), TaskScheduler.Default);
    }

    private void FromSystem(Action set)
    {
        _updating = true;
        try { set(); } finally { _updating = false; }
    }

    private void ReadRadios()
    {
        _wifi = RadioService.WifiOn;
        _bluetooth = RadioService.BluetoothOn;
        _focus = RadioService.FocusOn;
        foreach (var p in new[] { nameof(HasWifi), nameof(WifiOn), nameof(HasBluetooth), nameof(BluetoothOn), nameof(HasFocus), nameof(FocusOn) })
            OnPropertyChanged(p);
    }

    private void ReadVolume()
    {
        int? level = VolumeService.Level;
        HasVolume = level.HasValue;
        FromSystem(() =>
        {
            if (level.HasValue) Volume = level.Value;
            Muted = VolumeService.Muted;
        });
    }

    private void ReadDarkMode()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            Set(ref _dark, k?.GetValue("AppsUseLightTheme") is int v && v == 0, nameof(DarkOn));
        }
        catch { }
    }

    // ---- Bindable state ----------------------------------------------------------------------

    public bool HasWifi => _wifi.HasValue;
    public bool WifiOn => _wifi == true;
    public bool HasBluetooth => _bluetooth.HasValue;
    public bool BluetoothOn => _bluetooth == true;
    public bool HasFocus => _focus.HasValue;
    public bool FocusOn => _focus == true;
    public bool DarkOn => _dark;
    public bool ExpansionOn => ConfigService.Current.TextExpansion && !SafeMode.IsOn;

    public bool HasVolume { get => _hasVolume; private set => Set(ref _hasVolume, value); }
    public bool HasBrightness { get => _hasBrightness; private set => Set(ref _hasBrightness, value); }

    public bool Muted
    {
        get => _muted;
        set { if (Set(ref _muted, value)) { OnPropertyChanged(nameof(VolumeGlyph)); if (!_updating) VolumeService.SetMuted(value); } }
    }

    public int Volume
    {
        get => _volume;
        set { if (Set(ref _volume, Math.Clamp(value, 0, 100))) { OnPropertyChanged(nameof(VolumeGlyph)); if (!_updating) VolumeService.SetLevel(_volume); } }
    }

    /// <summary>Speaker glyph: muted, or by level (Segoe Fluent Icons).</summary>
    public string VolumeGlyph => _muted || _volume == 0 ? "" : _volume < 34 ? "" : _volume < 67 ? "" : "";

    public int Brightness
    {
        get => _brightness;
        set
        {
            if (!Set(ref _brightness, Math.Clamp(value, 0, 100)) || _updating) return;
            // WMI is slow: set the last value once the slider rests for a moment, off the UI thread.
            _pendingBrightness = _brightness;
            _brightnessSet.Stop();
            _brightnessSet.Start();
        }
    }

    // ---- Actions (buttons and palette commands) ----------------------------------------------

    public void ToggleWifi() { if (_wifi.HasValue) _ = RadioService.SetWifiAsync(!_wifi.Value); }
    public void ToggleBluetooth() { if (_bluetooth.HasValue) _ = RadioService.SetBluetoothAsync(!_bluetooth.Value); }
    public void ToggleFocus() { if (_focus.HasValue) RadioService.SetFocus(!_focus.Value); }

    /// <summary>Switches Windows between dark and light; EasyStart follows when its theme is "Follow Windows".</summary>
    public void ToggleDarkMode()
    {
        // The change is broadcast to every window, which can take seconds: show the new state now and
        // do the switch on a worker so the menu stays responsive. Windows then re-themes EasyStart.
        Set(ref _dark, !_dark, nameof(DarkOn));
        Task.Run(() => { lock (DarkLock) ThemeService.ToggleWindowsMode(); }).ContinueWith(_ => _ui.BeginInvoke(ReadDarkMode), TaskScheduler.Default);
    }

    /// <summary>Text expansion on or off (saved; safe mode never writes config, so it stays off there).</summary>
    public void ToggleExpansion()
    {
        if (SafeMode.IsOn) return;
        ConfigService.Current.TextExpansion = !ConfigService.Current.TextExpansion;
        ConfigService.Save();
        TextExpansionService.Apply();
        OnPropertyChanged(nameof(ExpansionOn));
    }

    public void StepVolume(int delta) { if (HasVolume) { Muted = false; Volume += delta; } }
    public void StepBrightness(int delta) { if (HasBrightness) Brightness += delta; }

    // ---- Per-app mixer and output device (read only while expanded; closed when the menu closes) ----

    private bool _mixerOpen;
    public ObservableCollection<MixerAppItem> MixerApps { get; } = new();
    public ObservableCollection<OutputDevice> Outputs { get; } = new();
    public bool MixerOpen { get => _mixerOpen; private set { if (Set(ref _mixerOpen, value)) OnPropertyChanged(nameof(MixerGlyph)); } }
    public bool NoMixerApps => MixerApps.Count == 0;
    public bool CanSwitchOutput => Outputs.Count > 1;
    /// <summary>Chevron down (closed) or up (open).</summary>
    public string MixerGlyph => _mixerOpen ? "" : "";

    public void ToggleMixer() { if (_mixerOpen) CloseMixer(); else OpenMixer(); }

    public void OpenMixer()
    {
        MixerOpen = true;
        LoadMixer();
    }

    public void CloseMixer()
    {
        foreach (var a in MixerApps) a.Release();
        MixerApps.Clear();
        Outputs.Clear();
        MixerOpen = false;
    }

    private void LoadMixer()
    {
        foreach (var a in MixerApps) a.Release();
        MixerApps.Clear();
        foreach (var s in AudioMixerService.Sessions()) MixerApps.Add(new MixerAppItem(s));
        Outputs.Clear();
        foreach (var d in AudioMixerService.Outputs()) Outputs.Add(d);
        OnPropertyChanged(nameof(NoMixerApps));
        OnPropertyChanged(nameof(CanSwitchOutput));
    }

    /// <summary>Makes the device Windows' default output; the master slider and app list follow it.</summary>
    public void SetOutput(OutputDevice device)
    {
        if (!device.IsDefault && AudioMixerService.SetDefault(device.Id))
        {
            VolumeService.Refresh();
            ReadVolume();
        }
        if (_mixerOpen) LoadMixer(); // also puts the pills back if switching failed
    }

    /// <summary>Palette: switch to the next output device.</summary>
    public void NextOutput()
    {
        if (AudioMixer.Next(AudioMixerService.Outputs()) is { } next) SetOutput(next);
    }
}

/// <summary>One app in the volume mixer.</summary>
public sealed class MixerAppItem : ObservableObject
{
    private readonly AudioMixerService.AppSessions _sessions;
    private int _level;
    private bool _muted, _requested;
    private IconService.IconPair? _icons;

    public MixerAppItem(AudioMixerService.AppSessions sessions)
    {
        _sessions = sessions;
        _level = sessions.Level;
        _muted = sessions.Muted;
    }

    public string Name => _sessions.Name;

    public int Level
    {
        get => _level;
        set { if (Set(ref _level, Math.Clamp(value, 0, 100))) { _sessions.Level = _level; OnPropertyChanged(nameof(Glyph)); } }
    }

    public bool Muted
    {
        get => _muted;
        set { if (Set(ref _muted, value)) { _sessions.Muted = value; OnPropertyChanged(nameof(Glyph)); OnPropertyChanged(nameof(MuteTip)); } }
    }

    public string Glyph => _muted || _level == 0 ? "" : _level < 34 ? "" : _level < 67 ? "" : "";
    public string MuteTip => (_muted ? "Unmute " : "Mute ") + Name;
    public string SliderName => Name + " volume";

    /// <summary>The app's icon (loaded lazily from its exe).</summary>
    public ImageSource? Icon
    {
        get
        {
            if (_sessions.ExePath == null) return null;
            if (!_requested)
            {
                _requested = true;
                IconService.Request(_sessions.ExePath, pair => { _icons = pair; OnPropertyChanged(nameof(Icon)); });
            }
            return _icons == null ? null : IconService.Greyscale ? _icons.Grey : _icons.Color;
        }
    }

    public void Release() => _sessions.Release();
}
