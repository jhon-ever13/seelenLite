using System.Collections.Concurrent;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SeelenLite.Native;

namespace SeelenLite.Services;

public class SystemStatusSnapshot
{
    public string KeyboardCode { get; set; } = "ESP";
    public bool IsConnected { get; set; }
    public bool IsWifi { get; set; }
    public int SpeakerVolume { get; set; }
    public bool SpeakerMuted { get; set; }
    public int MicVolume { get; set; }
    public bool MicMuted { get; set; }
    public bool HasBattery { get; set; }
    public bool IsCharging { get; set; }
    public int BatteryPercent { get; set; }
    public int BluetoothConnectedCount { get; set; }
    public string BluetoothPrimaryDevice { get; set; } = string.Empty;
    public int? BluetoothBatteryPercent { get; set; }
    public string BluetoothTooltip { get; set; } = "Bluetooth";
    public bool IsDarkMode { get; set; } = true;
    public bool IsRecycleBinFull { get; set; }
}

public sealed record KeyboardLayoutItem(
    IntPtr Hkl,
    string Code,
    string DisplayName,
    bool IsActive);

public sealed record BluetoothDeviceItem(
    string Name,
    bool Connected,
    bool Authenticated,
    bool Remembered,
    string Address = "",
    int? BatteryPercent = null);

public sealed record BluetoothSummary(
    int ConnectedCount,
    int TotalPairedCount,
    string PrimaryDeviceName,
    int? PrimaryBatteryPercent,
    string TooltipText);

public sealed record NetworkDetails(
    bool IsConnected,
    bool IsWifi,
    string AdapterName,
    long SpeedMbps,
    string IPv4Address,
    string Description);

public sealed record PowerPlanItem(
    Guid SchemeGuid,
    string Name,
    bool IsActive);

public sealed record PowerDetails(
    bool HasBattery,
    bool IsCharging,
    int Percent,
    int BatteryLifeRemainingMinutes,
    string ActivePlanName,
    List<PowerPlanItem> Plans);

public class SystemStatusService
{
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    private const uint WM_SETTINGCHANGE = 0x001A;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    private const long RecycleBinCacheTtlMs = 15_000;
    private const long BluetoothCacheTtlMs = 30_000;
    private const long BluetoothBleIdleScanTtlMs = 60_000;
    private const long DarkModeCacheTtlMs = 30_000;
    private const long NetworkFallbackRefreshMs = 60_000;
    private static readonly IntPtr InvalidHandleValue = new(-1);
    private const uint ERROR_SUCCESS = 0;
    private const uint ERROR_NO_MORE_ITEMS = 259;

    // Standard Windows Power Scheme GUIDs
    private static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid UltimatePerformanceGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    // Zero-alloc steady-state caches for keyboard language IDs -> 3-letter codes & display names
    private static readonly ConcurrentDictionary<int, string> LangCodeCache = new();
    private static readonly ConcurrentDictionary<int, string> LangDisplayNameCache = new();

    private static readonly object NetworkLock = new();
    private static NetworkDetails _cachedNetwork = new(false, false, string.Empty, 0, string.Empty, string.Empty);
    private static long _lastNetworkTick;
    private static volatile bool _networkDirty = true;
    private static volatile bool _networkEventsSubscribed;

    private static long _lastRecycleTick;
    private static bool _cachedRecycleBinFull;

    private static long _lastDarkModeTick;
    private static bool _cachedDarkMode = true;
    private static volatile bool _darkModeDirty = true;

    private static readonly object BluetoothLock = new();
    private static BluetoothSummary _cachedBluetoothSummary = new(0, 0, string.Empty, null, "Bluetooth");
    private static long _lastBluetoothTick;
    private static long _lastBleIdleScanTick;

    static SystemStatusService()
    {
        try
        {
            NetworkChange.NetworkAvailabilityChanged += (_, _) => _networkDirty = true;
            NetworkChange.NetworkAddressChanged += (_, _) => _networkDirty = true;
            _networkEventsSubscribed = true;
        }
        catch
        {
            _networkEventsSubscribed = false;
        }
    }

