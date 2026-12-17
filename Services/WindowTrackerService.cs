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
    private const int MaxMetaCacheEntries = 64;
    private const long PidCacheTtlMs = 10_000;

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private IntPtr _lastNonSelfHwnd = IntPtr.Zero;
    private IntPtr _cachedFgHwnd = IntPtr.Zero;
    private ImageSource? _cachedFgIcon;

    private readonly Dictionary<uint, (string ExePath, long Tick)> _pidPathCache = new();
    private readonly Dictionary<string, string> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);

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
        if (hwnd != IntPtr.Zero)
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != _ownPid)
            {
                _lastNonSelfHwnd = hwnd;
            }
        }

        IntPtr target = _lastNonSelfHwnd;
        if (target == IntPtr.Zero || !Win32.IsWindow(target) || !Win32.IsWindowVisible(target))
        {
            _cachedFgHwnd = IntPtr.Zero;
            _cachedFgIcon = null;
            return ("Escritorio", "Windows", IconHelper.GetIconFromPath(@"C:\Windows\explorer.exe"), IntPtr.Zero);
        }

        string className = Win32.GetWindowClassName(target);
        if (className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
            className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
        {
            _cachedFgHwnd = target;
            _cachedFgIcon = IconHelper.GetIconFromPath(@"C:\Windows\explorer.exe");
            return ("Explorador de Windows", "Escritorio", _cachedFgIcon, target);
        }

        string title = Win32.GetWindowTitle(target);
        string exePath = GetProcessPath(target);
        string appName = GetFriendlyAppName(exePath, title);

        ImageSource? icon;
        if (target == _cachedFgHwnd && _cachedFgIcon != null)
        {
            icon = _cachedFgIcon;
        }
        else
        {
            icon = IconHelper.GetIconFromHwnd(target, exePath);
            _cachedFgHwnd = target;
            _cachedFgIcon = icon;
        }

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
            if (!IsTaskbarWindow(hwnd)) return true;

            string title = Win32.GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string exePath = GetProcessPath(hwnd);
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

    public bool ShouldAutoHideDock(int screenHeightPx, int dockHeightPx)
    {
        bool overlap = false;
        int dockTopThreshold = screenHeightPx - dockHeightPx - 14;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!IsTaskbarWindow(hwnd)) return true;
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

    private bool IsTaskbarWindow(IntPtr hwnd)
    {
        if (!Win32.IsWindowVisible(hwnd)) return false;

        int exStyle = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
        if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0) return false;

        if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return false;

        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return false;

        if (Win32.IsWindowCloaked(hwnd)) return false;

        string cls = Win32.GetWindowClassName(hwnd);
        if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    private string GetProcessPath(IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return string.Empty;

        long now = Environment.TickCount64;
        if (_pidPathCache.TryGetValue(pid, out var cached) && (now - cached.Tick) < PidCacheTtlMs)
            return cached.ExePath;

        string path = Win32.GetProcessExecutablePath(pid);

        if (_pidPathCache.Count >= MaxMetaCacheEntries)
            _pidPathCache.Clear();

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
