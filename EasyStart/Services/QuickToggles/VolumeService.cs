using System.Runtime.InteropServices;

namespace EasyStart.Services.QuickToggles;

/// <summary>
/// Master volume and mute of the default output device, through Core Audio's IAudioEndpointVolume
/// (the API the Windows volume flyout uses). Changes made anywhere else arrive through its callback.
/// </summary>
public static class VolumeService
{
    private static IAudioEndpointVolume? _endpoint;
    private static Callback? _callback;
    /// <summary>Marks our own changes, so their notifications are not echoed back to the slider.</summary>
    private static Guid _context = Guid.NewGuid();

    /// <summary>Raised (on a worker thread) when the volume or mute changes outside EasyStart.</summary>
    public static event Action? Changed;

    public static bool Available => _endpoint != null;

    /// <summary>Picks up the current default output device; no device (or no audio service) leaves it unavailable.</summary>
    public static void Refresh()
    {
        Release();
        try
        {
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device) != 0 || device == null) return;
                try
                {
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o);
                    _endpoint = (IAudioEndpointVolume)o;
                    _callback = new Callback();
                    _endpoint.RegisterControlChangeNotify(_callback);
                }
                finally { Marshal.ReleaseComObject(device); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex)
        {
            Log.Warn($"No volume control: {ex.Message}");
            Release();
        }
    }

    private static void Release()
    {
        try { if (_endpoint != null && _callback != null) _endpoint.UnregisterControlChangeNotify(_callback); } catch { }
        if (_endpoint != null) try { Marshal.ReleaseComObject(_endpoint); } catch { }
        _endpoint = null;
        _callback = null;
    }

    /// <summary>0..100, or null when there is no output device.</summary>
    public static int? Level
    {
        get
        {
            try { if (_endpoint == null) return null; _endpoint.GetMasterVolumeLevelScalar(out float v); return (int)Math.Round(v * 100); }
            catch { return null; }
        }
    }

    public static bool Muted
    {
        get { try { if (_endpoint == null) return false; _endpoint.GetMute(out bool m); return m; } catch { return false; } }
    }

    public static void SetLevel(int percent)
    {
        try { _endpoint?.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref _context); }
        catch (Exception ex) { Log.Warn($"Setting volume failed: {ex.Message}"); }
    }

    public static void SetMuted(bool muted)
    {
        try { _endpoint?.SetMute(muted, ref _context); }
        catch (Exception ex) { Log.Warn($"Setting mute failed: {ex.Message}"); }
    }

    [ComVisible(true)]
    private sealed class Callback : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr data)
        {
            // AUDIO_VOLUME_NOTIFICATION_DATA starts with the event context GUID of whoever made the change.
            try { if (data != IntPtr.Zero && Marshal.PtrToStructure<Guid>(data) == _context) return 0; } catch { }
            Changed?.Invoke();
            return 0;
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr notifyData);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        void UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float levelDb, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float levelDb);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
