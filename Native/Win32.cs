using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SeelenLite.Native;

public static class Win32
{
    // --- Window Styles & Extended Styles ---
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_TOPMOST = 0x00000008;

    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    public static void EnsureTopmost(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint SWP_NOZORDER = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const int SW_HIDE = 0;
    public const int SW_SHOWNORMAL = 1;
    public const int SW_SHOWMINIMIZED = 2;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_SHOW = 5;
    public const int SW_MINIMIZE = 6;
    public const int SW_RESTORE = 9;

    public const uint WM_CLOSE = 0x0010;
    public const uint WM_GETICON = 0x007F;
    public const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;
    public const int ICON_SMALL = 0;
    public const int ICON_BIG = 1;
    public const int ICON_SMALL2 = 2;
    public const int GCL_HICON = -14;
    public const int GCL_HICONSM = -34;

    public const uint GA_ROOTOWNER = 3;

    // --- System Metrics & Monitor Info (Zero-Alloc Screen Bounds) ---
    public const int SM_CXSCREEN = 0;
    public const int SM_CYSCREEN = 1;

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public static RECT GetPrimaryScreenRect() => new()
    {
        Left = 0,
        Top = 0,
        Right = GetSystemMetrics(SM_CXSCREEN),
        Bottom = GetSystemMetrics(SM_CYSCREEN)
    };

    public static MONITORINFO GetPrimaryMonitorInfo()
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        IntPtr hMon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        if (hMon != IntPtr.Zero)
            GetMonitorInfo(hMon, ref mi);
        return mi;
    }

    // --- DWM & Blur / Acrylic ---
    [DllImport("user32.dll")]
    internal static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    public const int DWMWA_CLOAKED = 14;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;

