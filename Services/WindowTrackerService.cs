using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using SeelenLite.Native;

namespace SeelenLite.Services;

public class WindowInfo
{
    public IntPtr Hwnd { get; set; }
    public string Title { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public ImageSource? Icon { get; set; }
    public bool IsActive { get; set; }
    public bool IsMinimized { get; set; }
    public bool IsMaximized { get; set; }
}

public class WindowTrackerService
{
    private const int MaxMetaCacheEntries = 48;
    private const long PidCacheTtlMs = 10_000;

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private IntPtr _lastNonSelfHwnd = IntPtr.Zero;
    private IntPtr _cachedFgHwnd = IntPtr.Zero;
    private uint _cachedFgPid;
    private string _cachedFgExePath = string.Empty;
    private string _cachedFgAppName = string.Empty;
    private string _cachedFgTitle = string.Empty;
    private ImageSource? _cachedFgIcon;

    private readonly Dictionary<uint, (string ExePath, long Tick)> _pidPathCache = new(16);
    private readonly Dictionary<string, string> _friendlyNameCache = new(16, StringComparer.OrdinalIgnoreCase);

    public IntPtr LastActiveHwnd => _lastNonSelfHwnd;

    public bool CloseWindow(IntPtr hwnd)
    {
        IntPtr target = hwnd != IntPtr.Zero ? hwnd : _lastNonSelfHwnd;
        return Win32.CloseWindow(target);
    }

    public bool MinimizeWindow(IntPtr hwnd)
    {
        IntPtr target = hwnd != IntPtr.Zero ? hwnd : _lastNonSelfHwnd;
        return Win32.MinimizeWindow(target);
    }

    public bool ToggleMaximizeWindow(IntPtr hwnd)
    {
        IntPtr target = hwnd != IntPtr.Zero ? hwnd : _lastNonSelfHwnd;
        return Win32.ToggleMaximizeWindow(target);
    }

    public (string AppName, string WindowTitle, ImageSource? Icon, IntPtr Hwnd) GetForegroundWindowInfo()
    {
        IntPtr hwnd = Win32.GetForegroundWindow();
        uint targetPid = 0;
        if (hwnd != IntPtr.Zero)
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != _ownPid)
            {
                _lastNonSelfHwnd = hwnd;
                targetPid = pid;
            }
        }

        IntPtr target = _lastNonSelfHwnd;
        if (target == IntPtr.Zero || !Win32.IsWindow(target) || !Win32.IsWindowVisible(target))
        {
            ClearForegroundCache();
            return ("Escritorio", "Windows", IconHelper.GetIconFromPath(@"C:\Windows\explorer.exe"), IntPtr.Zero);
        }

        if (Win32.IsDesktopWindowClass(target))
        {
            if (target != _cachedFgHwnd || _cachedFgIcon == null)
            {
                _cachedFgHwnd = target;
                _cachedFgPid = 0;
                _cachedFgExePath = string.Empty;
                _cachedFgAppName = "Explorador de Windows";
                _cachedFgTitle = "Escritorio";
                _cachedFgIcon = IconHelper.GetIconFromPath(@"C:\Windows\explorer.exe");
            }
            return ("Explorador de Windows", "Escritorio", _cachedFgIcon, target);
        }

        if (targetPid == 0)
            Win32.GetWindowThreadProcessId(target, out targetPid);

        // Zero-allocation steady-state fast path when same foreground window & PID
        if (target == _cachedFgHwnd && targetPid == _cachedFgPid && _cachedFgIcon != null)
        {
            string liveTitle = Win32.GetWindowTitleReuse(target, _cachedFgTitle);
            _cachedFgTitle = liveTitle;
            string displayTitle = string.IsNullOrWhiteSpace(liveTitle) ? _cachedFgAppName : liveTitle;
            return (_cachedFgAppName, displayTitle, _cachedFgIcon, target);
        }

        string title = Win32.GetWindowTitle(target);
        string exePath = GetProcessPathByPid(targetPid);
        string appName = GetFriendlyAppName(exePath, title);
        ImageSource? icon = IconHelper.GetIconFromHwnd(target, exePath);

        _cachedFgHwnd = target;
        _cachedFgPid = targetPid;
        _cachedFgExePath = exePath;
        _cachedFgAppName = appName;
        _cachedFgTitle = title;
        _cachedFgIcon = icon;

        if (string.IsNullOrWhiteSpace(title))
            title = appName;

