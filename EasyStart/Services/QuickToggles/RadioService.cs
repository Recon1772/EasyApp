using Windows.Devices.Radios;
using Windows.UI.Shell;

namespace EasyStart.Services.QuickToggles;

/// <summary>
/// Wi-Fi and Bluetooth through Windows.Devices.Radios (the API behind the Windows quick settings),
/// and focus sessions through Windows.UI.Shell.FocusSessionManager (Windows 11 22H2 and later).
/// Each is null when this PC doesn't have it. State changes made elsewhere (the tray, Settings,
/// a hardware switch) raise <see cref="Changed"/> on a worker thread.
/// </summary>
public static class RadioService
{
    private static Radio? _wifi, _bluetooth;
    private static FocusSessionManager? _focus;
    private static bool _started;
    private const string FocusFeatureId = "com.microsoft.windows.focussessionmanager.1";

    public static event Action? Changed;

    public static async Task StartAsync()
    {
        if (_started) { await RefreshRadiosAsync(); return; }
        _started = true;
        StartFocus();
        await RefreshRadiosAsync();
    }

    /// <summary>Looks the radios up again (an adapter may have been plugged in or enabled since).</summary>
    private static async Task RefreshRadiosAsync()
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
            {
                Log.Warn("Radio access is not allowed; Wi-Fi and Bluetooth toggles are hidden");
                return;
            }
            var radios = await Radio.GetRadiosAsync();
            var wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (wifi != null && wifi.Name != _wifi?.Name) wifi.StateChanged += (_, _) => Changed?.Invoke();
            if (bt != null && bt.Name != _bluetooth?.Name) bt.StateChanged += (_, _) => Changed?.Invoke();
            _wifi = wifi ?? _wifi;
            _bluetooth = bt ?? _bluetooth;
        }
        catch (Exception ex) { Log.Warn($"Radios unavailable: {ex.Message}"); }
        Changed?.Invoke();
    }

    private static void StartFocus()
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || !FocusSessionManager.IsSupported) return;
            // Starting a focus session is a Windows "limited access feature": only apps Microsoft has given an
            // unlock token may do it, and the rest get "Access is denied". Without it the toggle stays hidden.
            var access = Windows.ApplicationModel.LimitedAccessFeatures.TryUnlockFeature(FocusFeatureId, "", "").Status;
            if (access is not (Windows.ApplicationModel.LimitedAccessFeatureStatus.Available or Windows.ApplicationModel.LimitedAccessFeatureStatus.AvailableWithoutToken))
            {
                Log.Info($"Focus sessions are locked for this app ({access}); the Focus toggle is hidden");
                return;
            }
            _focus = FocusSessionManager.GetDefault();
            _focus.IsFocusActiveChanged += (_, _) => Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _focus = null;
            Log.Warn($"Focus sessions unavailable: {ex.Message}");
        }
    }

    /// <summary>On, off, or null when there is no such radio.</summary>
    public static bool? WifiOn => State(_wifi);
    public static bool? BluetoothOn => State(_bluetooth);

    private static bool? State(Radio? r)
    {
        try { return r == null ? null : r.State == RadioState.On; }
        catch { return null; }
    }

    public static bool? FocusOn
    {
        get
        {
            try { return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && _focus != null ? _focus.IsFocusActive : null; }
            catch { return null; }
        }
    }

    public static Task SetWifiAsync(bool on) => SetAsync(_wifi, on);
    public static Task SetBluetoothAsync(bool on) => SetAsync(_bluetooth, on);

    private static async Task SetAsync(Radio? r, bool on)
    {
        if (r == null) return;
        try
        {
            var result = await r.SetStateAsync(on ? RadioState.On : RadioState.Off);
            if (result != RadioAccessStatus.Allowed) Log.Warn($"{r.Kind} could not be switched: {result}");
        }
        catch (Exception ex) { Log.Warn($"{r.Kind} switch failed: {ex.Message}"); }
        Changed?.Invoke();
    }

    /// <summary>Starts a focus session (Windows turns on Do not disturb with it by default) or ends the running one.</summary>
    public static void SetFocus(bool on)
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || _focus == null) return;
            if (on) _focus.TryStartFocusSession();
            else _focus.DeactivateFocus();
        }
        catch (Exception ex) { Log.Warn($"Focus switch failed: {ex.Message}"); }
        Changed?.Invoke();
    }
}
