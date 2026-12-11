using System.Diagnostics;
using System.Runtime.InteropServices;
using EasyStart.Search;

namespace EasyStart.Services.QuickToggles;

/// <summary>An output device (speakers, headphones, …).</summary>
public sealed record OutputDevice(string Id, string Name, bool IsDefault);

/// <summary>What the mixer needs to know about one audio session (see <see cref="AudioMixer.Group"/>).</summary>
public readonly record struct SessionInfo(uint ProcessId, bool IsSystemSounds, bool IsActive, string? DisplayName);

/// <summary>One app in the mixer: all its playing sessions (Chrome has several) under one slider.</summary>
public sealed record MixerGroup(uint ProcessId, string? DisplayName, IReadOnlyList<int> SessionIndexes);

/// <summary>Pure mixer rules (unit tested).</summary>
public static class AudioMixer
{
    /// <summary>
    /// Sessions playing sound right now, one group per process, in the order first seen. Windows' own
    /// system sounds and sessions not tied to one process are left out.
    /// </summary>
    public static List<MixerGroup> Group(IReadOnlyList<SessionInfo> sessions)
    {
        var groups = new List<(uint Pid, string? Name, List<int> Indexes)>();
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            if (!s.IsActive || s.IsSystemSounds || s.ProcessId == 0) continue;
            int g = groups.FindIndex(x => x.Pid == s.ProcessId);
            if (g < 0) groups.Add((s.ProcessId, CleanName(s.DisplayName), new List<int> { i }));
            else
            {
                groups[g].Indexes.Add(i);
                if (groups[g].Name == null && CleanName(s.DisplayName) is { } n) groups[g] = (groups[g].Pid, n, groups[g].Indexes);
            }
        }
        return groups.Select(g => new MixerGroup(g.Pid, g.Name, g.Indexes)).ToList();
    }

    /// <summary>A session's own name, unless it is empty or a resource reference ("@%SystemRoot%\…,-123").</summary>
    public static string? CleanName(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.TrimStart().StartsWith('@') ? null : name.Trim();

    /// <summary>The device after the default one (wrapping round), or null with fewer than two devices.</summary>
    public static OutputDevice? Next(IReadOnlyList<OutputDevice> devices)
    {
        if (devices.Count < 2) return null;
        int i = devices.ToList().FindIndex(d => d.IsDefault);
        return devices[(i + 1) % devices.Count];
    }
}

/// <summary>
/// Per-app volume and output device switching through Core Audio: IAudioSessionManager2 lists the
/// sessions on the default output device, ISimpleAudioVolume sets each one's level and mute. The
/// default device is changed with IPolicyConfig, which Windows does not document (there is no public
/// API for it; volume tools such as EarTrumpet use the same one). It may stop working in a future
/// Windows; then switching fails, is logged and nothing else is affected.
/// </summary>
public static class AudioMixerService
{
    private const int eRender = 0, DEVICE_STATE_ACTIVE = 1, STGM_READ = 0;
    private static readonly Guid EnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid PolicyConfigClsid = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static Guid _context = Guid.NewGuid();

    /// <summary>One app's sessions; owns their COM objects until <see cref="Release"/>.</summary>
    public sealed class AppSessions
    {
        private readonly List<object> _volumes;
        internal AppSessions(uint pid, string name, string? exe, List<object> volumes) { ProcessId = pid; Name = name; ExePath = exe; _volumes = volumes; }

        public uint ProcessId { get; }
        public string Name { get; }
        public string? ExePath { get; }

        /// <summary>0..100 (the first session's level).</summary>
        public int Level
        {
            get { try { ((ISimpleAudioVolume)_volumes[0]).GetMasterVolume(out float v); return (int)Math.Round(v * 100); } catch { return 0; } }
            set
            {
                foreach (ISimpleAudioVolume v in _volumes)
                    try { v.SetMasterVolume(Math.Clamp(value, 0, 100) / 100f, ref _context); } catch (Exception ex) { Log.Warn($"Mixer: setting {Name}'s volume failed: {ex.Message}"); }
            }
        }

        public bool Muted
        {
            get { try { ((ISimpleAudioVolume)_volumes[0]).GetMute(out bool m); return m; } catch { return false; } }
            set
            {
                foreach (ISimpleAudioVolume v in _volumes)
                    try { v.SetMute(value, ref _context); } catch (Exception ex) { Log.Warn($"Mixer: muting {Name} failed: {ex.Message}"); }
            }
        }

        public void Release()
        {
            foreach (var v in _volumes) try { Marshal.ReleaseComObject(v); } catch { }
            _volumes.Clear();
        }
    }

