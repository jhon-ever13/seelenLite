using System.Runtime.InteropServices;
using System.Threading;

namespace SeelenLite.Native;

/// <summary>
/// Zero-dependency native Windows Core Audio COM interop with cached endpoints,
/// event-driven volume/mute notifications via IAudioEndpointVolumeCallback,
/// and automatic invalidation via IMMNotificationClient on default device changes.
/// </summary>
public static class CoreAudio
{
    private const int CLSCTX_ALL = 23;
    private const int STGM_READ = 0;
    private const ushort VT_LPWSTR = 31;
    private const long MissingDeviceRetryMs = 5000;

    // Packed speaker cache: bits 0..7 = volume (0..100), bit 8 = muted, bit 9 = valid
    private const int StateMutedBit = 1 << 8;
    private const int StateValidBit = 1 << 9;

    private static readonly Guid PkeyFriendlyNameFmtId = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private static readonly PROPERTYKEY PkeyDeviceFriendlyName = new()
    {
        fmtid = PkeyFriendlyNameFmtId,
        pid = 14
    };

    /// <summary>
    /// Raised asynchronously on a ThreadPool thread (coalesced) whenever speaker volume,
    /// speaker mute state, or the default speaker endpoint changes.
    /// Subscribers that touch WPF UI must marshal via Dispatcher.BeginInvoke and unsubscribe on close.
    /// </summary>
    public static event Action? SpeakerStateChanged;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct AUDIO_VOLUME_NOTIFICATION_DATA
    {
        public Guid guidEventContext;
        public int bMuted;
        public float fMasterVolume;
        public uint nChannels;
        public float afChannelVolumes;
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

    [Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig]
        int OnNotify(IntPtr pNotify);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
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
            InvalidateRenderCache();
            _captureDirty = true;
            RaiseSpeakerStateChanged();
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
            InvalidateRenderCache();
            _captureDirty = true;
            RaiseSpeakerStateChanged();
            return 0;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (flow == EDataFlow.eRender || flow == EDataFlow.eAll)
            {
                InvalidateRenderCache();
                if (role == ERole.eMultimedia || role == ERole.eConsole)
                    RaiseSpeakerStateChanged();
            }
            if (flow == EDataFlow.eCapture || flow == EDataFlow.eAll)
                _captureDirty = true;
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;
    }

    private sealed class VolumeNotificationCallback : IAudioEndpointVolumeCallback
    {
        public unsafe int OnNotify(IntPtr pNotify)
        {
            if (pNotify == IntPtr.Zero) return 0;
            try
            {
                var data = *(AUDIO_VOLUME_NOTIFICATION_DATA*)pNotify;
                int vol = (int)Math.Round(Math.Clamp(data.fMasterVolume, 0f, 1f) * 100f);
                bool muted = data.bMuted != 0;
                int next = PackSpeakerState(vol, muted);
                int prev = Interlocked.Exchange(ref _cachedSpeakerState, next);
                if (prev != next)
                    RaiseSpeakerStateChanged();
            }
            catch { }
            return 0;
        }
    }

    private static readonly object Sync = new();
    private static IMMDeviceEnumerator? _enumerator;
    private static NotificationClient? _notifyClient;
    private static bool _notifyRegistered;

    private static IAudioEndpointVolume? _renderEndpoint;
    private static VolumeNotificationCallback? _renderVolumeCallback;
    private static volatile bool _renderVolumeCallbackRegistered;

    private static IAudioEndpointVolume? _captureEndpoint;
    private static string _renderDeviceName = "Altavoces";
    private static string _captureDeviceName = "Micrófono";

    private static int _cachedSpeakerState;
    private static int _speakerEventQueued;
    private static volatile bool _renderDirty = true;
    private static volatile bool _captureDirty = true;
    private static long _lastRenderProbeTick;
    private static long _lastCaptureProbeTick;

    private static int PackSpeakerState(int volume, bool muted)
        => Math.Clamp(volume, 0, 100) | (muted ? StateMutedBit : 0) | StateValidBit;

    private static (int Volume, bool Muted) UnpackSpeakerState(int packed)
        => (packed & 0xFF, (packed & StateMutedBit) != 0);

    private static void InvalidateRenderCache()
    {
        _renderDirty = true;
        Volatile.Write(ref _cachedSpeakerState, 0);
    }