    public SystemStatusSnapshot GetSnapshot(IntPtr foregroundHwnd, bool includeExtras = false)
    {
        var snap = new SystemStatusSnapshot();

        // 1. Keyboard layout of active foreground window (O(1) ConcurrentDictionary cache, zero CultureInfo allocs)
        try
        {
            uint tid = foregroundHwnd != IntPtr.Zero
                ? Win32.GetWindowThreadProcessId(foregroundHwnd, out _)
                : 0;
            IntPtr hkl = Win32.GetKeyboardLayout(tid);
            if (hkl == IntPtr.Zero && tid != 0)
                hkl = Win32.GetKeyboardLayout(0);
            snap.KeyboardCode = GetKeyboardCodeFromHkl(hkl);
        }
        catch { snap.KeyboardCode = "ESP"; }

        // 2. Network (strictly event-driven via NetworkChange; zero GetAllNetworkInterfaces polling)
        var net = GetNetworkDetails(forceRefresh: false);
        snap.IsConnected = net.IsConnected;
        snap.IsWifi = net.IsWifi;

        // 3. Audio (zero-COM memory read via CoreAudio IAudioEndpointVolumeCallback cache)
        var (spkVol, spkMute) = CoreAudio.GetSpeakerState();
        snap.SpeakerVolume = spkVol;
        snap.SpeakerMuted = spkMute;

        // 4. Power / Battery (zero-alloc Win32 GetSystemPowerStatus)
        if (Win32.GetSystemPowerStatus(out var pwr))
        {
            snap.HasBattery = (pwr.BatteryFlag & 128) == 0 && pwr.BatteryFlag != 255;
            snap.IsCharging = pwr.ACLineStatus == 1 || (pwr.BatteryFlag & 8) != 0;
            snap.BatteryPercent = pwr.BatteryLifePercent <= 100 ? pwr.BatteryLifePercent : 100;
        }

        // 4b. Bluetooth connected device + battery (15s cached native SetupAPI/BluetoothAPIs read)
        var bt = GetBluetoothSummary(forceRefresh: false);
        snap.BluetoothConnectedCount = bt.ConnectedCount;
        snap.BluetoothPrimaryDevice = bt.PrimaryDeviceName;
        snap.BluetoothBatteryPercent = bt.PrimaryBatteryPercent;
        snap.BluetoothTooltip = bt.TooltipText;

        // 5. Optional extras (skip during idle TopBar ticks to avoid activating mic COM,
        //    opening Registry keys, or querying Recycle Bin while Dock is hidden)
        if (includeExtras)
        {
            var (micVol, micMute) = CoreAudio.GetMicState();
            snap.MicVolume = micVol;
            snap.MicMuted = micMute;
            snap.IsDarkMode = GetCachedDarkMode();
            snap.IsRecycleBinFull = IsRecycleBinFullCached();
        }
        else
        {
            snap.IsDarkMode = _cachedDarkMode;
            snap.IsRecycleBinFull = _cachedRecycleBinFull;
        }

        return snap;
    }

    public static bool IsRecycleBinFullCached()
    {
        long now = Environment.TickCount64;
        if (_lastRecycleTick != 0 && (now - _lastRecycleTick) < RecycleBinCacheTtlMs)
            return _cachedRecycleBinFull;

        _lastRecycleTick = now;
        try
        {
            var rb = new Win32.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Win32.SHQUERYRBINFO>() };
            if (Win32.SHQueryRecycleBin(null, ref rb) == 0)
                _cachedRecycleBinFull = rb.i64NumItems > 0;
        }
        catch { }

