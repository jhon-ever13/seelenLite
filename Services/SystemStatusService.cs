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
    string Address = "");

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

    private const long CacheRefreshMs = 6000;
    private const uint ERROR_SUCCESS = 0;
    private const uint ERROR_NO_MORE_ITEMS = 259;

    // Standard Windows Power Scheme GUIDs
    private static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid UltimatePerformanceGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    private static readonly object NetworkLock = new();
    private static NetworkDetails _cachedNetwork = new(false, false, string.Empty, 0, string.Empty, string.Empty);
    private static long _lastNetworkTick;
    private static volatile bool _networkDirty = true;

    private static long _lastRecycleTick;
    private static bool _cachedRecycleBinFull;

    private static long _lastDarkModeTick;
    private static bool _cachedDarkMode = true;
    private static volatile bool _darkModeDirty = true;

    static SystemStatusService()
    {
        try
        {
            NetworkChange.NetworkAvailabilityChanged += (_, _) => _networkDirty = true;
            NetworkChange.NetworkAddressChanged += (_, _) => _networkDirty = true;
        }
        catch { }
    }

    public SystemStatusSnapshot GetSnapshot(IntPtr foregroundHwnd)
    {
        var snap = new SystemStatusSnapshot();

        // 1. Keyboard layout of active foreground window (zero CultureInfo allocations)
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

        // 2. Network (cached for 6s or refreshed on NetworkAvailabilityChanged)
        var net = GetNetworkDetails(forceRefresh: false);
        snap.IsConnected = net.IsConnected;
        snap.IsWifi = net.IsWifi;

        // 3. Audio (Speaker & Mic via cached CoreAudio COM endpoints)
        var (spkVol, spkMute) = CoreAudio.GetSpeakerState();
        snap.SpeakerVolume = spkVol;
        snap.SpeakerMuted = spkMute;

        var (micVol, micMute) = CoreAudio.GetMicState();
        snap.MicVolume = micVol;
        snap.MicMuted = micMute;

        // 4. Power / Battery (zero-overhead Win32 GetSystemPowerStatus)
        if (Win32.GetSystemPowerStatus(out var pwr))
        {
            snap.HasBattery = (pwr.BatteryFlag & 128) == 0 && pwr.BatteryFlag != 255;
            snap.IsCharging = pwr.ACLineStatus == 1 || (pwr.BatteryFlag & 8) != 0;
            snap.BatteryPercent = pwr.BatteryLifePercent <= 100 ? pwr.BatteryLifePercent : 100;
        }

        // 5. Dark Mode (cached 6s + invalidated on toggle)
        snap.IsDarkMode = GetCachedDarkMode();

        // 6. Recycle Bin (cached 6s)
        snap.IsRecycleBinFull = IsRecycleBinFullCached();

        return snap;
    }

    public static bool IsRecycleBinFullCached()
    {
        long now = Environment.TickCount64;
        if (_lastRecycleTick != 0 && (now - _lastRecycleTick) < CacheRefreshMs)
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
        if (!_darkModeDirty && _lastDarkModeTick != 0 && (now - _lastDarkModeTick) < CacheRefreshMs)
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
        try
        {
            int langId = (int)(hkl.ToInt64() & 0xFFFF);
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
        try
        {
            int langId = (int)(hkl.ToInt64() & 0xFFFF);
            var culture = CultureInfo.GetCultureInfo(langId);
            string name = culture.NativeName;
            if (string.IsNullOrWhiteSpace(name))
                name = culture.DisplayName;
            if (string.IsNullOrWhiteSpace(name))
                return GetKeyboardCodeFromHkl(hkl);

            return char.ToUpper(name[0], culture) + name[1..];
        }
        catch
        {
            return GetKeyboardCodeFromHkl(hkl);
        }
    }

    // --- Native Bluetooth Devices (BluetoothAPIs.dll) ---

    public static List<BluetoothDeviceItem> GetBluetoothDevices()
    {
        var devices = new List<BluetoothDeviceItem>();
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

            var info = new Win32.BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<Win32.BLUETOOTH_DEVICE_INFO>()
            };

            hFind = Win32.BluetoothFindFirstDevice(ref searchParams, ref info);
            if (hFind == IntPtr.Zero)
                return devices;

            var seenAddresses = new HashSet<ulong>();
            do
            {
                if (seenAddresses.Add(info.Address))
                {
                    string addr = FormatBluetoothAddress(info.Address);
                    string name = string.IsNullOrWhiteSpace(info.szName)
                        ? $"Dispositivo ({addr})"
                        : info.szName.Trim();

                    devices.Add(new BluetoothDeviceItem(
                        Name: name,
                        Connected: info.fConnected,
                        Authenticated: info.fAuthenticated,
                        Remembered: info.fRemembered,
                        Address: addr));
                }

                info = new Win32.BLUETOOTH_DEVICE_INFO
                {
                    dwSize = (uint)Marshal.SizeOf<Win32.BLUETOOTH_DEVICE_INFO>()
                };
            }
            while (Win32.BluetoothFindNextDevice(hFind, ref info));

            devices.Sort((a, b) =>
            {
                int cmp = b.Connected.CompareTo(a.Connected);
                if (cmp != 0) return cmp;
                cmp = b.Authenticated.CompareTo(a.Authenticated);
                if (cmp != 0) return cmp;
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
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

        return devices;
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

    // --- Network Details (Cached 6s + Event-Invalidated) ---

    public static NetworkDetails GetNetworkDetails(bool forceRefresh = true)
    {
        long now = Environment.TickCount64;
        if (!forceRefresh && !_networkDirty && _lastNetworkTick != 0 && (now - _lastNetworkTick) < CacheRefreshMs)
            return _cachedNetwork;

        lock (NetworkLock)
        {
            now = Environment.TickCount64;
            if (!forceRefresh && !_networkDirty && _lastNetworkTick != 0 && (now - _lastNetworkTick) < CacheRefreshMs)
                return _cachedNetwork;

            _cachedNetwork = QueryNetworkDetailsInternal();
            _lastNetworkTick = now;
            _networkDirty = false;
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

                    bool hasGateway = ipProps.GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(System.Net.IPAddress.Any));

                    bool isVirtual = nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                                     nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                                     nic.Description.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
                                     nic.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
                                     nic.Description.Contains("Loopback", StringComparison.OrdinalIgnoreCase);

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

        string activePlanName = plans.FirstOrDefault(p => p.IsActive)?.Name
            ?? GetFallbackPlanName(activeGuid);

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

    private static List<PowerPlanItem> EnumeratePowerPlans(Guid activeGuid)
    {
        var plans = new List<PowerPlanItem>();
        int guidSize = Marshal.SizeOf<Guid>();
        IntPtr guidBuf = Marshal.AllocHGlobal(guidSize);

        try
        {
            for (uint index = 0; index < 32; index++)
            {
                uint size = (uint)guidSize;
                uint status = Win32.PowerEnumerate(
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    Win32.ACCESS_SCHEME,
                    index,
                    guidBuf,
                    ref size);

                if (status == ERROR_NO_MORE_ITEMS) break;
                if (status != ERROR_SUCCESS) break;

                Guid schemeGuid = Marshal.PtrToStructure<Guid>(guidBuf);
                string name = ReadPowerPlanFriendlyName(schemeGuid);
                plans.Add(new PowerPlanItem(schemeGuid, name, schemeGuid == activeGuid));
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(guidBuf);
        }

        // Fallback to standard Windows power plans if enumeration returned nothing
        if (plans.Count == 0)
        {
            plans.Add(new PowerPlanItem(PowerSaverGuid, "Ahorro de energía", activeGuid == PowerSaverGuid));
            plans.Add(new PowerPlanItem(BalancedGuid, "Equilibrado", activeGuid == BalancedGuid || activeGuid == Guid.Empty));
            plans.Add(new PowerPlanItem(HighPerformanceGuid, "Alto rendimiento", activeGuid == HighPerformanceGuid));
        }

        return plans;
    }

    private static string ReadPowerPlanFriendlyName(Guid schemeGuid)
    {
        try
        {
            uint size = 0;
            Guid guid = schemeGuid;
            Win32.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
            if (size > 0 && size < 4096)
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