    /// <summary>The apps playing sound on the default output device now.</summary>
    public static List<AppSessions> Sessions()
    {
        var result = new List<AppSessions>();
        IMMDeviceEnumerator? en = null;
        IMMDevice? device = null;
        IAudioSessionEnumerator? sessions = null;
        var controls = new List<IAudioSessionControl2>();
        try
        {
            en = NewEnumerator();
            if (en.GetDefaultAudioEndpoint(eRender, 1, out device) != 0 || device == null) return result;
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 23, IntPtr.Zero, out var o);
            var manager = (IAudioSessionManager2)o;
            try { manager.GetSessionEnumerator(out sessions); }
            finally { Marshal.ReleaseComObject(manager); }

            sessions!.GetCount(out int count);
            var infos = new List<SessionInfo>();
            for (int i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var c);
                var c2 = (IAudioSessionControl2)c;
                controls.Add(c2);
                c2.GetState(out int state);
                uint pid = c2.GetProcessId(out uint p) >= 0 ? p : 0;
                string? name = null;
                try { c2.GetDisplayName(out name); } catch { }
                infos.Add(new SessionInfo(pid, c2.IsSystemSoundsSession() == 0, state == 1 /* AudioSessionStateActive */, name));
            }

            var kept = new HashSet<int>();
            foreach (var g in AudioMixer.Group(infos))
            {
                string? exe = WindowSwitcherPlugin.ExePath(g.ProcessId);
                result.Add(new AppSessions(g.ProcessId, g.DisplayName ?? AppName(g.ProcessId, exe), exe,
                    g.SessionIndexes.Select(i => (object)controls[i]).ToList()));
                kept.UnionWith(g.SessionIndexes);
            }
            // Sessions not shown are released now; shown ones by AppSessions.Release.
            for (int i = 0; i < controls.Count; i++) if (!kept.Contains(i)) Marshal.ReleaseComObject(controls[i]);
            controls.Clear();
        }
        catch (Exception ex)
        {
            Log.Warn($"Mixer: listing apps failed: {ex.Message}");
            foreach (var r in result) r.Release();
            foreach (var c in controls) try { Marshal.ReleaseComObject(c); } catch { }
            result.Clear();
        }
        finally
        {
            if (sessions != null) Marshal.ReleaseComObject(sessions);
            if (device != null) Marshal.ReleaseComObject(device);
            if (en != null) Marshal.ReleaseComObject(en);
        }
        return result;
    }

    private static string AppName(uint pid, string? exe)
    {
        if (exe != null)
        {
            try { if (FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() is { Length: > 0 } d) return d; } catch { }
            return Path.GetFileNameWithoutExtension(exe);
        }
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return $"Process {pid}"; }
    }

    /// <summary>Active output devices, by their Windows name.</summary>
    public static List<OutputDevice> Outputs()
    {
        var list = new List<OutputDevice>();
        IMMDeviceEnumerator? en = null;
        try
        {
            en = NewEnumerator();
            string? defaultId = null;
            if (en.GetDefaultAudioEndpoint(eRender, 1, out var def) == 0 && def != null)
            {
                try { def.GetId(out defaultId); } finally { Marshal.ReleaseComObject(def); }
            }
            en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var col);
            try
            {
                col.GetCount(out uint n);
                for (uint i = 0; i < n; i++)
                {
                    col.Item(i, out var d);
                    try
                    {
                        d.GetId(out string id);
                        list.Add(new OutputDevice(id, FriendlyName(d) ?? "Audio device", id == defaultId));
                    }
                    finally { Marshal.ReleaseComObject(d); }
                }
            }
            finally { Marshal.ReleaseComObject(col); }
        }
        catch (Exception ex) { Log.Warn($"Mixer: listing output devices failed: {ex.Message}"); }
        finally { if (en != null) Marshal.ReleaseComObject(en); }
        return list;
    }

    /// <summary>Makes the device Windows' default output for every role. False (logged) if Windows refused.</summary>
    public static bool SetDefault(string deviceId)
    {
        object? policy = null;
        try
        {
            policy = Activator.CreateInstance(Type.GetTypeFromCLSID(PolicyConfigClsid)!)!;
            var pc = (IPolicyConfig)policy;
            for (int role = 0; role < 3; role++) // console, multimedia, communications
            {
                int hr = pc.SetDefaultEndpoint(deviceId, role);
                if (hr < 0) { Log.Warn($"Mixer: switching output failed (0x{hr:X8})"); return false; }
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Mixer: switching output is not available on this Windows: {ex.Message}");
            return false;
        }
        finally { if (policy != null) Marshal.ReleaseComObject(policy); }
    }

    private static IMMDeviceEnumerator NewEnumerator() => (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid)!)!;

    private static string? FriendlyName(IMMDevice d)
    {
        d.OpenPropertyStore(STGM_READ, out var store);
        try
        {
            var key = new PropertyKey { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 }; // PKEY_Device_FriendlyName
            var pv = new PropVariant();
            if (store.GetValue(ref key, out pv) != 0) return null;
            try { return pv.Vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.Pointer) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    // ---- Core Audio COM ----------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Fmtid; public int Pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public IntPtr Pointer; }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control); // IAudioSessionManager
        void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(out int state); // IAudioSessionControl
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        void GetGroupingParam(out Guid param);
        void SetGroupingParam(ref Guid param, ref Guid context);
        void RegisterAudioSessionNotification(IntPtr events);
        void UnregisterAudioSessionNotification(IntPtr events);
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id); // IAudioSessionControl2
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Undocumented (Windows 7 and later); only SetDefaultEndpoint is called, the rest keep the vtable order.</summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }
}