        return (appName, title, icon, target);
    }

    public List<WindowInfo> GetOpenTaskbarWindows()
    {
        var list = new List<WindowInfo>();
        IntPtr fg = Win32.GetForegroundWindow();

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!IsTaskbarWindow(hwnd, out uint pid)) return true;

            string title = Win32.GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string exePath = GetProcessPathByPid(pid);
            string appName = GetFriendlyAppName(exePath, title);

            list.Add(new WindowInfo
            {
                Hwnd = hwnd,
                Title = title,
                AppName = appName,
                ExecutablePath = exePath,
                Icon = IconHelper.GetIconFromHwnd(hwnd, exePath),
                IsActive = hwnd == fg,
                IsMinimized = Win32.IsIconic(hwnd),
                IsMaximized = Win32.IsZoomed(hwnd)
            });

            return true;
        }, IntPtr.Zero);

        return list;
    }

    internal List<IntPtr> GetOpenTaskbarWindowHandles(bool excludeMinimized = false, int maxCount = int.MaxValue)
    {
        var handles = new List<IntPtr>(Math.Min(maxCount, 16));

        Win32.EnumWindows((hwnd, lParam) =>
        {
            if (!IsTaskbarWindow(hwnd, out _)) return true;
            if (excludeMinimized && Win32.IsIconic(hwnd)) return true;
            if (Win32.GetWindowTextLength(hwnd) <= 0) return true;

            handles.Add(hwnd);
            return handles.Count < maxCount;
        }, IntPtr.Zero);

        return handles;
    }

    public bool ShouldAutoHideDock(int screenHeightPx, int dockHeightPx)
    {
        bool overlap = false;
        int dockTopThreshold = screenHeightPx - dockHeightPx - 14;

        Win32.EnumWindows((hwnd, lParam) =>
        {
            if (!IsTaskbarWindow(hwnd, out _)) return true;
            if (Win32.IsIconic(hwnd)) return true;
            if (Win32.GetWindowTextLength(hwnd) <= 0) return true;

            if (Win32.IsZoomed(hwnd))
            {
                overlap = true;
                return false;
            }

            if (Win32.GetWindowRect(hwnd, out var rect))
            {
                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                if (rect.Bottom > dockTopThreshold && width > 200 && height > 100)
                {
                    overlap = true;
                    return false;
                }
            }

            return true;
        }, IntPtr.Zero);

        return overlap;
    }

    private void ClearForegroundCache()
    {
        _cachedFgHwnd = IntPtr.Zero;
        _cachedFgPid = 0;
        _cachedFgExePath = string.Empty;
        _cachedFgAppName = string.Empty;
        _cachedFgTitle = string.Empty;
        _cachedFgIcon = null;
    }

    private bool IsTaskbarWindow(IntPtr hwnd, out uint pid)
    {
        pid = 0;
        if (!Win32.IsWindowVisible(hwnd)) return false;

        int exStyle = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
        if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0) return false;

        if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return false;

        Win32.GetWindowThreadProcessId(hwnd, out pid);
        if (pid == _ownPid) return false;

        // Zero-alloc class check BEFORE DwmGetWindowAttribute IPC
        if (Win32.IsIgnoredShellClass(hwnd, includeCoreWindow: true))
            return false;

        if (Win32.IsWindowCloaked(hwnd)) return false;

        return true;
    }

    private unsafe string GetProcessPathByPid(uint pid)
    {
        if (pid == 0) return string.Empty;

        long now = Environment.TickCount64;
        if (_pidPathCache.TryGetValue(pid, out var cached) && (now - cached.Tick) < PidCacheTtlMs)
            return cached.ExePath;

        string path = Win32.GetProcessExecutablePath(pid);

        if (_pidPathCache.Count >= MaxMetaCacheEntries)
        {
            uint* expired = stackalloc uint[MaxMetaCacheEntries];
            int expiredCount = 0;
            foreach (var kv in _pidPathCache)
            {
                if ((now - kv.Value.Tick) >= PidCacheTtlMs && expiredCount < MaxMetaCacheEntries)
                    expired[expiredCount++] = kv.Key;
            }
            for (int i = 0; i < expiredCount; i++)
                _pidPathCache.Remove(expired[i]);

            if (_pidPathCache.Count >= MaxMetaCacheEntries)
                _pidPathCache.Clear();
        }

        _pidPathCache[pid] = (path, now);
        return path;
    }

    private string GetFriendlyAppName(string exePath, string title)
    {
        if (!string.IsNullOrEmpty(exePath))
        {
            if (_friendlyNameCache.TryGetValue(exePath, out var cachedName))
                return cachedName;

            string resolved = ResolveFriendlyAppName(exePath);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                if (_friendlyNameCache.Count >= MaxMetaCacheEntries)
                    _friendlyNameCache.Clear();
                _friendlyNameCache[exePath] = resolved;
                return resolved;
            }
        }

        return string.IsNullOrWhiteSpace(title) ? "Aplicación" : title;
    }

    private static string ResolveFriendlyAppName(string exePath)
    {
        try
        {
            if (File.Exists(exePath))
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                {
                    string desc = info.FileDescription.Trim();
                    if (desc.Equals("Windows Explorer", StringComparison.OrdinalIgnoreCase))
                        return "Explorador de Windows";
                    return desc;
                }
                if (!string.IsNullOrWhiteSpace(info.ProductName))
                    return info.ProductName.Trim();
                return Path.GetFileNameWithoutExtension(exePath);
            }
        }
        catch { }

        return string.Empty;
    }
}