        return _cachedRecycleBinFull;
    }

    private static bool GetCachedDarkMode()
    {
        long now = Environment.TickCount64;
        if (!_darkModeDirty && _lastDarkModeTick != 0 && (now - _lastDarkModeTick) < DarkModeCacheTtlMs)
            return _cachedDarkMode;

        _cachedDarkMode = IsWindowsDarkMode();
        _lastDarkModeTick = now;
        _darkModeDirty = false;
        return _cachedDarkMode;
    }

    // --- Keyboard Layouts ---

    public void CycleKeyboardLayout()
    {
        // Trigger native Windows Win+Space switcher (most reliable across modern UWP & Win32 apps)
        Win32.SendWinKeyCombo(Win32.VK_SPACE);
    }

    public static List<KeyboardLayoutItem> GetInstalledKeyboardLayouts(IntPtr foregroundHwnd = default)
    {
        var result = new List<KeyboardLayoutItem>();
        try
        {
            int count = Win32.GetKeyboardLayoutList(0, null);
            if (count <= 0) return result;

            var hkls = new IntPtr[count];
            int actual = Win32.GetKeyboardLayoutList(count, hkls);
            if (actual <= 0) return result;

            IntPtr targetHwnd = foregroundHwnd != IntPtr.Zero ? foregroundHwnd : Win32.GetForegroundWindow();
            uint tid = targetHwnd != IntPtr.Zero ? Win32.GetWindowThreadProcessId(targetHwnd, out _) : 0;
            IntPtr activeHkl = Win32.GetKeyboardLayout(tid);
            if (activeHkl == IntPtr.Zero && tid != 0)
                activeHkl = Win32.GetKeyboardLayout(0);

            var seen = new HashSet<IntPtr>();
            bool anyActive = false;

            for (int i = 0; i < actual; i++)
            {
                IntPtr hkl = hkls[i];
                if (hkl == IntPtr.Zero || !seen.Add(hkl)) continue;

                string code = GetKeyboardCodeFromHkl(hkl);
                string displayName = GetKeyboardDisplayNameFromHkl(hkl);
                bool isActive = hkl == activeHkl;
                if (isActive) anyActive = true;

                result.Add(new KeyboardLayoutItem(hkl, code, displayName, isActive));
            }

            // Fallback match by primary language ID if exact HKL didn't match
            if (!anyActive && activeHkl != IntPtr.Zero && result.Count > 0)
            {
                int activeLang = (int)(activeHkl.ToInt64() & 0xFFFF);
                for (int i = 0; i < result.Count; i++)
                {
                    if (((int)(result[i].Hkl.ToInt64() & 0xFFFF)) == activeLang)
                    {
                        result[i] = result[i] with { IsActive = true };
                        break;
                    }
                }
            }
        }
        catch { }

        return result;
    }

    public static void SwitchKeyboardLayout(IntPtr targetHwnd, IntPtr hkl)
    {
        if (hkl == IntPtr.Zero) return;
        try
        {
            IntPtr hwnd = targetHwnd;
            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd))
                hwnd = Win32.GetForegroundWindow();

            if (hwnd != IntPtr.Zero && Win32.IsWindow(hwnd))
                Win32.PostMessage(hwnd, Win32.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);

            Win32.ActivateKeyboardLayout(hkl, Win32.KLF_SETFORPROCESS);
        }
        catch { }
    }

    private static string GetKeyboardCodeFromHkl(IntPtr hkl)
    {
        if (hkl == IntPtr.Zero) return "ESP";
        int langId = (int)(hkl.ToInt64() & 0xFFFF);
        if (langId == 0) return "ESP";

        if (LangCodeCache.TryGetValue(langId, out string? cached))
            return cached;

        string code = ResolveKeyboardCode(langId);
        if (LangCodeCache.Count < 64)
            LangCodeCache[langId] = code;
        return code;
    }

    private static string ResolveKeyboardCode(int langId)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(langId);
            return culture.ThreeLetterISOLanguageName.ToUpperInvariant() switch
            {
                "SPA" => "ESP",
                "ENG" => "ENG",
                "FRA" => "FRA",
                "POR" => "POR",
                "DEU" => "DEU",
                "ITA" => "ITA",
                "JPN" => "JPN",
                "KOR" => "KOR",
                "ZHO" => "ZHO",
                var other => other.Length >= 3 ? other[..3] : culture.TwoLetterISOLanguageName.ToUpperInvariant()
            };
        }
        catch
        {
            return "ESP";
        }
    }

    private static string GetKeyboardDisplayNameFromHkl(IntPtr hkl)
    {
        if (hkl == IntPtr.Zero) return "ESP";
        int langId = (int)(hkl.ToInt64() & 0xFFFF);
        if (langId == 0) return "ESP";

        if (LangDisplayNameCache.TryGetValue(langId, out string? cached))
            return cached;

        string displayName = ResolveKeyboardDisplayName(langId);
        if (LangDisplayNameCache.Count < 64)
            LangDisplayNameCache[langId] = displayName;
        return displayName;
    }

    private static string ResolveKeyboardDisplayName(int langId)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(langId);
            string name = culture.NativeName;
            if (string.IsNullOrWhiteSpace(name))
                name = culture.DisplayName;
            if (string.IsNullOrWhiteSpace(name))
                return ResolveKeyboardCode(langId);

            return char.ToUpper(name[0], culture) + name[1..];
        }
        catch
        {
            return ResolveKeyboardCode(langId);
        }
    }

    // --- Native Bluetooth Devices & Battery (BluetoothAPIs.dll + SetupAPI.dll) ---

    private readonly record struct PnpBluetoothBatteryInfo(int BatteryPercent, bool IsConnected, string FriendlyName, bool IsBle);

    public static BluetoothSummary GetBluetoothSummary(bool forceRefresh = false)
    {
        long now = Environment.TickCount64;
        if (!forceRefresh && _lastBluetoothTick != 0 && (now - _lastBluetoothTick) < BluetoothCacheTtlMs)
            return _cachedBluetoothSummary;

        lock (BluetoothLock)
        {
            now = Environment.TickCount64;
            if (!forceRefresh && _lastBluetoothTick != 0 && (now - _lastBluetoothTick) < BluetoothCacheTtlMs)
                return _cachedBluetoothSummary;

            if (!forceRefresh)
            {
                // Ultra-light background path: check connected Classic BT first without loading SetupAPI
                if (!HasAnyConnectedClassicBluetooth())
                {
                    if (_lastBleIdleScanTick != 0 && (now - _lastBleIdleScanTick) < BluetoothBleIdleScanTtlMs)
                    {
                        if (_cachedBluetoothSummary.ConnectedCount > 0)
                            _cachedBluetoothSummary = new BluetoothSummary(0, _cachedBluetoothSummary.TotalPairedCount, string.Empty, null, "Bluetooth (sin conectar)");
                        _lastBluetoothTick = now;
                        return _cachedBluetoothSummary;
                    }

                    _lastBleIdleScanTick = now;
                    var bleMap = new Dictionary<string, PnpBluetoothBatteryInfo>(StringComparer.OrdinalIgnoreCase);
                    QueryEnumeratorBatteries("BTHLE", isBle: true, bleMap);
                    QueryEnumeratorBatteries("BTHLEDEVICE", isBle: true, bleMap);

                    BluetoothDeviceItem? bleConnected = null;
                    int bleCount = 0;
                    foreach (var kvp in bleMap)
                    {
                        if (!kvp.Value.IsConnected) continue;
                        bleCount++;
                        var item = new BluetoothDeviceItem(
                            Name: string.IsNullOrWhiteSpace(kvp.Value.FriendlyName) ? "Dispositivo BLE" : CleanBluetoothPnpName(kvp.Value.FriendlyName),
                            Connected: true,
                            Authenticated: true,
                            Remembered: true,
                            Address: FormatCompactMacWithColons(kvp.Key),
                            BatteryPercent: kvp.Value.BatteryPercent);

                        if (bleConnected == null || item.BatteryPercent < bleConnected.BatteryPercent)
                            bleConnected = item;
                    }

                    _cachedBluetoothSummary = bleConnected != null
                        ? new BluetoothSummary(
                            bleCount,
                            Math.Max(bleCount, _cachedBluetoothSummary.TotalPairedCount),
                            bleConnected.Name,
                            bleConnected.BatteryPercent,
                            $"Bluetooth conectado:\n{bleConnected.Name}: {bleConnected.BatteryPercent}% batería")
                        : new BluetoothSummary(0, _cachedBluetoothSummary.TotalPairedCount, string.Empty, null, "Bluetooth (sin conectar)");

                    _lastBluetoothTick = now;
                    return _cachedBluetoothSummary;
                }
            }

            var devices = GetBluetoothDevicesInternal();
            _cachedBluetoothSummary = BuildBluetoothSummary(devices);
            _lastBluetoothTick = now;
            _lastBleIdleScanTick = now;
            return _cachedBluetoothSummary;
        }
    }

    private static bool HasAnyConnectedClassicBluetooth()
    {
        IntPtr hFind = IntPtr.Zero;
        try
        {
            var searchParams = new Win32.BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<Win32.BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = false,
                fReturnRemembered = false,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = IntPtr.Zero
            };
            var info = new Win32.BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<Win32.BLUETOOTH_DEVICE_INFO>()
            };
            hFind = Win32.BluetoothFindFirstDevice(ref searchParams, ref info);
            return hFind != IntPtr.Zero && info.fConnected;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (hFind != IntPtr.Zero)
            {
                try { Win32.BluetoothFindDeviceClose(hFind); } catch { }
            }
        }
    }

    public static List<BluetoothDeviceItem> GetBluetoothDevices()
    {
        var devices = GetBluetoothDevicesInternal();
        lock (BluetoothLock)
        {
            _cachedBluetoothSummary = BuildBluetoothSummary(devices);
            _lastBluetoothTick = Environment.TickCount64;
        }
        return devices;
    }

    private static List<BluetoothDeviceItem> GetBluetoothDevicesInternal()
    {
        var devices = new List<BluetoothDeviceItem>();
        var pnpBatteries = QueryBluetoothPnpBatteries();
        var seenNormalizedMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr hFind = IntPtr.Zero;

        try
        {
            var searchParams = new Win32.BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<Win32.BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false, // Never block UI with active radio inquiry scan
                cTimeoutMultiplier = 0,
                hRadio = IntPtr.Zero
            };

            uint infoSize = (uint)Marshal.SizeOf<Win32.BLUETOOTH_DEVICE_INFO>();
            var info = new Win32.BLUETOOTH_DEVICE_INFO { dwSize = infoSize };

            hFind = Win32.BluetoothFindFirstDevice(ref searchParams, ref info);
            if (hFind != IntPtr.Zero)
            {
                var seenAddresses = new HashSet<ulong>();
                do
                {
                    if (seenAddresses.Add(info.Address))
                    {
                        string addr = FormatBluetoothAddress(info.Address);
                        string compactMac = FormatBluetoothAddressCompact(info.Address);
                        seenNormalizedMacs.Add(compactMac);

                        string name = string.IsNullOrWhiteSpace(info.szName)
                            ? $"Dispositivo ({addr})"
                            : info.szName.Trim();

                        int? battery = null;
                        bool connected = info.fConnected;

                        if (pnpBatteries.TryGetValue(compactMac, out var pnp))
                        {
                            battery = pnp.BatteryPercent;
                            if (pnp.IsConnected)
                                connected = true;
                        }

                        devices.Add(new BluetoothDeviceItem(
                            Name: name,
                            Connected: connected,
                            Authenticated: info.fAuthenticated,
                            Remembered: info.fRemembered,
                            Address: addr,
                            BatteryPercent: battery));
                    }

                    info = new Win32.BLUETOOTH_DEVICE_INFO { dwSize = infoSize };
                }
                while (Win32.BluetoothFindNextDevice(hFind, ref info));
            }
        }
        catch
        {
            // No Bluetooth radio or BluetoothAPIs.dll unavailable
        }
        finally
        {
            if (hFind != IntPtr.Zero)
            {
                try { Win32.BluetoothFindDeviceClose(hFind); } catch { }
            }
        }

        // Also include pure BLE devices (e.g. BLE mice/keyboards/earbuds) exposing PnP battery
        foreach (var kvp in pnpBatteries)
        {
            if (!kvp.Value.IsBle || seenNormalizedMacs.Contains(kvp.Key))
                continue;

            string formattedAddr = FormatCompactMacWithColons(kvp.Key);
            string displayName = CleanBluetoothPnpName(kvp.Value.FriendlyName);
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = $"Dispositivo BLE ({formattedAddr})";

            devices.Add(new BluetoothDeviceItem(
                Name: displayName,
                Connected: kvp.Value.IsConnected,
                Authenticated: true,
                Remembered: true,
                Address: formattedAddr,
                BatteryPercent: kvp.Value.BatteryPercent));
        }

        devices.Sort((a, b) =>
        {
            int cmp = b.Connected.CompareTo(a.Connected);
            if (cmp != 0) return cmp;
            cmp = (b.BatteryPercent.HasValue ? 1 : 0).CompareTo(a.BatteryPercent.HasValue ? 1 : 0);
            if (cmp != 0) return cmp;
            cmp = b.Authenticated.CompareTo(a.Authenticated);
            if (cmp != 0) return cmp;
            return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });

        return devices;
    }

    private static BluetoothSummary BuildBluetoothSummary(List<BluetoothDeviceItem> devices)
    {
        int connectedCount = 0;
        BluetoothDeviceItem? primaryWithBattery = null;
        BluetoothDeviceItem? primaryConnected = null;
        var tipLines = new List<string>();

        for (int i = 0; i < devices.Count; i++)
        {
            var dev = devices[i];
            if (!dev.Connected) continue;

            connectedCount++;
            primaryConnected ??= dev;

            if (dev.BatteryPercent.HasValue)
            {
                // Prefer lowest-battery connected device if multiple report battery
                if (primaryWithBattery == null || dev.BatteryPercent.Value < primaryWithBattery.BatteryPercent!.Value)
                    primaryWithBattery = dev;

                tipLines.Add($"{dev.Name}: {dev.BatteryPercent.Value}% batería");
            }
            else
            {
                tipLines.Add($"{dev.Name} (Conectado)");
            }
        }

        if (connectedCount == 0)
        {
            string tip = devices.Count == 0
                ? "Bluetooth (sin dispositivos)"
                : (devices.Count == 1
                    ? "Bluetooth (1 emparejado, sin conectar)"
                    : $"Bluetooth ({devices.Count} emparejados, sin conectar)");
            return new BluetoothSummary(0, devices.Count, string.Empty, null, tip);
        }

        var featured = primaryWithBattery ?? primaryConnected!;
        string tooltip = "Bluetooth conectado:\n" + string.Join("\n", tipLines);

        return new BluetoothSummary(
            ConnectedCount: connectedCount,
            TotalPairedCount: devices.Count,
            PrimaryDeviceName: featured.Name,
            PrimaryBatteryPercent: featured.BatteryPercent,
            TooltipText: tooltip);
    }

    private static Dictionary<string, PnpBluetoothBatteryInfo> QueryBluetoothPnpBatteries()
    {
        var map = new Dictionary<string, PnpBluetoothBatteryInfo>(StringComparer.OrdinalIgnoreCase);

        QueryEnumeratorBatteries("BTHENUM", isBle: false, map);
        QueryEnumeratorBatteries("BTHLE", isBle: true, map);
        QueryEnumeratorBatteries("BTHLEDEVICE", isBle: true, map);

        return map;
    }

    private static unsafe void QueryEnumeratorBatteries(
        string enumerator,
        bool isBle,
        Dictionary<string, PnpBluetoothBatteryInfo> results)
    {
        IntPtr hDevInfo = IntPtr.Zero;
        try
        {
            hDevInfo = Win32.SetupDiGetClassDevs(
                IntPtr.Zero,
                enumerator,
                IntPtr.Zero,
                Win32.DIGCF_ALLCLASSES | Win32.DIGCF_PRESENT);

            if (hDevInfo == IntPtr.Zero || hDevInfo == InvalidHandleValue)
                return;

            var devInfo = new Win32.SP_DEVINFO_DATA
            {
                cbSize = (uint)Marshal.SizeOf<Win32.SP_DEVINFO_DATA>()
            };

            char* idBuf = stackalloc char[256];
            byte* propBuf = stackalloc byte[512];

            for (uint index = 0; Win32.SetupDiEnumDeviceInfo(hDevInfo, index, ref devInfo); index++)
            {
                var batKey = Win32.DEVPKEY_Bluetooth_Battery;
                if (!Win32.SetupDiGetDeviceProperty(
                        hDevInfo,
                        ref devInfo,
                        ref batKey,
                        out uint propType,
                        propBuf,
                        16,
                        out uint reqSize,
                        0))
                {
                    continue;
                }

                int battery = -1;
                if (propType == Win32.DEVPROP_TYPE_BYTE && reqSize >= 1)
                    battery = propBuf[0];
                else if (propType == Win32.DEVPROP_TYPE_UINT32 && reqSize >= 4)
                    battery = (int)(*(uint*)propBuf);

                if (battery < 0 || battery > 100)
                    continue;

                // Read MAC address: try DEVPKEY_Bluetooth_DeviceAddress first, then parse InstanceId
                string? compactMac = null;
                var addrKey = Win32.DEVPKEY_Bluetooth_DeviceAddress;
                if (Win32.SetupDiGetDeviceProperty(
                        hDevInfo,
                        ref devInfo,
                        ref addrKey,
                        out uint addrType,
                        propBuf,
                        128,
                        out uint addrSize,
                        0) && addrType == Win32.DEVPROP_TYPE_STRING && addrSize >= 24)
                {
                    int chars = (int)(addrSize / 2);
                    var rawAddr = new ReadOnlySpan<char>((char*)propBuf, chars).TrimEnd('\0');
                    compactMac = NormalizeMacFromSpan(rawAddr);
                }

                if (string.IsNullOrEmpty(compactMac) &&
                    Win32.SetupDiGetDeviceInstanceId(hDevInfo, ref devInfo, idBuf, 256, out uint idLen) &&
                    idLen > 0)
                {
                    int chars = (int)Math.Min(idLen, 256u);
                    var instanceSpan = new ReadOnlySpan<char>(idBuf, chars).TrimEnd('\0');
                    compactMac = ExtractMacFromInstanceId(instanceSpan);
                }

                if (string.IsNullOrEmpty(compactMac))
                    continue;

                // Read live PnP connection state (DEVPKEY_Device_IsConnected)
                bool isConnected = false;
                var connKey = Win32.DEVPKEY_Device_IsConnected;
                if (Win32.SetupDiGetDeviceProperty(
                        hDevInfo,
                        ref devInfo,
                        ref connKey,
                        out uint connType,
                        propBuf,
                        8,
                        out uint connSize,
                        0) && connType == Win32.DEVPROP_TYPE_BOOLEAN && connSize >= 1)
                {
                    isConnected = propBuf[0] != 0;
                }

                // Read friendly name only if useful (for BLE devices)
                string friendlyName = string.Empty;
                if (isBle)
                {
                    var nameKey = Win32.DEVPKEY_Device_FriendlyName;
                    if (Win32.SetupDiGetDeviceProperty(
                            hDevInfo,
                            ref devInfo,
                            ref nameKey,
                            out uint nameType,
                            propBuf,
                            512,
                            out uint nameSize,
                            0) && nameType == Win32.DEVPROP_TYPE_STRING && nameSize >= 2)
                    {
                        int chars = (int)Math.Min(nameSize / 2, 256u);
                        friendlyName = new string((char*)propBuf, 0, chars).TrimEnd('\0', ' ');
                    }
                }

                if (!results.TryGetValue(compactMac, out var existing) || (isConnected && !existing.IsConnected))
                {
                    results[compactMac] = new PnpBluetoothBatteryInfo(battery, isConnected, friendlyName, isBle);
                }
            }
        }
        catch { }
        finally
        {
            if (hDevInfo != IntPtr.Zero && hDevInfo != InvalidHandleValue)
                Win32.SetupDiDestroyDeviceInfoList(hDevInfo);
        }
    }

    private static string? NormalizeMacFromSpan(ReadOnlySpan<char> span)
    {
        Span<char> hex = stackalloc char[12];
        int count = 0;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (IsHexChar(c))
            {
                if (count < 12)
                    hex[count++] = char.ToUpperInvariant(c);
                else
                    return null;
            }
            else if (c != ':' && c != '-' && c != ' ')
            {
                return null;
            }
        }
        return count == 12 ? new string(hex) : null;
    }

    private static string? ExtractMacFromInstanceId(ReadOnlySpan<char> instanceId)
    {
        // 1. Check explicit "DEV_" token (e.g., BTHENUM\DEV_4142F54908AB\... or BTHLE\DEV_AABBCCDDEEFF\...)
        int devIdx = instanceId.IndexOf("DEV_".AsSpan(), StringComparison.OrdinalIgnoreCase);
        if (devIdx >= 0 && devIdx + 16 <= instanceId.Length)
        {
            var candidate = instanceId.Slice(devIdx + 4, 12);
            if (IsAllHex12(candidate))
                return candidate.ToString().ToUpperInvariant();
        }

        // 2. Inspect segment after last '\' (e.g., 7&1B605E42&0&41420A995349_C00000000)
        //    Avoids matching the 12-hex suffix of Bluetooth service GUIDs like {0000111E-0000-1000-8000-00805F9B34FB}
        int lastSlash = instanceId.LastIndexOf('\\');
        var tail = lastSlash >= 0 ? instanceId[(lastSlash + 1)..] : instanceId;

        int i = 0;
        while (i < tail.Length)
        {
            if (!IsHexChar(tail[i]))
            {
                i++;
                continue;
            }

            int start = i;
            while (i < tail.Length && IsHexChar(tail[i]))
                i++;

            int len = i - start;
            if (len == 12)
            {
                var mac = tail.Slice(start, 12);
                // Skip all-zero placeholders like 000000000000
                if (!mac.SequenceEqual("000000000000".AsSpan()))
                    return mac.ToString().ToUpperInvariant();
            }
        }

        return null;
    }

    private static bool IsAllHex12(ReadOnlySpan<char> span)
    {
        if (span.Length != 12) return false;
        for (int i = 0; i < 12; i++)
        {
            if (!IsHexChar(span[i])) return false;
        }
        return true;
    }

    private static bool IsHexChar(char c) =>
        (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');

    private static string CleanBluetoothPnpName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string clean = name.Trim();
        string[] suffixes = [" Hands-Free AG", " Hands-Free", " Battery Service", " Stereo"];
        foreach (var suffix in suffixes)
        {
            if (clean.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && clean.Length > suffix.Length)
                clean = clean[..^suffix.Length].Trim();
        }
        return clean;
    }

    private static string FormatBluetoothAddress(ulong address)
    {
        byte b5 = (byte)((address >> 40) & 0xFF);
        byte b4 = (byte)((address >> 32) & 0xFF);
        byte b3 = (byte)((address >> 24) & 0xFF);
        byte b2 = (byte)((address >> 16) & 0xFF);
        byte b1 = (byte)((address >> 8) & 0xFF);
        byte b0 = (byte)(address & 0xFF);
        return $"{b5:X2}:{b4:X2}:{b3:X2}:{b2:X2}:{b1:X2}:{b0:X2}";
    }

    private static string FormatBluetoothAddressCompact(ulong address)
    {
        byte b5 = (byte)((address >> 40) & 0xFF);
        byte b4 = (byte)((address >> 32) & 0xFF);
        byte b3 = (byte)((address >> 24) & 0xFF);
        byte b2 = (byte)((address >> 16) & 0xFF);
        byte b1 = (byte)((address >> 8) & 0xFF);
        byte b0 = (byte)(address & 0xFF);
        return $"{b5:X2}{b4:X2}{b3:X2}{b2:X2}{b1:X2}{b0:X2}";
    }

    private static string FormatCompactMacWithColons(string compactMac)
    {
        if (compactMac.Length != 12) return compactMac;
        return $"{compactMac[0..2]}:{compactMac[2..4]}:{compactMac[4..6]}:{compactMac[6..8]}:{compactMac[8..10]}:{compactMac[10..12]}";
    }

    // --- Network Details (Strictly Event-Driven via NetworkChange; on-demand via forceRefresh) ---

    public static NetworkDetails GetNetworkDetails(bool forceRefresh = true)
    {
        if (!forceRefresh && !_networkDirty && _lastNetworkTick != 0)
        {
            if (_networkEventsSubscribed || (Environment.TickCount64 - _lastNetworkTick) < NetworkFallbackRefreshMs)
                return _cachedNetwork;
        }

        lock (NetworkLock)
        {
            long now = Environment.TickCount64;
            if (!forceRefresh && !_networkDirty && _lastNetworkTick != 0 &&
                (_networkEventsSubscribed || (now - _lastNetworkTick) < NetworkFallbackRefreshMs))
                return _cachedNetwork;

            // Clear dirty flag BEFORE querying so any event firing mid-query is not lost
            _networkDirty = false;
            _cachedNetwork = QueryNetworkDetailsInternal();
            _lastNetworkTick = now;
            return _cachedNetwork;
        }
    }

    private static NetworkDetails QueryNetworkDetailsInternal()
    {
        try
        {
            NetworkInterface? best = null;
            string bestIp = string.Empty;
            int bestScore = -1;

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (nic.OperationalStatus != OperationalStatus.Up)
                        continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    var ipProps = nic.GetIPProperties();
                    string ipv4 = string.Empty;
                    foreach (var uni in ipProps.UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string addr = uni.Address.ToString();
                            if (!addr.StartsWith("169.254.", StringComparison.Ordinal))
                            {
                                ipv4 = addr;
                                break;
                            }
                            if (string.IsNullOrEmpty(ipv4))
                                ipv4 = addr;
                        }
                    }

                    bool hasGateway = false;
                    foreach (var g in ipProps.GatewayAddresses)
                    {
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !g.Address.Equals(System.Net.IPAddress.Any))
                        {
                            hasGateway = true;
                            break;
                        }
                    }

                    string desc = nic.Description ?? string.Empty;
                    bool isVirtual = desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase);

                    int score = 0;
                    if (hasGateway) score += 100;
                    if (!string.IsNullOrEmpty(ipv4) && !ipv4.StartsWith("169.254.", StringComparison.Ordinal)) score += 50;
                    if (!isVirtual) score += 25;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 10;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = nic;
                        bestIp = ipv4;
                    }
                }
                catch { }
            }

            if (best == null)
                return new NetworkDetails(false, false, "Sin conexión", 0, string.Empty, string.Empty);

            bool isWifi = best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            long speedMbps = best.Speed > 0 ? best.Speed / 1_000_000L : 0;

            return new NetworkDetails(
                IsConnected: true,
                IsWifi: isWifi,
                AdapterName: string.IsNullOrWhiteSpace(best.Name) ? (isWifi ? "Wi-Fi" : "Ethernet") : best.Name,
                SpeedMbps: speedMbps,
                IPv4Address: bestIp,
                Description: best.Description ?? string.Empty);
        }
        catch
        {
            return new NetworkDetails(false, false, "Sin conexión", 0, string.Empty, string.Empty);
        }
    }

    // --- Power Details & Power Plans (Win32 powrprof.dll + GetSystemPowerStatus) ---

    public static PowerDetails GetPowerDetails()
    {
        bool hasBattery = false;
        bool isCharging = false;
        int percent = 100;
        int remainingMinutes = -1;

        if (Win32.GetSystemPowerStatus(out var pwr))
        {
            hasBattery = (pwr.BatteryFlag & 128) == 0 && pwr.BatteryFlag != 255;
            isCharging = pwr.ACLineStatus == 1 || (pwr.BatteryFlag & 8) != 0;
            percent = pwr.BatteryLifePercent <= 100 ? pwr.BatteryLifePercent : 100;
            remainingMinutes = pwr.BatteryLifeTime >= 0 ? pwr.BatteryLifeTime / 60 : -1;
        }

        Guid activeGuid = GetActivePowerSchemeGuid();
        var plans = EnumeratePowerPlans(activeGuid);

        string? activePlanName = null;
        for (int i = 0; i < plans.Count; i++)
        {
            if (plans[i].IsActive)
            {
                activePlanName = plans[i].Name;
                break;
            }
        }
        activePlanName ??= GetFallbackPlanName(activeGuid);

        return new PowerDetails(
            HasBattery: hasBattery,
            IsCharging: isCharging,
            Percent: percent,
            BatteryLifeRemainingMinutes: remainingMinutes,
            ActivePlanName: activePlanName,
            Plans: plans);
    }

    public static bool SetPowerPlan(Guid schemeGuid)
    {
        if (schemeGuid == Guid.Empty) return false;
        try
        {
            Guid target = schemeGuid;
            return Win32.PowerSetActiveScheme(IntPtr.Zero, ref target) == ERROR_SUCCESS;
        }
        catch
        {
            return false;
        }
    }

    private static Guid GetActivePowerSchemeGuid()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (Win32.PowerGetActiveScheme(IntPtr.Zero, out ptr) == ERROR_SUCCESS && ptr != IntPtr.Zero)
                return Marshal.PtrToStructure<Guid>(ptr);
        }
        catch { }
        finally
        {
            if (ptr != IntPtr.Zero)
                Win32.LocalFree(ptr);
        }

        return BalancedGuid;
    }

    private static unsafe List<PowerPlanItem> EnumeratePowerPlans(Guid activeGuid)
    {
        var plans = new List<PowerPlanItem>();
        Guid schemeGuid = default;

        try
        {
            for (uint index = 0; index < 32; index++)
            {
                uint size = (uint)sizeof(Guid);
                uint status = Win32.PowerEnumerate(
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    Win32.ACCESS_SCHEME,
                    index,
                    (IntPtr)(&schemeGuid),
                    ref size);

                if (status == ERROR_NO_MORE_ITEMS) break;
                if (status != ERROR_SUCCESS) break;

                string name = ReadPowerPlanFriendlyName(schemeGuid);
                plans.Add(new PowerPlanItem(schemeGuid, name, schemeGuid == activeGuid));
            }
        }
        catch { }

        // Fallback to standard Windows power plans if enumeration returned nothing
        if (plans.Count == 0)
        {
            plans.Add(new PowerPlanItem(PowerSaverGuid, "Ahorro de energía", activeGuid == PowerSaverGuid));
            plans.Add(new PowerPlanItem(BalancedGuid, "Equilibrado", activeGuid == BalancedGuid || activeGuid == Guid.Empty));
            plans.Add(new PowerPlanItem(HighPerformanceGuid, "Alto rendimiento", activeGuid == HighPerformanceGuid));
        }

        return plans;
    }

    private static unsafe string ReadPowerPlanFriendlyName(Guid schemeGuid)
    {
        try
        {
            uint size = 0;
            Guid guid = schemeGuid;
            Win32.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
            if (size >= 2 && size <= 1024)
            {
                byte* stackBuf = stackalloc byte[(int)size];
                if (Win32.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, (IntPtr)stackBuf, ref size) == ERROR_SUCCESS && size >= 2)
                {
                    string? name = Marshal.PtrToStringUni((IntPtr)stackBuf, (int)(size / 2))?.Trim('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(name))
                        return name;
                }
            }
            else if (size > 1024 && size < 4096)
            {
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (Win32.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, buf, ref size) == ERROR_SUCCESS && size >= 2)
                    {
                        string? name = Marshal.PtrToStringUni(buf, (int)(size / 2))?.Trim('\0', ' ');
                        if (!string.IsNullOrWhiteSpace(name))
                            return name;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }
        catch { }

        return GetFallbackPlanName(schemeGuid);
    }

    private static string GetFallbackPlanName(Guid schemeGuid)
    {
        if (schemeGuid == PowerSaverGuid) return "Ahorro de energía";
        if (schemeGuid == BalancedGuid) return "Equilibrado";
        if (schemeGuid == HighPerformanceGuid) return "Alto rendimiento";
        if (schemeGuid == UltimatePerformanceGuid) return "Máximo rendimiento";
        return "Plan personalizado";
    }

    // --- Theme & Brightness (Preserved Backwards-Compatible APIs) ---

    public static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val == 0;
        }
        catch { }
        return true;
    }

    public static bool ToggleWindowsDarkMode()
    {
        bool currentlyDark = IsWindowsDarkMode();
        int newLightValue = currentlyDark ? 1 : 0; // 1 = Light, 0 = Dark
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", true);
            if (key != null)
            {
                key.SetValue("AppsUseLightTheme", newLightValue, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", newLightValue, RegistryValueKind.DWord);
                SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", 2, 200, out _);
            }
        }
        catch { }

        bool nowDark = !currentlyDark;
        _cachedDarkMode = nowDark;
        _lastDarkModeTick = Environment.TickCount64;
        _darkModeDirty = false;
        return nowDark;
    }

    public static (string MonitorName, int CurrentBrightness, bool Supported) GetMonitorBrightness(IntPtr hwnd)
    {
        try
        {
            IntPtr hMonitor = Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTOPRIMARY);
            uint count = 0;
            if (!Win32.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, ref count) || count == 0)
                return ("Pantalla principal", 70, false);

            var monitors = new Win32.PHYSICAL_MONITOR[count];
            if (!Win32.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return ("Pantalla principal", 70, false);

            try
            {
                string name = string.IsNullOrWhiteSpace(monitors[0].szPhysicalMonitorDescription)
                    ? "Pantalla principal"
                    : monitors[0].szPhysicalMonitorDescription.Trim();

                uint min = 0, cur = 70, max = 100;
                bool ok = Win32.GetMonitorBrightness(monitors[0].hPhysicalMonitor, ref min, ref cur, ref max);
                if (ok && max > min)
                {
                    int pct = (int)Math.Round((cur - min) * 100.0 / (max - min));
                    return (name, Math.Clamp(pct, 0, 100), true);
                }
                return (name, 70, false);
            }
            finally
            {
                Win32.DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch
        {
            return ("Pantalla principal", 70, false);
        }
    }

    public static void SetMonitorBrightness(IntPtr hwnd, int percent)
    {
        try
        {
            IntPtr hMonitor = Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTOPRIMARY);
            uint count = 0;
            if (!Win32.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, ref count) || count == 0)
                return;

            var monitors = new Win32.PHYSICAL_MONITOR[count];
            if (!Win32.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return;

            try
            {
                uint min = 0, cur = 0, max = 100;
                if (Win32.GetMonitorBrightness(monitors[0].hPhysicalMonitor, ref min, ref cur, ref max) && max > min)
                {
                    uint target = (uint)Math.Round(min + (Math.Clamp(percent, 0, 100) / 100.0) * (max - min));
                    Win32.SetMonitorBrightness(monitors[0].hPhysicalMonitor, target);
                }
            }
            finally
            {
                Win32.DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch { }
    }
}