    private static void RaiseSpeakerStateChanged()
    {
        if (SpeakerStateChanged == null) return;
        if (Interlocked.Exchange(ref _speakerEventQueued, 1) != 0) return;

        ThreadPool.UnsafeQueueUserWorkItem(static _ =>
        {
            Volatile.Write(ref _speakerEventQueued, 0);
            try { SpeakerStateChanged?.Invoke(); }
            catch { }
        }, null);
    }

    public static void InvalidateCache()
    {
        InvalidateRenderCache();
        _captureDirty = true;
    }

    public static void Dispose()
    {
        lock (Sync)
        {
            ReleaseRenderEndpointLocked();
            ReleaseComSafe(ref _captureEndpoint);

            if (_enumerator != null)
            {
                try
                {
                    if (_notifyRegistered && _notifyClient != null)
                        _enumerator.UnregisterEndpointNotificationCallback(_notifyClient);
                }
                catch { }

                ReleaseComSafe(ref _enumerator);
            }

            _notifyRegistered = false;
            _renderDirty = true;
            _captureDirty = true;
        }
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
    {
        // Zero-COM, zero-lock atomic memory read once IAudioEndpointVolumeCallback is active
        if (!_renderDirty && _renderVolumeCallbackRegistered)
        {
            int packed = Volatile.Read(ref _cachedSpeakerState);
            if ((packed & StateValidBit) != 0)
                return UnpackSpeakerState(packed);
        }

        return RefreshSpeakerStateSlow();
    }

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

    private static (int Volume, bool Muted) RefreshSpeakerStateSlow()
    {
        lock (Sync)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var ep = EnsureEndpointLocked(EDataFlow.eRender);
                if (ep == null) return (50, false);

                // EnsureEndpointLocked seeds _cachedSpeakerState immediately upon activation
                if (!_renderDirty && _renderVolumeCallbackRegistered)
                {
                    int packed = Volatile.Read(ref _cachedSpeakerState);
                    if ((packed & StateValidBit) != 0)
                        return UnpackSpeakerState(packed);
                }

                try
                {
                    int hr1 = ep.GetMasterVolumeLevelScalar(out float level);
                    int hr2 = ep.GetMute(out bool muted);
                    if (hr1 == 0 && hr2 == 0)
                    {
                        int vol = (int)Math.Round(Math.Clamp(level, 0f, 1f) * 100f);
                        Volatile.Write(ref _cachedSpeakerState, PackSpeakerState(vol, muted));
                        return (vol, muted);
                    }
                }
                catch { }

                ResetEndpointLocked(EDataFlow.eRender, resetEnumerator: attempt == 0, applyCooldown: attempt > 0);
            }

            return (50, false);
        }
    }

    private static (int Volume, bool Muted) GetEndpointState(EDataFlow flow)
    {
        if (flow == EDataFlow.eRender)
            return GetSpeakerState();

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
        bool notifySpeakerChanged = false;
        lock (Sync)
        {
            int clampedPercent = Math.Clamp(percent, 0, 100);
            float clamped = clampedPercent / 100f;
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
                        bool muted = false;
                        if (clampedPercent > 0)
                        {
                            ep.SetMute(false, ref ctx);
                        }
                        else if (flow == EDataFlow.eRender)
                        {
                            int prev = Volatile.Read(ref _cachedSpeakerState);
                            muted = (prev & StateValidBit) != 0
                                ? (prev & StateMutedBit) != 0
                                : (ep.GetMute(out bool m) == 0 && m);
                        }

                        if (flow == EDataFlow.eRender)
                        {
                            int next = PackSpeakerState(clampedPercent, muted);
                            notifySpeakerChanged = Interlocked.Exchange(ref _cachedSpeakerState, next) != next;
                        }
                        break;
                    }
                }
                catch { }

                ResetEndpointLocked(flow, resetEnumerator: attempt == 0, applyCooldown: attempt > 0);
            }
        }

        if (notifySpeakerChanged)
            RaiseSpeakerStateChanged();
    }

    private static void ToggleEndpointMute(EDataFlow flow)
    {
        bool notifySpeakerChanged = false;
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
                    bool newMuted = !muted;
                    int hr2 = hr1 == 0 ? ep.SetMute(newMuted, ref ctx) : hr1;
                    if (hr2 == 0)
                    {
                        if (flow == EDataFlow.eRender)
                        {
                            int prev = Volatile.Read(ref _cachedSpeakerState);
                            int vol;
                            if ((prev & StateValidBit) != 0)
                                vol = prev & 0xFF;
                            else if (ep.GetMasterVolumeLevelScalar(out float lvl) == 0)
                                vol = (int)Math.Round(Math.Clamp(lvl, 0f, 1f) * 100f);
                            else
                                vol = 50;

                            int next = PackSpeakerState(vol, newMuted);
                            notifySpeakerChanged = Interlocked.Exchange(ref _cachedSpeakerState, next) != next;
                        }
                        break;
                    }
                }
                catch { }

                ResetEndpointLocked(flow, resetEnumerator: attempt == 0, applyCooldown: attempt > 0);
            }
        }

        if (notifySpeakerChanged)
            RaiseSpeakerStateChanged();
    }

    private static IAudioEndpointVolume? EnsureEndpointLocked(EDataFlow flow)
    {
        bool isRender = flow == EDataFlow.eRender;
        ref long lastProbeTick = ref (isRender ? ref _lastRenderProbeTick : ref _lastCaptureProbeTick);
        bool dirty = isRender ? _renderDirty : _captureDirty;
        IAudioEndpointVolume? currentEp = isRender ? _renderEndpoint : _captureEndpoint;

        long now = Environment.TickCount64;

        // If IMMNotificationClient failed to register, refresh quietly every 10s as safety net
        if (!_notifyRegistered && currentEp != null && (now - lastProbeTick) > 10_000)
            dirty = true;

        if (!dirty)
        {
            if (currentEp != null) return currentEp;
            if ((now - lastProbeTick) < MissingDeviceRetryMs) return null;
        }

        if (isRender) _renderDirty = false;
        else _captureDirty = false;
        lastProbeTick = now;

        if (isRender)
            ReleaseRenderEndpointLocked();
        else
            ReleaseComSafe(ref _captureEndpoint);

        var enumerator = EnsureEnumeratorLocked();
        if (enumerator == null) return null;

        IMMDevice? device = null;
        object? activatedObj = null;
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
            hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out activatedObj);
            if (hr != 0 || activatedObj == null)
                return null;

            var ep = (IAudioEndpointVolume)activatedObj;
            activatedObj = null; // Ownership transferred to ep

            if (isRender)
            {
                _renderEndpoint = ep;
                _renderVolumeCallback ??= new VolumeNotificationCallback();
                _renderVolumeCallbackRegistered = ep.RegisterControlChangeNotify(_renderVolumeCallback) == 0;

                // Seed cached speaker state immediately so subsequent GetSpeakerState() calls are zero-COM reads
                int hr1 = ep.GetMasterVolumeLevelScalar(out float level);
                int hr2 = ep.GetMute(out bool muted);
                if (hr1 == 0 && hr2 == 0)
                {
                    int vol = (int)Math.Round(Math.Clamp(level, 0f, 1f) * 100f);
                    Volatile.Write(ref _cachedSpeakerState, PackSpeakerState(vol, muted));
                }
            }
            else
            {
                _captureEndpoint = ep;
            }

            return ep;
        }
        catch
        {
            if (isRender)
                ReleaseRenderEndpointLocked();
            else
                ReleaseComSafe(ref _captureEndpoint);
            return null;
        }
        finally
        {
            if (activatedObj != null)
                ReleaseComSafe(ref activatedObj);
            ReleaseComSafe(ref device);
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
            ReleaseComSafe(ref _enumerator);
            _notifyRegistered = false;
            return null;
        }
    }

    private static void ReleaseRenderEndpointLocked()
    {
        if (_renderEndpoint != null && _renderVolumeCallbackRegistered && _renderVolumeCallback != null)
        {
            try { _renderEndpoint.UnregisterControlChangeNotify(_renderVolumeCallback); }
            catch { }
        }

        _renderVolumeCallbackRegistered = false;
        Volatile.Write(ref _cachedSpeakerState, 0);
        ReleaseComSafe(ref _renderEndpoint);
    }

    private static void ResetEndpointLocked(EDataFlow flow, bool resetEnumerator, bool applyCooldown)
    {
        long cooldownTick = applyCooldown ? Environment.TickCount64 : 0;
        if (flow == EDataFlow.eRender)
        {
            ReleaseRenderEndpointLocked();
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
            // Release all child endpoints before tearing down the enumerator
            ReleaseRenderEndpointLocked();
            ReleaseComSafe(ref _captureEndpoint);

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
            ReleaseComSafe(ref store);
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
