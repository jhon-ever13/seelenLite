using System.Runtime.InteropServices;

namespace SeelenLite.Native;

/// <summary>
/// Zero-dependency native Windows Core Audio COM interop with cached endpoints
/// and automatic invalidation via IMMNotificationClient on default device changes.
/// </summary>
public static class CoreAudio
{
    private const int CLSCTX_ALL = 23;
    private const int STGM_READ = 0;
    private const ushort VT_LPWSTR = 31;
    private const long MissingDeviceRetryMs = 5000;

    private static readonly Guid PkeyFriendlyNameFmtId = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private static readonly PROPERTYKEY PkeyDeviceFriendlyName = new()
    {
        fmtid = PkeyFriendlyNameFmtId,
        pid = 14
    };

    private enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    private enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr ptr1;
        public IntPtr ptr2;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig]
        int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);

        [PreserveSig]
        int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

        [PreserveSig]
        int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

        [PreserveSig]
        int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);

        [PreserveSig]
        int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
    }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppDevice);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PROPERTYKEY pkey);

        [PreserveSig]
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

        [PreserveSig]
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);

        [PreserveSig]
        int Commit();
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

        [PreserveSig]
        int OpenPropertyStore(int stgmAccess, out IPropertyStore? ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);

        [PreserveSig]
        int GetState(out int pdwState);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out int pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    private sealed class NotificationClient : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, uint newState)
        {
            _renderDirty = true;
            _captureDirty = true;
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            _renderDirty = true;
            _captureDirty = true;
            return 0;
        }

        public int OnDeviceRemoved(string deviceId)
        {
            _renderDirty = true;
            _captureDirty = true;
            return 0;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (flow == EDataFlow.eRender || flow == EDataFlow.eAll)
                _renderDirty = true;
            if (flow == EDataFlow.eCapture || flow == EDataFlow.eAll)
                _captureDirty = true;
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;
    }

    private static readonly object Sync = new();
    private static IMMDeviceEnumerator? _enumerator;
    private static NotificationClient? _notifyClient;
    private static bool _notifyRegistered;

    private static IAudioEndpointVolume? _renderEndpoint;
    private static IAudioEndpointVolume? _captureEndpoint;
    private static string _renderDeviceName = "Altavoces";
    private static string _captureDeviceName = "Micrófono";

    private static volatile bool _renderDirty = true;
    private static volatile bool _captureDirty = true;
    private static long _lastRenderProbeTick;
    private static long _lastCaptureProbeTick;

    public static void InvalidateCache()
    {
        _renderDirty = true;
        _captureDirty = true;
    }

    public static string GetDefaultSpeakerName()
    {
        lock (Sync)
        {
            EnsureEndpointLocked(EDataFlow.eRender);
            return _renderDeviceName;
        }
    }

    public static string GetDefaultMicName()
    {
        lock (Sync)
        {
            EnsureEndpointLocked(EDataFlow.eCapture);
            return _captureDeviceName;
        }
    }

    public static (int Volume, bool Muted) GetSpeakerState()
        => GetEndpointState(EDataFlow.eRender);

    public static void SetSpeakerVolume(int percent)
        => SetEndpointVolume(EDataFlow.eRender, percent);

    public static void ToggleSpeakerMute()
        => ToggleEndpointMute(EDataFlow.eRender);

    public static (int Volume, bool Muted) GetMicState()
        => GetEndpointState(EDataFlow.eCapture);

    public static void SetMicVolume(int percent)
        => SetEndpointVolume(EDataFlow.eCapture, percent);

    public static void ToggleMicMute()
        => ToggleEndpointMute(EDataFlow.eCapture);

    private static (int Volume, bool Muted) GetEndpointState(EDataFlow flow)
    {
        lock (Sync)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var ep = EnsureEndpointLocked(flow);
                if (ep == null) return (50, false);

                try
                {
                    int hr1 = ep.GetMasterVolumeLevelScalar(out float level);
                    int hr2 = ep.GetMute(out bool muted);
                    if (hr1 == 0 && hr2 == 0)
                        return ((int)Math.Round(Math.Clamp(level, 0f, 1f) * 100f), muted);
                }
                catch { }

                ResetEndpointLocked(flow, resetEnumerator: attempt == 0, applyCooldown: attempt > 0);
            }

            return (50, false);
        }
    }

    private static void SetEndpointVolume(EDataFlow flow, int percent)
    {
        lock (Sync)
        {
            float clamped = Math.Clamp(percent, 0, 100) / 100f;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var ep = EnsureEndpointLocked(flow);
                if (ep == null) return;

                try
                {
                    Guid ctx = Guid.Empty;
                    int hr = ep.SetMasterVolumeLevelScalar(clamped, ref ctx);
                    if (hr == 0)
                    {
                        if (percent > 0)
                            ep.SetMute(false, ref ctx);
                        return;
                    }
                }
                catch { }

                ResetEndpointLocked(flow, resetEnumerator: attempt == 0, applyCooldown: attempt > 0);
            }
        }
    }

    private static void ToggleEndpointMute(EDataFlow flow)
    {
        lock (Sync)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var ep = EnsureEndpointLocked(flow);
                if (ep == null) return;

                try
                {
                    int hr1 = ep.GetMute(out bool muted);
                    Guid ctx = Guid.Empty;
                    int hr2 = hr1 == 0 ? ep.SetMute(!muted, ref ctx) : hr1;
                    if (hr2 == 0) return;
                }
                catch { }

                ResetEndpointLocked(flow, resetEnumerator: attempt == 0, applyCooldown: attempt > 0);
            }
        }
    }

    private static IAudioEndpointVolume? EnsureEndpointLocked(EDataFlow flow)
    {
        bool isRender = flow == EDataFlow.eRender;
        ref IAudioEndpointVolume? cachedEp = ref (isRender ? ref _renderEndpoint : ref _captureEndpoint);
        ref long lastProbeTick = ref (isRender ? ref _lastRenderProbeTick : ref _lastCaptureProbeTick);
        bool dirty = isRender ? _renderDirty : _captureDirty;

        long now = Environment.TickCount64;

        // If notification callback failed to register, refresh quietly every 10s as safety net
        if (!_notifyRegistered && cachedEp != null && (now - lastProbeTick) > 10_000)
            dirty = true;

        if (!dirty)
        {
            if (cachedEp != null) return cachedEp;
            if ((now - lastProbeTick) < MissingDeviceRetryMs) return null;
        }

        if (isRender) _renderDirty = false;
        else _captureDirty = false;
        lastProbeTick = now;

        ReleaseComSafe(ref cachedEp);

        var enumerator = EnsureEnumeratorLocked();
        if (enumerator == null) return null;

        IMMDevice? device = null;
        try
        {
            int hr = enumerator.GetDefaultAudioEndpoint(flow, ERole.eMultimedia, out device);
            if (hr != 0 || device == null)
            {
                if (isRender) _renderDeviceName = "Altavoces";
                else _captureDeviceName = "Micrófono";
                return null;
            }

            string friendly = ReadDeviceFriendlyName(device, isRender ? "Altavoces" : "Micrófono");
            if (isRender) _renderDeviceName = friendly;
            else _captureDeviceName = friendly;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object? obj);
            if (hr != 0 || obj == null) return null;

            cachedEp = (IAudioEndpointVolume)obj;
            return cachedEp;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (device != null)
            {
                try { Marshal.ReleaseComObject(device); } catch { }
            }
        }
    }

    private static IMMDeviceEnumerator? EnsureEnumeratorLocked()
    {
        if (_enumerator != null) return _enumerator;

        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _notifyClient ??= new NotificationClient();
            _notifyRegistered = _enumerator.RegisterEndpointNotificationCallback(_notifyClient) == 0;
            return _enumerator;
        }
        catch
        {
            _enumerator = null;
            _notifyRegistered = false;
            return null;
        }
    }

    private static void ResetEndpointLocked(EDataFlow flow, bool resetEnumerator, bool applyCooldown)
    {
        long cooldownTick = applyCooldown ? Environment.TickCount64 : 0;
        if (flow == EDataFlow.eRender)
        {
            ReleaseComSafe(ref _renderEndpoint);
            _renderDirty = !applyCooldown;
            _lastRenderProbeTick = cooldownTick;
        }
        else
        {
            ReleaseComSafe(ref _captureEndpoint);
            _captureDirty = !applyCooldown;
            _lastCaptureProbeTick = cooldownTick;
        }

        if (resetEnumerator && _enumerator != null)
        {
            try
            {
                if (_notifyRegistered && _notifyClient != null)
                    _enumerator.UnregisterEndpointNotificationCallback(_notifyClient);
            }
            catch { }

            ReleaseComSafe(ref _enumerator);
            _notifyRegistered = false;
            _renderDirty = true;
            _captureDirty = true;
        }
    }

    private static string ReadDeviceFriendlyName(IMMDevice device, string fallback)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(STGM_READ, out store) != 0 || store == null)
                return fallback;

            var key = PkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out PROPVARIANT pv) != 0)
                return fallback;

            try
            {
                if (pv.vt == VT_LPWSTR && pv.ptr1 != IntPtr.Zero)
                {
                    string? name = Marshal.PtrToStringUni(pv.ptr1);
                    if (!string.IsNullOrWhiteSpace(name))
                        return name.Trim();
                }
            }
            finally
            {
                PropVariantClear(ref pv);
            }
        }
        catch { }
        finally
        {
            if (store != null)
            {
                try { Marshal.ReleaseComObject(store); } catch { }
            }
        }

        return fallback;
    }

    private static void ReleaseComSafe<T>(ref T? comObj) where T : class
    {
        if (comObj == null) return;
        try { Marshal.ReleaseComObject(comObj); } catch { }
        comObj = null;
    }
}
