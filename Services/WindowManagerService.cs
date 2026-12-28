using System.IO;
using Microsoft.Win32;
using SeelenLite.Models;
using SeelenLite.Native;

namespace SeelenLite.Services;

/// <summary>
/// Lightweight native Windows window styling (DWM corners & active accent border),
/// tiling/snapping with configurable gaps, and desktop wallpaper manager.
/// </summary>
public class WindowManagerService
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp"
    };

    private IntPtr _lastStyledForeground = IntPtr.Zero;
    private bool _lastHadCustomBorder;
    private int _wallpaperIndex = -1;

    public void ApplyActiveWindowStyle(IntPtr foregroundHwnd, AppSettings settings)
    {
        // Zero-cost steady-state fast path: skip Win32/DWM calls when focus hasn't changed
        if (foregroundHwnd == IntPtr.Zero || foregroundHwnd == _lastStyledForeground)
            return;

        if (!Win32.IsActionableWindow(foregroundHwnd))
            return;

        // Reset previous window border back to default ONLY if we actually applied a custom border
        if (_lastStyledForeground != IntPtr.Zero && _lastHadCustomBorder)
        {
            if (Win32.IsWindowVisible(_lastStyledForeground))
                Win32.SetWindowBorderColor(_lastStyledForeground, unchecked((uint)Win32.DWMWA_COLOR_DEFAULT));
        }

        _lastStyledForeground = foregroundHwnd;

        // 1. Corner preference (skip redundant DWM call when set to Windows default)
        int cornerPref = ResolveCornerPreference(settings.WindowCornerStyle);
        if (cornerPref != Win32.DWMWCP_DEFAULT)
            Win32.SetWindowCornerStyle(foregroundHwnd, cornerPref);

        // 2. Active window border color (COLORREF = 0x00BBGGRR)
        if (settings.EnableActiveWindowBorder && settings.ActiveBorderColor != "None")
        {
            uint colorRef = ResolveBorderColorRef(settings);
            Win32.SetWindowBorderColor(foregroundHwnd, colorRef);
            _lastHadCustomBorder = true;
        }
        else
        {
            _lastHadCustomBorder = false;
        }
    }

    public void ApplyStyleToAllOpenWindows(WindowTrackerService tracker, AppSettings settings)
    {
        var openHandles = tracker.GetOpenTaskbarWindowHandles();
        int cornerPref = ResolveCornerPreference(settings.WindowCornerStyle);
        bool enableBorder = settings.EnableActiveWindowBorder && settings.ActiveBorderColor != "None";
        uint borderColor = enableBorder ? ResolveBorderColorRef(settings) : unchecked((uint)Win32.DWMWA_COLOR_DEFAULT);

        IntPtr fg = Win32.GetForegroundWindow();
        bool styledFg = false;

        for (int i = 0; i < openHandles.Count; i++)
        {
            IntPtr hwnd = openHandles[i];
            Win32.SetWindowCornerStyle(hwnd, cornerPref);
            if (hwnd == fg && enableBorder)
            {
                Win32.SetWindowBorderColor(hwnd, borderColor);
                styledFg = true;
            }
            else
            {
                Win32.SetWindowBorderColor(hwnd, unchecked((uint)Win32.DWMWA_COLOR_DEFAULT));
            }
        }

        if (fg != IntPtr.Zero && Win32.IsActionableWindow(fg))
        {
            _lastStyledForeground = fg;
            _lastHadCustomBorder = styledFg;
        }
        else
        {
            _lastStyledForeground = IntPtr.Zero;
            _lastHadCustomBorder = false;
        }
    }

    public void ResetLastBorder()
    {
        if (_lastStyledForeground != IntPtr.Zero)
        {
            if (_lastHadCustomBorder && Win32.IsWindow(_lastStyledForeground))
                Win32.SetWindowBorderColor(_lastStyledForeground, unchecked((uint)Win32.DWMWA_COLOR_DEFAULT));
            _lastStyledForeground = IntPtr.Zero;
            _lastHadCustomBorder = false;
        }
    }

    private static int ResolveCornerPreference(string style) => style switch
    {
        "Round" => Win32.DWMWCP_ROUND,
        "RoundSmall" => Win32.DWMWCP_ROUNDSMALL,
        "Square" => Win32.DWMWCP_DONOTROUND,
        _ => Win32.DWMWCP_DEFAULT
    };

    private static uint ResolveBorderColorRef(AppSettings settings)
    {
        string key = settings.ActiveBorderColor;
        if (key == "Auto")
        {
            key = settings.ThemePreset switch
            {
                "OceanBlue" => "Cyan",
                "MacOSDark" => "White",
                "MinimalMono" => "White",
                _ => "Lavender"
            };
        }

        // Win32 COLORREF is 0x00BBGGRR
        return key switch
        {
            "Cyan" => 0x00F8BD38,     // #38BDF8
            "Lavender" => 0x00F7A6CB, // #CBA6F7
            "Mint" => 0x00D5E294,     // #94E2D5
            "Rose" => 0x00A88BF3,     // #F38BA8
            "White" => 0x00F0E8E0,    // Soft light rim
            _ => unchecked((uint)Win32.DWMWA_COLOR_DEFAULT)
        };
    }

    // --- Tiling / Snapping (with configurable gaps below TopBar) ---

    private static (int X, int Y, int W, int H) GetUsableWorkRect()
    {
        var wa = Win32.GetWorkArea();
        if (wa.Right <= wa.Left || wa.Bottom <= wa.Top)
        {
            var scr = Win32.GetPrimaryScreenRect();
            return (scr.Left, scr.Top + 38, scr.Right - scr.Left, scr.Bottom - scr.Top - 38);
        }
        return (wa.Left, wa.Top, wa.Right - wa.Left, wa.Bottom - wa.Top);
    }

    private static void PlaceWindow(IntPtr hwnd, int x, int y, int w, int h)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsActionableWindow(hwnd)) return;
        if (Win32.IsZoomed(hwnd) || Win32.IsIconic(hwnd))
            Win32.ShowWindow(hwnd, Win32.SW_RESTORE);

        // Compensate for Windows 10/11 invisible 7px resize shadow borders on left/right/bottom
        Win32.SetWindowPos(hwnd, IntPtr.Zero, x - 7, y, Math.Max(220, w + 14), Math.Max(160, h + 7), Win32.SWP_NOZORDER);
    }

    public void SnapLeft(IntPtr hwnd, int gap)
    {
        var (x, y, w, h) = GetUsableWorkRect();
        int halfW = (w - gap * 3) / 2;
        PlaceWindow(hwnd, x + gap, y + gap, halfW, h - gap * 2);
    }

    public void SnapRight(IntPtr hwnd, int gap)
    {
        var (x, y, w, h) = GetUsableWorkRect();
        int halfW = (w - gap * 3) / 2;
        PlaceWindow(hwnd, x + gap * 2 + halfW, y + gap, halfW, h - gap * 2);
    }

    public void SnapCenter(IntPtr hwnd)
    {
        var (x, y, w, h) = GetUsableWorkRect();
        int cw = (int)(w * 0.74);
        int ch = (int)(h * 0.80);
        PlaceWindow(hwnd, x + (w - cw) / 2, y + (h - ch) / 2, cw, ch);
    }

    public void SnapFullWithGap(IntPtr hwnd, int gap)
    {
        var (x, y, w, h) = GetUsableWorkRect();
        PlaceWindow(hwnd, x + gap, y + gap, w - gap * 2, h - gap * 2);
    }

    /// <summary>
    /// Hyprland / Master-Stack tiling for all non-minimized visible windows.
    /// </summary>
    public void TileAllVisibleWindows(WindowTrackerService tracker, int gap, bool gridMode = false)
    {
        var handles = tracker.GetOpenTaskbarWindowHandles(excludeMinimized: true, maxCount: 6);
        if (handles.Count == 0) return;

        var (x, y, w, h) = GetUsableWorkRect();

        if (handles.Count == 1)
        {
            PlaceWindow(handles[0], x + gap, y + gap, w - gap * 2, h - gap * 2);
            return;
        }

        if (handles.Count == 2)
        {
            int halfW = (w - gap * 3) / 2;
            PlaceWindow(handles[0], x + gap, y + gap, halfW, h - gap * 2);
            PlaceWindow(handles[1], x + gap * 2 + halfW, y + gap, halfW, h - gap * 2);
            return;
        }

        if (gridMode || handles.Count == 4)
        {
            int cols = 2;
            int rows = (int)Math.Ceiling(handles.Count / 2.0);
            int cellW = (w - gap * (cols + 1)) / cols;
            int cellH = (h - gap * (rows + 1)) / rows;

            for (int i = 0; i < handles.Count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                PlaceWindow(
                    handles[i],
                    x + gap + col * (cellW + gap),
                    y + gap + row * (cellH + gap),
                    cellW,
                    cellH);
            }
            return;
        }

        // Master-Stack (Hyprland style): Window 0 takes left 55%, rest stacked on right 45%
        int masterW = (int)((w - gap * 3) * 0.55);
        int stackW = w - gap * 3 - masterW;
        PlaceWindow(handles[0], x + gap, y + gap, masterW, h - gap * 2);

        int stackCount = handles.Count - 1;
        int itemH = (h - gap * (stackCount + 1)) / stackCount;
        for (int i = 0; i < stackCount; i++)
        {
            PlaceWindow(
                handles[i + 1],
                x + gap * 2 + masterW,
                y + gap + i * (itemH + gap),
                stackW,
                itemH);
        }
    }

    // --- Wallpaper Manager ---

    public static bool ApplyWallpaper(string imagePath, string fitMode)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true);
            if (key != null)
            {
                string style = fitMode switch
                {
                    "Fit" => "6",
                    "Center" => "0",
                    "Span" => "22",
                    _ => "10" // Fill
                };
                key.SetValue("WallpaperStyle", style);
                key.SetValue("TileWallpaper", "0");
            }
        }
        catch { }

        return Win32.SetDesktopWallpaper(imagePath);
    }

    public string? NextWallpaperFromFolder(string folderPath, string fitMode)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return null;

        try
        {
            var files = Directory.EnumerateFiles(folderPath)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (files.Count == 0) return null;

            _wallpaperIndex = (_wallpaperIndex + 1) % files.Count;
            string chosen = files[_wallpaperIndex];
            return ApplyWallpaper(chosen, fitMode) ? chosen : null;
        }
        catch
        {
            return null;
        }
    }
}