    public const int DWMWCP_DEFAULT = 0;
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;
    public const int DWMWCP_ROUNDSMALL = 3;
    public const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
    public const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    public const uint SPI_SETDESKWALLPAPER = 0x0014;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);

    public static void SetWindowCornerStyle(IntPtr hwnd, int cornerPref)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch { }
    }

    public static void SetWindowBorderColor(IntPtr hwnd, uint colorRef)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int val = unchecked((int)colorRef);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref val, sizeof(int));
        }
        catch { }
    }

    public static bool SetDesktopWallpaper(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return false;
        try
        {
            return SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, imagePath, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        catch { return false; }
    }

    public static void EnableDarkTitleBar(IntPtr hwnd)
    {
        try
        {
            int useDark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }
        catch { }
    }

    // --- Work Area (Full screen under TopBar, no empty bottom taskbar gap) ---
    public const uint SPI_SETWORKAREA = 0x002F;
    public const uint SPI_GETWORKAREA = 0x0030;
    public const uint SPIF_UPDATEINIFILE = 0x01;
    public const uint SPIF_SENDCHANGE = 0x02;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    public static RECT GetWorkArea()
    {
        var rect = new RECT();
        SystemParametersInfo(SPI_GETWORKAREA, 0, ref rect, 0);
        return rect;
    }

    public static void SetWorkArea(RECT rect)
    {
        try
        {
            SystemParametersInfo(SPI_SETWORKAREA, 0, ref rect, SPIF_SENDCHANGE);
        }
        catch { }
    }

    // --- WinEventHook (Event-driven foreground & window-state tracking, zero idle polling) ---
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    public const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    public const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    public const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
    public const int OBJID_WINDOW = 0;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    // --- Fast Zero-Alloc Screen Pixel Sampler (for Adaptive TopBar Fusion) ---
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    private const uint CLR_INVALID = 0xFFFFFFFF;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void SwitchToThisWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAltTab);

    /// <summary>
    /// Reliably restores (if minimized) and brings a target window to the foreground.
    /// </summary>
    public static void ActivateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        if (!SetForegroundWindow(hwnd))
            SwitchToThisWindow(hwnd, true);
    }

    /// <summary>
    /// Samples the dominant top-strip color of a maximized / full-width window right below the TopBar.
    /// Returns false when on Desktop or when the window is not maximized/full-width (keeping TopBar transparent).
    /// Zero heap allocations; releases screen DC immediately.
    /// </summary>
    public static unsafe bool TrySampleMaximizedWindowTopColor(
        IntPtr hwnd,
        int topBarBottomPx,
        out byte r,
        out byte g,
        out byte b)
    {
        r = g = b = 0;
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsDesktopWindowClass(hwnd))
            return false;

        RECT scr = GetPrimaryScreenRect();
        int scrW = scr.Right - scr.Left;
        int scrH = scr.Bottom - scr.Top;
        if (scrW <= 0 || scrH <= 0)
            return false;

        bool isMaximized = IsZoomed(hwnd);
        if (!isMaximized)
        {
            if (!GetWindowRect(hwnd, out RECT wr))
                return false;

            bool spansTop = wr.Top <= (scr.Top + topBarBottomPx + 8)
                         && (wr.Right - wr.Left) >= (scrW - 28)
                         && (wr.Bottom - wr.Top) >= 240;
            if (!spansTop)
                return false;
        }

        int sampleY = Math.Min(scr.Bottom - 2, scr.Top + topBarBottomPx + 5);
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
            return false;

        try
        {
            // Sample 5 horizontal points along the titlebar/tabstrip to reject any single text/icon hit
            int* xs = stackalloc int[5];
            xs[0] = scr.Left + (int)(scrW * 0.28);
            xs[1] = scr.Left + (int)(scrW * 0.42);
            xs[2] = scr.Left + (int)(scrW * 0.62);
            xs[3] = scr.Left + (int)(scrW * 0.74);
            xs[4] = scr.Left + (int)(scrW * 0.82);

            uint* samples = stackalloc uint[5];
            int valid = 0;
            for (int i = 0; i < 5; i++)
            {
                uint c = GetPixel(hdc, xs[i], sampleY);
                if (c != CLR_INVALID)
                    samples[valid++] = c;
            }

            if (valid == 0)
                return false;

            // Pick the largest color cluster (tolerance <= 18 Manhattan RGB distance)
            int bestIdx = 0;
            int bestVotes = -1;
            for (int i = 0; i < valid; i++)
            {
                int ri = (int)(samples[i] & 0xFF);
                int gi = (int)((samples[i] >> 8) & 0xFF);
                int bi = (int)((samples[i] >> 16) & 0xFF);
                int votes = 0;

                for (int j = 0; j < valid; j++)
                {
                    int rj = (int)(samples[j] & 0xFF);
                    int gj = (int)((samples[j] >> 8) & 0xFF);
                    int bj = (int)((samples[j] >> 16) & 0xFF);
                    if (Math.Abs(ri - rj) + Math.Abs(gi - gj) + Math.Abs(bi - bj) <= 18)
                        votes++;
                }

                if (votes > bestVotes)
                {
                    bestVotes = votes;
                    bestIdx = i;
                }
            }

            uint chosen = samples[bestIdx];
            r = (byte)(chosen & 0xFF);
            g = (byte)((chosen >> 8) & 0xFF);
            b = (byte)((chosen >> 16) & 0xFF);
            return true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    public delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    // --- Process Power Efficiency (Windows 11 EcoQoS + Ignore High-Res Timer) & Memory Trim ---
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll")]
    public static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    public static void EnableProcessEfficiencyMode()
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION
            };
            SetProcessInformation(
                GetCurrentProcess(),
                ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch { }
    }

    public static void TrimMemory()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    public static void TrimWorkingSetLightweight()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
            SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowCompositionAttributeData
    {
        public WindowCompositionAttribute Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    internal enum WindowCompositionAttribute
    {
        WCA_ACCENT_POLICY = 19
    }

    internal enum AccentState
    {
        ACCENT_DISABLED = 0,
        ACCENT_ENABLE_GRADIENT = 1,
        ACCENT_ENABLE_TRANSPARENTGRADIENT = 2,
        ACCENT_ENABLE_BLURBEHIND = 3,
        ACCENT_ENABLE_ACRYLICBLURBEHIND = 4,
        ACCENT_INVALID_STATE = 5
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    public static unsafe void EnableAcrylicBlur(IntPtr hwnd, uint abgrColor = 0x99161925)
    {
        try
        {
            var accent = new AccentPolicy
            {
                AccentState = AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = abgrColor
            };
            var data = new WindowCompositionAttributeData
            {
                Attribute = WindowCompositionAttribute.WCA_ACCENT_POLICY,
                SizeOfData = sizeof(AccentPolicy),
                Data = (IntPtr)(&accent)
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch { }
    }

    public static void SetRoundedCorners(IntPtr hwnd)
    {
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { }
    }

    // --- AppBar (Reserve top screen area) ---
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public int lParam;
    }

    public const uint ABM_NEW = 0x00000000;
    public const uint ABM_REMOVE = 0x00000001;
    public const uint ABM_QUERYPOS = 0x00000002;
    public const uint ABM_SETPOS = 0x00000003;
    public const uint ABM_GETSTATE = 0x00000004;
    public const uint ABM_SETSTATE = 0x0000000A;
    public const uint ABE_TOP = 1;
    public const int ABS_AUTOHIDE = 0x0000001;
    public const int ABS_ALWAYSONTOP = 0x0000002;

    [DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    public static int GetTaskbarState()
    {
        try
        {
            var abd = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = FindWindow("Shell_TrayWnd", null)
            };
            return (int)SHAppBarMessage(ABM_GETSTATE, ref abd);
        }
        catch { return 0; }
    }

    public static void SetTaskbarAutoHide(bool autoHide)
    {
        try
        {
            var abd = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = FindWindow("Shell_TrayWnd", null),
                lParam = autoHide ? ABS_AUTOHIDE : 0
            };
            SHAppBarMessage(ABM_SETSTATE, ref abd);
        }
        catch { }
    }

    // --- Window Management ---
    [DllImport("user32.dll")]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern unsafe int GetWindowTextUnsafe(IntPtr hWnd, char* lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern unsafe int GetClassNameUnsafe(IntPtr hWnd, char* lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetLastActivePopup(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    public const uint GW_OWNER = 4;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtr")]
    public static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    // --- Fast Process Path Lookup (replaces heavy Process.MainModule) ---
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern unsafe bool QueryFullProcessImageNameUnsafe(IntPtr hProcess, uint dwFlags, char* lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static unsafe string GetProcessExecutablePath(uint pid)
    {
        if (pid == 0) return string.Empty;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero || hProc == new IntPtr(-1)) return string.Empty;
        try
        {
            char* buffer = stackalloc char[512];
            uint size = 512;
            if (QueryFullProcessImageNameUnsafe(hProc, 0, buffer, ref size) && size > 0)
                return new string(buffer, 0, (int)size);
            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    // --- Active Window Actions (macOS traffic lights) ---
    public static bool IsActionableWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd))
            return false;

        return !IsIgnoredShellClass(hwnd, includeCoreWindow: false);
    }

    public static bool CloseWindow(IntPtr hwnd)
    {
        if (!IsActionableWindow(hwnd)) return false;
        return PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool MinimizeWindow(IntPtr hwnd)
    {
        if (!IsActionableWindow(hwnd)) return false;
        return ShowWindow(hwnd, SW_MINIMIZE);
    }

    public static bool ToggleMaximizeWindow(IntPtr hwnd)
    {
        if (!IsActionableWindow(hwnd)) return false;
        int cmd = IsZoomed(hwnd) ? SW_RESTORE : SW_SHOWMAXIMIZED;
        bool ok = ShowWindow(hwnd, cmd);
        SetForegroundWindow(hwnd);
        return ok;
    }

    // --- Keyboard Layout ---
    public const uint KLF_ACTIVATE = 0x00000001;
    public const uint KLF_SETFORPROCESS = 0x00000100;

    [DllImport("user32.dll")]
    public static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    public static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);

    [DllImport("user32.dll")]
    public static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint flags);

    // --- SendInput for Windows Shortcuts (Win+N, Win+A, Win+Space, etc.) ---
    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public const byte VK_LWIN = 0x5B;
    public const byte VK_LCONTROL = 0xA2;
    public const byte VK_SPACE = 0x20;
    public const byte VK_D = 0x44;
    public const byte VK_N = 0x4E;
    public const byte VK_A = 0x41;
    public const byte VK_TAB = 0x09;
    public const byte VK_LEFT = 0x25;
    public const byte VK_RIGHT = 0x27;
    public const byte VK_F4 = 0x73;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    public static void SendWinKeyCombo(byte key)
    {
        keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    public static void SendCtrlWinKeyCombo(byte key)
    {
        keybd_event(VK_LCONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_LCONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    public static void SendWinKeyOnly()
    {
        keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    // --- Taskbar Visibility ---
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x00000002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpString);

    public static bool IsShellReady()
    {
        return FindWindow("Shell_TrayWnd", null) != IntPtr.Zero;
    }

    private static void ApplyTaskbarWindowVisibility(IntPtr hwnd, bool visible)
    {
        if (hwnd == IntPtr.Zero) return;

        if (!visible)
        {
            // Make completely transparent + disabled + hidden so Windows 11 ABS_AUTOHIDE
            // hover can NEVER show or flicker the native taskbar underneath our macOS Dock.
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_LAYERED) == 0)
                SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED);
            SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA);
            EnableWindow(hwnd, false);
            ShowWindow(hwnd, SW_HIDE);
        }
        else
        {
            SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            EnableWindow(hwnd, true);
            ShowWindow(hwnd, SW_SHOW);
        }
    }

    public static void SetWindowsTaskbarVisible(bool visible)
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero)
            ApplyTaskbarWindowVisibility(tray, visible);

        IntPtr secondary = IntPtr.Zero;
        while ((secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            ApplyTaskbarWindowVisibility(secondary, visible);
        }
    }

    public static void SuppressWindowsTaskbarIfVisible()
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero && IsWindowVisible(tray))
            ApplyTaskbarWindowVisibility(tray, false);
    }

    /// <summary>
    /// Hides ONLY native Windows bottom-right toast banner popups (ShellExperienceHost / ShellHost
    /// "Nueva notificación" / "New notification" CoreWindow) so notifications appear solely in
    /// SeelenLite's top-right notification area without ever touching Notification Center (Win+N) or Start.
    /// </summary>
    public static bool SuppressBottomRightWindowsToast()
    {
        bool suppressed = false;
        RECT scr = GetPrimaryScreenRect();
        int scrRight = scr.Right;
        int scrBottom = scr.Bottom;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            // Fast class check before process/title inspection
            if (!IsClassNameEqual(hwnd, "Windows.UI.Core.CoreWindow"))
                return true;

            if (!GetWindowRect(hwnd, out RECT r))
                return true;

            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;

            // Strictly match toast banner dimensions in the bottom-right corner (never full-height Action Center)
            if (w < 240 || w > 560 || h < 50 || h > 560)
                return true;
            if (r.Right < scrRight - 100 || r.Bottom < scrBottom - 220)
                return true;

            string title = GetWindowTitle(hwnd);
            if (string.IsNullOrEmpty(title))
                return true;

            // Exclude Action Center / Quick Settings / Start explicitly
            if (title.Contains("centro", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("center", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("rápida", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("quick", StringComparison.OrdinalIgnoreCase))
                return true;

            if (!title.Contains("notific", StringComparison.OrdinalIgnoreCase))
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            string exe = GetProcessExecutablePath(pid);
            if (!exe.EndsWith("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) &&
                !exe.EndsWith("ShellHost.exe", StringComparison.OrdinalIgnoreCase))
                return true;

            ShowWindow(hwnd, SW_HIDE);
            suppressed = true;
            return true;
        }, IntPtr.Zero);

        return suppressed;
    }

    private static unsafe bool IsClassNameEqual(IntPtr hwnd, string expected)
    {
        char* buffer = stackalloc char[128];
        int copied = GetClassNameUnsafe(hwnd, buffer, 128);
        return copied == expected.Length && new ReadOnlySpan<char>(buffer, copied).Equals(expected.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    // --- Monitor Brightness (DDC/CI via dxva2.dll) ---
    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, ref uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetMonitorBrightness(IntPtr hMonitor, ref uint pdwMinimumBrightness, ref uint pdwCurrentBrightness, ref uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    // --- Power / Battery / Power Schemes ---
    [DllImport("user32.dll")]
    public static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    public const uint ACCESS_SCHEME = 16;

    [DllImport("powrprof.dll")]
    public static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    public static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("powrprof.dll")]
    public static extern uint PowerEnumerate(
        IntPtr RootPowerKey,
        IntPtr SchemeGuid,
        IntPtr SubGroupOfPowerSettingsGuid,
        uint AccessFlags,
        uint Index,
        IntPtr Buffer,
        ref uint BufferSize);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    public static extern uint PowerReadFriendlyName(
        IntPtr RootPowerKey,
        ref Guid SchemeGuid,
        IntPtr SubGroupOfPowerSettingsGuid,
        IntPtr PowerSettingGuid,
        IntPtr Buffer,
        ref uint BufferSize);

    [DllImport("kernel32.dll")]
    public static extern IntPtr LocalFree(IntPtr hMem);

    // --- Native Bluetooth (BluetoothAPIs.dll) ---
    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEMTIME
    {
        public ushort wYear;
        public ushort wMonth;
        public ushort wDayOfWeek;
        public ushort wDay;
        public ushort wHour;
        public ushort wMinute;
        public ushort wSecond;
        public ushort wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    public static extern IntPtr BluetoothFindFirstDevice(
        ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp,
        ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BluetoothFindNextDevice(
        IntPtr hFind,
        ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    // --- SetupAPI (Native PnP property reader for Bluetooth Battery & BLE status) ---
    public const uint DIGCF_PRESENT = 0x00000002;
    public const uint DIGCF_ALLCLASSES = 0x00000004;
    public const uint DEVPROP_TYPE_BYTE = 0x00000003;
    public const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    public const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    public const uint DEVPROP_TYPE_STRING = 0x00000012;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    // DEVPKEY_Bluetooth_Battery = {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2
    public static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2
    };

    // DEVPKEY_Bluetooth_DeviceAddress = {2BD67D8B-8BEB-48D5-87E0-6CDA3428040A}, 1
    public static readonly DEVPROPKEY DEVPKEY_Bluetooth_DeviceAddress = new()
    {
        fmtid = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"),
        pid = 1
    };

    // DEVPKEY_Device_IsConnected = {83DA6326-97A6-4088-9453-A1923F573B29}, 15
    public static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new()
    {
        fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"),
        pid = 15
    };

    // DEVPKEY_Device_FriendlyName = {A45C254E-DF1C-4EFD-8020-67D146A850E0}, 14
    public static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevs(
        IntPtr ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet,
        uint MemberIndex,
        ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool SetupDiGetDeviceInstanceId(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        char* DeviceInstanceId,
        uint DeviceInstanceIdSize,
        out uint RequiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool SetupDiGetDeviceProperty(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte* PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    // --- Shell Execute / Recycle Bin ---
    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    public const uint SHGFI_ICON = 0x100;
    public const uint SHGFI_LARGEICON = 0x0;
    public const uint SHGFI_USEFILEATTRIBUTES = 0x10;

    public static bool IsWindowCloaked(IntPtr hwnd)
    {
        int cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0)
            return cloaked != 0;
        return false;
    }

    public static unsafe string GetWindowTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        char* buffer = stackalloc char[256];
        int copied = GetWindowTextUnsafe(hwnd, buffer, 256);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    internal static unsafe string GetWindowTitleReuse(IntPtr hwnd, string? previous)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        char* buffer = stackalloc char[256];
        int copied = GetWindowTextUnsafe(hwnd, buffer, 256);
        if (copied <= 0) return string.Empty;
        ReadOnlySpan<char> span = new(buffer, copied);
        if (previous != null && span.SequenceEqual(previous.AsSpan()))
            return previous;
        return new string(span);
    }

    public static unsafe string GetWindowClassName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        char* buffer = stackalloc char[256];
        int copied = GetClassNameUnsafe(hwnd, buffer, 256);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    internal static unsafe bool IsDesktopWindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        char* buffer = stackalloc char[64];
        int copied = GetClassNameUnsafe(hwnd, buffer, 64);
        if (copied <= 0) return false;
        ReadOnlySpan<char> cls = new(buffer, copied);
        return cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
               cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase);
    }

    internal static unsafe bool IsIgnoredShellClass(IntPtr hwnd, bool includeCoreWindow)
    {
        if (hwnd == IntPtr.Zero) return true;
        char* buffer = stackalloc char[64];
        int copied = GetClassNameUnsafe(hwnd, buffer, 64);
        if (copied <= 0) return false;
        ReadOnlySpan<char> cls = new(buffer, copied);
        if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
            return true;
        return includeCoreWindow && cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase);
    }

    public static void MakeToolWindow(IntPtr hwnd)
    {
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);
    }

    public static void LaunchUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
        }
        catch { }
    }
}
