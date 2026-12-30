using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using SeelenLite.Models;
using SeelenLite.Native;
using SeelenLite.Services;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace SeelenLite.Views;

public partial class TopBarWindow : Window
{
    // Frozen theme accent brushes (zero allocations on theme refresh)
    private static readonly SolidColorBrush MonoAppBrush = CreateFrozenBrush(245, 245, 245);
    private static readonly SolidColorBrush MonoClockBrush = CreateFrozenBrush(245, 245, 245);
    private static readonly SolidColorBrush MonoKeyBrush = CreateFrozenBrush(220, 220, 220);

    private static readonly SolidColorBrush OceanAppBrush = CreateFrozenBrush(125, 211, 252);
    private static readonly SolidColorBrush OceanClockBrush = CreateFrozenBrush(224, 242, 254);
    private static readonly SolidColorBrush OceanKeyBrush = CreateFrozenBrush(56, 189, 248);

    private static readonly SolidColorBrush MacAppBrush = CreateFrozenBrush(255, 255, 255);
    private static readonly SolidColorBrush MacClockBrush = CreateFrozenBrush(242, 242, 247);
    private static readonly SolidColorBrush MacKeyBrush = CreateFrozenBrush(100, 210, 255);

    private static readonly SolidColorBrush CatAppBrush = CreateFrozenBrush(212, 165, 255);
    private static readonly SolidColorBrush CatClockBrush = CreateFrozenBrush(249, 226, 175);
    private static readonly SolidColorBrush CatKeyBrush = CreateFrozenBrush(250, 179, 135);

    // Frozen Bluetooth state / battery brushes
    private static readonly SolidColorBrush BtIdleBrush = CreateFrozenBrush(243, 139, 168);
    private static readonly SolidColorBrush BtConnectedBrush = CreateFrozenBrush(148, 226, 213);
    private static readonly SolidColorBrush BtBatteryGoodBrush = CreateFrozenBrush(166, 227, 161);
    private static readonly SolidColorBrush BtBatteryMedBrush = CreateFrozenBrush(250, 179, 135);
    private static readonly SolidColorBrush BtBatteryLowBrush = CreateFrozenBrush(243, 139, 168);

    // Frozen adaptive backdrop seam borders (zero allocations)
    private static readonly SolidColorBrush BackdropDarkSeamBrush = CreateFrozenBrush(255, 255, 255, 22);
    private static readonly SolidColorBrush BackdropLightSeamBrush = CreateFrozenBrush(0, 0, 0, 28);
    private static readonly SolidColorBrush BackdropTransparentBrush = CreateFrozenBrush(0, 0, 0, 0);

    private readonly AppSettings _settings;
    private readonly WindowTrackerService _tracker;
    private readonly SystemStatusService _statusService;
    private readonly WindowManagerService _windowManager;
    private readonly Action _toggleCalendar;
    private readonly Action _toggleControlCenter;
    private readonly Action<QuickFlyoutMode, double, IntPtr> _toggleQuickFlyout;
    private readonly Action _openSettings;
    private readonly Action _exitApp;

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _backdropSettleTimer;
    private IntPtr _hwnd;
    private IntPtr _lastActiveHwnd;
    private bool _appBarRegistered;
    private double _dpiY = 1.0;
    private Color _lastBackdropColor = Color.FromArgb(0, 0, 0, 0);
    private bool _lastBackdropActive;
    private static readonly CultureInfo EsCulture = new("es-ES");

    // Diff-check fields to avoid redundant UI updates on timer ticks
    private string _lastClockText = string.Empty;
    private string _lastKeyboardCode = string.Empty;
    private string _lastNetGlyph = string.Empty;
    private string _lastNetTooltip = string.Empty;
    private string _lastVolGlyph = string.Empty;
    private string _lastVolTooltip = string.Empty;
    private string _lastPowerGlyph = string.Empty;
    private string _lastPowerTooltip = string.Empty;
    private string _lastBtText = string.Empty;
    private string _lastBtTooltip = string.Empty;
    private int _lastBtStateKey = -1;
    private ImageSource? _lastAppIcon;

    private const int EXIT_HOTKEY_ID = 9001;
    private const int TILE_LEFT_HOTKEY_ID = 9002;
    private const int TILE_RIGHT_HOTKEY_ID = 9003;
    private const int TILE_FULL_HOTKEY_ID = 9004;
    private const int TILE_CENTER_HOTKEY_ID = 9005;
    private const int TILE_ALL_HOTKEY_ID = 9006;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private HwndSource? _hwndSource;
    private uint _taskbarCreatedMsg;
    private Action? _onExplorerRestarted;
    private IntPtr _fgEventHook;
    private IntPtr _moveSizeEventHook;
    private IntPtr _minimizeEventHook;
    private Win32.WinEventDelegate? _fgEventDelegate;
    private Win32.WinEventDelegate? _windowStateDelegate;
    private int _volumeUpdatePending;
    private bool _isClosing;

    public void SetExplorerRestartCallback(Action callback) => _onExplorerRestarted = callback;

    public TopBarWindow(
        AppSettings settings,
        WindowTrackerService tracker,
        SystemStatusService statusService,
        WindowManagerService windowManager,
        Action toggleCalendar,
        Action toggleControlCenter,
        Action<QuickFlyoutMode, double, IntPtr> toggleQuickFlyout,
        Action openSettings,
        Action exitApp)
    {
        InitializeComponent();
        _settings = settings;
        _tracker = tracker;
        _statusService = statusService;
        _windowManager = windowManager;
        _toggleCalendar = toggleCalendar;
        _toggleControlCenter = toggleControlCenter;
        _toggleQuickFlyout = toggleQuickFlyout;
        _openSettings = openSettings;
        _exitApp = exitApp;

        Loaded += OnLoaded;
        Closing += OnClosing;

        // Exact minute-boundary-synced clock timer (wakes strictly once per minute!)
        _clockTimer = new DispatcherTimer();
        _clockTimer.Tick += (_, _) => UpdateClockAndReschedule();

        // Low-frequency status sync (4000ms): foreground & volume are OS event-driven; title is zero-alloc checked here
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4000) };
        _statusTimer.Tick += (_, _) => UpdateStatusOnly();

        // Single reusable one-shot settle timer (190ms) so newly focused/maximized apps finish painting before sampling
        _backdropSettleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(190) };
        _backdropSettleTimer.Tick += (_, _) =>
        {
            _backdropSettleTimer.Stop();
            UpdateAdaptiveBackdrop(scheduleSettle: false);
        };
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenVerticalGradient(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.MakeToolWindow(_hwnd);
        Win32.EnsureTopmost(_hwnd);

        // Register global Ctrl+Alt+Q exit hotkey + Alt+Shift tiling hotkeys + Explorer restart notification
        _taskbarCreatedMsg = Win32.RegisterWindowMessage("TaskbarCreated");
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        Win32.RegisterHotKey(_hwnd, EXIT_HOTKEY_ID, Win32.MOD_CONTROL | Win32.MOD_ALT, (uint)KeyInterop.VirtualKeyFromKey(Key.Q));
        Win32.RegisterHotKey(_hwnd, TILE_LEFT_HOTKEY_ID, Win32.MOD_ALT | Win32.MOD_SHIFT, Win32.VK_LEFT);
        Win32.RegisterHotKey(_hwnd, TILE_RIGHT_HOTKEY_ID, Win32.MOD_ALT | Win32.MOD_SHIFT, Win32.VK_RIGHT);
        Win32.RegisterHotKey(_hwnd, TILE_FULL_HOTKEY_ID, Win32.MOD_ALT | Win32.MOD_SHIFT, (uint)KeyInterop.VirtualKeyFromKey(Key.Up));
        Win32.RegisterHotKey(_hwnd, TILE_CENTER_HOTKEY_ID, Win32.MOD_ALT | Win32.MOD_SHIFT, (uint)KeyInterop.VirtualKeyFromKey(Key.C));
        Win32.RegisterHotKey(_hwnd, TILE_ALL_HOTKEY_ID, Win32.MOD_ALT | Win32.MOD_SHIFT, (uint)KeyInterop.VirtualKeyFromKey(Key.T));

        // Event-driven foreground & window-state hooks (instant updates, zero idle polling)
        _fgEventDelegate = OnForegroundWindowChanged;
        _fgEventHook = Win32.SetWinEventHook(
            Win32.EVENT_SYSTEM_FOREGROUND,
            Win32.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _fgEventDelegate,
            0,
            0,
            Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);

        _windowStateDelegate = OnWindowStateChanged;
        _moveSizeEventHook = Win32.SetWinEventHook(
            Win32.EVENT_SYSTEM_MOVESIZEEND,
            Win32.EVENT_SYSTEM_MOVESIZEEND,
            IntPtr.Zero,
            _windowStateDelegate,
            0,
            0,
            Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);

        _minimizeEventHook = Win32.SetWinEventHook(
            Win32.EVENT_SYSTEM_MINIMIZESTART,
            Win32.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero,
            _windowStateDelegate,
            0,
            0,
            Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);

        CoreAudio.SpeakerStateChanged += OnSpeakerStateChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        var src = PresentationSource.FromVisual(this);
        _dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        RegisterAppBar();
        ApplySettings();
        UpdateForegroundOnly();
        UpdateStatusOnly();
        UpdateClockAndReschedule();

        _statusTimer.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            var src = PresentationSource.FromVisual(this);
            _dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? _dpiY;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            if (_appBarRegistered)
            {
                UnregisterAppBar();
                RegisterAppBar();
            }
            UpdateAdaptiveBackdrop(scheduleSettle: false);
        });
    }

    public void ReassertTopBar()
    {
        if (_hwnd == IntPtr.Zero || _isClosing) return;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        UnregisterAppBar();
        RegisterAppBar();
        Win32.EnsureTopmost(_hwnd);
        UpdateClockAndReschedule();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            var (_, _, _, fg) = _tracker.GetForegroundWindowInfo();
            if (fg != IntPtr.Zero)
                _lastActiveHwnd = fg;
        }
        else if (msg == Win32.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            IntPtr target = ResolveActiveTargetHwnd();
            if (id == EXIT_HOTKEY_ID)
            {
                handled = true;
                _exitApp();
            }
            else if (id == TILE_LEFT_HOTKEY_ID)
            {
                handled = true;
                _windowManager.SnapLeft(target, _settings.TilingGap);
            }
            else if (id == TILE_RIGHT_HOTKEY_ID)
            {
                handled = true;
                _windowManager.SnapRight(target, _settings.TilingGap);
            }
            else if (id == TILE_FULL_HOTKEY_ID)
            {
                handled = true;
                _windowManager.SnapFullWithGap(target, _settings.TilingGap);
            }
            else if (id == TILE_CENTER_HOTKEY_ID)
            {
                handled = true;
                _windowManager.SnapCenter(target);
            }
            else if (id == TILE_ALL_HOTKEY_ID)
            {
                handled = true;
                _windowManager.TileAllVisibleWindows(_tracker, _settings.TilingGap);
            }
        }
        else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            Dispatcher.BeginInvoke(() => _onExplorerRestarted?.Invoke());
        }
        return IntPtr.Zero;
    }

    private void OnForegroundWindowChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(UpdateForegroundOnly);
    }

    private void OnSpeakerStateChanged()
    {
        if (_isClosing) return;
        if (Interlocked.Exchange(ref _volumeUpdatePending, 1) == 0)
        {
            Dispatcher.BeginInvoke(UpdateVolumeOnly);
        }
    }

    private void UpdateVolumeOnly()
    {
        Interlocked.Exchange(ref _volumeUpdatePending, 0);
        if (_isClosing) return;

        var (vol, muted) = CoreAudio.GetSpeakerState();
        ApplyVolumeVisual(vol, muted);
    }

    private void ApplyVolumeVisual(int speakerVolume, bool speakerMuted)
    {
        string volGlyph = (speakerMuted || speakerVolume == 0)
            ? "\uE74F"
            : (speakerVolume < 35 ? "\uE993" : (speakerVolume < 70 ? "\uE994" : "\uE767"));
        if (_lastVolGlyph != volGlyph)
        {
            _lastVolGlyph = volGlyph;
            VolumeIcon.Text = volGlyph;
        }

        string volTip = speakerMuted
            ? "Silenciado (Clic: panel | Clic der.: activar | Rueda: ajustar)"
            : $"Volumen: {speakerVolume}% (Clic: panel | Clic der.: silenciar | Rueda: ajustar)";
        if (_lastVolTooltip != volTip)
        {
            _lastVolTooltip = volTip;
            VolumePill.ToolTip = volTip;
        }
    }

    private void UpdateForegroundOnly()
    {
        if (_isClosing) return;

        var (appName, title, icon, fgHwnd) = _tracker.GetForegroundWindowInfo();
        _lastActiveHwnd = fgHwnd;
        _windowManager.ApplyActiveWindowStyle(fgHwnd, _settings);

        if (ActiveAppNameText.Text != appName)
            ActiveAppNameText.Text = appName;

        if (ActiveWindowTitleText.Text != title)
            ActiveWindowTitleText.Text = title;

        if (icon != null && !ReferenceEquals(_lastAppIcon, icon))
        {
            _lastAppIcon = icon;
            ActiveAppIcon.Source = icon;
        }

        UpdateAdaptiveBackdrop(scheduleSettle: true);
    }

    private void OnWindowStateChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            UpdateForegroundOnly();
        });
    }

    private void UpdateAdaptiveBackdrop(bool scheduleSettle)
    {
        if (_isClosing) return;

        if (!_settings.AdaptiveTopBarBackground)
        {
            ApplyBackdropTarget(active: false, Color.FromArgb(0, 0, 0, 0));
            return;
        }

        IntPtr targetHwnd = ResolveActiveTargetHwnd();
        int topBarBottomPx = (int)Math.Round(Height * _dpiY);

        if (Win32.TrySampleMaximizedWindowTopColor(targetHwnd, topBarBottomPx, out byte r, out byte g, out byte b))
        {
            // Seamless solid fusion with the maximized app's top chrome
            ApplyBackdropTarget(active: true, Color.FromArgb(250, r, g, b));
        }
        else
        {
            // Desktop or non-maximized window: 100% transparent so wallpaper shines with no black line
            ApplyBackdropTarget(active: false, Color.FromArgb(0, 0, 0, 0));
        }

        if (scheduleSettle)
        {
            _backdropSettleTimer.Stop();
            _backdropSettleTimer.Start();
        }
    }

    private void ApplyBackdropTarget(bool active, Color targetColor)
    {
        if (_lastBackdropActive == active && _lastBackdropColor == targetColor)
            return;

        Color fromColor = AdaptiveBackdropBrush.Color;
        _lastBackdropActive = active;
        _lastBackdropColor = targetColor;

        // Smooth 150ms transition (30fps, zero shader)
        AdaptiveBackdropBrush.Color = targetColor;
        var anim = new ColorAnimation(fromColor, targetColor, TimeSpan.FromMilliseconds(150))
        {
            FillBehavior = FillBehavior.Stop
        };
        Timeline.SetDesiredFrameRate(anim, 30);
        AdaptiveBackdropBrush.BeginAnimation(SolidColorBrush.ColorProperty, anim);

        if (!active)
        {
            AdaptiveBackdrop.BorderBrush = BackdropTransparentBrush;
        }
        else
        {
            int luminance = (targetColor.R * 299 + targetColor.G * 587 + targetColor.B * 114) / 1000;
            AdaptiveBackdrop.BorderBrush = luminance < 128 ? BackdropDarkSeamBrush : BackdropLightSeamBrush;
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        CoreAudio.SpeakerStateChanged -= OnSpeakerStateChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_fgEventHook != IntPtr.Zero)
        {
            Win32.UnhookWinEvent(_fgEventHook);
            _fgEventHook = IntPtr.Zero;
        }
        if (_moveSizeEventHook != IntPtr.Zero)
        {
            Win32.UnhookWinEvent(_moveSizeEventHook);
            _moveSizeEventHook = IntPtr.Zero;
        }
        if (_minimizeEventHook != IntPtr.Zero)
        {
            Win32.UnhookWinEvent(_minimizeEventHook);
            _minimizeEventHook = IntPtr.Zero;
        }
        _fgEventDelegate = null;
        _windowStateDelegate = null;

        _backdropSettleTimer.Stop();
        _clockTimer.Stop();
        _statusTimer.Stop();
        if (_hwnd != IntPtr.Zero)
        {
            Win32.UnregisterHotKey(_hwnd, EXIT_HOTKEY_ID);
            Win32.UnregisterHotKey(_hwnd, TILE_LEFT_HOTKEY_ID);
            Win32.UnregisterHotKey(_hwnd, TILE_RIGHT_HOTKEY_ID);
            Win32.UnregisterHotKey(_hwnd, TILE_FULL_HOTKEY_ID);
            Win32.UnregisterHotKey(_hwnd, TILE_CENTER_HOTKEY_ID);
            Win32.UnregisterHotKey(_hwnd, TILE_ALL_HOTKEY_ID);
        }
        _hwndSource?.RemoveHook(WndProc);
        UnregisterAppBar();
    }

    private void RegisterAppBar()
    {
        if (_appBarRegistered || _hwnd == IntPtr.Zero) return;
        try
        {
            var source = PresentationSource.FromVisual(this);
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;

            var abd = new Win32.APPBARDATA
            {
                cbSize = Marshal.SizeOf<Win32.APPBARDATA>(),
                hWnd = _hwnd,
                uEdge = Win32.ABE_TOP
            };

            Win32.SHAppBarMessage(Win32.ABM_NEW, ref abd);

            abd.rc = new Win32.RECT
            {
                Left = 0,
                Top = 0,
                Right = (int)(SystemParameters.PrimaryScreenWidth * dpiX),
                Bottom = (int)(Height * dpiY)
            };

            Win32.SHAppBarMessage(Win32.ABM_QUERYPOS, ref abd);
            Win32.SHAppBarMessage(Win32.ABM_SETPOS, ref abd);
            _appBarRegistered = true;
        }
        catch { }
    }

    public void UnregisterAppBar()
    {
        if (!_appBarRegistered || _hwnd == IntPtr.Zero) return;
        try
        {
            var abd = new Win32.APPBARDATA
            {
                cbSize = Marshal.SizeOf<Win32.APPBARDATA>(),
                hWnd = _hwnd
            };
            Win32.SHAppBarMessage(Win32.ABM_REMOVE, ref abd);
            _appBarRegistered = false;
        }
        catch { }
    }

    public void ApplySettings()
    {
        UserNameText.Text = _settings.UserDisplayName;

        UserPill.Visibility = _settings.ShowUserPill ? Visibility.Visible : Visibility.Collapsed;
        MacControlsPill.Visibility = _settings.ShowMacControls ? Visibility.Visible : Visibility.Collapsed;
        bool hasLeftGroup = _settings.ShowUserPill || _settings.ShowMacControls;
        Sep1Pill.Visibility = (hasLeftGroup && _settings.ShowActiveWindow) ? Visibility.Visible : Visibility.Collapsed;
        ActiveAppPill.Visibility = _settings.ShowActiveWindow ? Visibility.Visible : Visibility.Collapsed;
        Sep2Pill.Visibility = _settings.ShowActiveWindow ? Visibility.Visible : Visibility.Collapsed;
        ActiveTitlePill.Visibility = _settings.ShowActiveWindow ? Visibility.Visible : Visibility.Collapsed;

        KeyboardPill.Visibility = _settings.ShowKeyboardLayout ? Visibility.Visible : Visibility.Collapsed;
        BluetoothPill.Visibility = _settings.ShowBluetooth ? Visibility.Visible : Visibility.Collapsed;
        NetworkPill.Visibility = _settings.ShowNetwork ? Visibility.Visible : Visibility.Collapsed;
        VolumePill.Visibility = _settings.ShowVolume ? Visibility.Visible : Visibility.Collapsed;
        PowerPill.Visibility = _settings.ShowPower ? Visibility.Visible : Visibility.Collapsed;
        NotificationsPill.Visibility = _settings.ShowNotifications ? Visibility.Visible : Visibility.Collapsed;

        // Refined frosted dark glass gradient scaled by PillOpacity
        byte topAlpha = (byte)Math.Clamp((int)(_settings.PillOpacity * 255 * 1.04), 90, 245);
        byte botAlpha = (byte)Math.Clamp((int)(_settings.PillOpacity * 255 * 0.96), 80, 238);
        byte hoverTopAlpha = (byte)Math.Clamp(topAlpha + 20, 120, 250);
        byte hoverBotAlpha = (byte)Math.Clamp(botAlpha + 18, 110, 244);

        var (topColor, botColor, hTopColor, hBotColor) = _settings.ThemePreset switch
        {
            "MacOSDark" => (
                Color.FromArgb(topAlpha, 30, 31, 38),
                Color.FromArgb(botAlpha, 21, 22, 28),
                Color.FromArgb(hoverTopAlpha, 48, 50, 62),
                Color.FromArgb(hoverBotAlpha, 35, 37, 47)),
            "OceanBlue" => (
                Color.FromArgb(topAlpha, 15, 35, 60),
                Color.FromArgb(botAlpha, 10, 25, 44),
                Color.FromArgb(hoverTopAlpha, 24, 54, 90),
                Color.FromArgb(hoverBotAlpha, 16, 40, 68)),
            "MinimalMono" => (
                Color.FromArgb(topAlpha, 22, 22, 26),
                Color.FromArgb(botAlpha, 14, 14, 17),
                Color.FromArgb(hoverTopAlpha, 40, 40, 46),
                Color.FromArgb(hoverBotAlpha, 28, 28, 33)),
            _ => (
                Color.FromArgb(topAlpha, 21, 27, 40),
                Color.FromArgb(botAlpha, 16, 21, 32),
                Color.FromArgb(hoverTopAlpha, 36, 47, 68),
                Color.FromArgb(hoverBotAlpha, 25, 33, 50))
        };

        Resources["PillBgBrush"] = CreateFrozenVerticalGradient(topColor, botColor);
        Resources["PillHoverBgBrush"] = CreateFrozenVerticalGradient(hTopColor, hBotColor);

        // Frozen accent text colors by theme
        switch (_settings.ThemePreset)
        {
            case "MinimalMono":
                ActiveAppNameText.Foreground = MonoAppBrush;
                ClockText.Foreground = MonoClockBrush;
                KeyboardText.Foreground = MonoKeyBrush;
                break;
            case "OceanBlue":
                ActiveAppNameText.Foreground = OceanAppBrush;
                ClockText.Foreground = OceanClockBrush;
                KeyboardText.Foreground = OceanKeyBrush;
                break;
            case "MacOSDark":
                ActiveAppNameText.Foreground = MacAppBrush;
                ClockText.Foreground = MacClockBrush;
                KeyboardText.Foreground = MacKeyBrush;
                break;
            default:
                ActiveAppNameText.Foreground = CatAppBrush;
                ClockText.Foreground = CatClockBrush;
                KeyboardText.Foreground = CatKeyBrush;
                break;
        }

        UpdateClock();
        UpdateAdaptiveBackdrop(scheduleSettle: false);
    }

    private void UpdateClockAndReschedule()
    {
        if (_isClosing) return;

        _clockTimer.Stop();
        var now = DateTime.Now;
        UpdateClock(now);

        int delayMs = Math.Max(80, ((60 - now.Second) * 1000) - now.Millisecond + 80);
        _clockTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _clockTimer.Start();
    }

    private void UpdateClock() => UpdateClock(DateTime.Now);

    private void UpdateClock(DateTime now)
    {
        string formatted = _settings.Use24HourClock
            ? now.ToString("ddd d MMM, HH:mm", EsCulture)
            : $"{now.ToString("ddd d MMM, hh:mm", EsCulture)} {(now.Hour >= 12 ? "PM" : "AM")}";

        if (_lastClockText != formatted)
        {
            _lastClockText = formatted;
            ClockText.Text = formatted;
        }
    }

    private void UpdateStatusOnly()
    {
        if (_isClosing) return;

        IntPtr targetHwnd = ResolveActiveTargetHwnd();
        if (targetHwnd != IntPtr.Zero)
        {
            if (!Win32.IsWindow(targetHwnd))
            {
                UpdateForegroundOnly();
                targetHwnd = ResolveActiveTargetHwnd();
            }
            else if (!Win32.IsDesktopWindowClass(targetHwnd))
            {
                string currentTitle = ActiveWindowTitleText.Text;
                string title = Win32.GetWindowTitleReuse(targetHwnd, currentTitle);
                if (!ReferenceEquals(title, currentTitle) && !string.IsNullOrWhiteSpace(title))
                    ActiveWindowTitleText.Text = title;
            }
        }

        var snap = _statusService.GetSnapshot(targetHwnd);
        if (_lastKeyboardCode != snap.KeyboardCode)
        {
            _lastKeyboardCode = snap.KeyboardCode;
            KeyboardText.Text = snap.KeyboardCode;
        }

        // Bluetooth icon, live battery % & tooltip
        ApplyBluetoothVisual(snap.BluetoothConnectedCount, snap.BluetoothBatteryPercent, snap.BluetoothTooltip);

        // Network icon & tooltip
        string netGlyph = !snap.IsConnected ? "\uEB55" : (snap.IsWifi ? "\uE701" : "\uE839");
        if (_lastNetGlyph != netGlyph)
        {
            _lastNetGlyph = netGlyph;
            NetworkIcon.Text = netGlyph;
        }

        string netTip = snap.IsConnected
            ? (snap.IsWifi ? "Wi-Fi conectado (clic para ver detalles)" : "Ethernet conectado (clic para ver detalles)")
            : "Sin conexión a internet";
        if (_lastNetTooltip != netTip)
        {
            _lastNetTooltip = netTip;
            NetworkPill.ToolTip = netTip;
        }

        // Volume icon & tooltip (instant via SpeakerStateChanged; cached fallback here)
        ApplyVolumeVisual(snap.SpeakerVolume, snap.SpeakerMuted);

        // Power icon & tooltip
        string pwrGlyph = !snap.HasBattery ? "\uE83E" : (snap.IsCharging ? "\uE83E" : "\uE83F");
        if (_lastPowerGlyph != pwrGlyph)
        {
            _lastPowerGlyph = pwrGlyph;
            PowerIcon.Text = pwrGlyph;
        }

        string pwrTip = !snap.HasBattery
            ? "Conectado a corriente eléctrica (clic para planes de energía)"
            : (snap.IsCharging ? $"Batería: {snap.BatteryPercent}% (Cargando)" : $"Batería: {snap.BatteryPercent}%");
        if (_lastPowerTooltip != pwrTip)
        {
            _lastPowerTooltip = pwrTip;
            PowerPill.ToolTip = pwrTip;
        }

        // Catch native Windows maximize/restore button clicks automatically
        UpdateAdaptiveBackdrop(scheduleSettle: false);
    }

    private void ApplyBluetoothVisual(int connectedCount, int? batteryPercent, string tooltip)
    {
        bool hasBattery = connectedCount > 0 && batteryPercent.HasValue;
        string btText = hasBattery ? $"{batteryPercent!.Value}%" : string.Empty;
        int stateKey = connectedCount > 0
            ? (hasBattery ? (batteryPercent!.Value <= 20 ? 3 : (batteryPercent.Value <= 49 ? 2 : 1)) : 4)
            : 0;

        if (_lastBtStateKey != stateKey || _lastBtText != btText)
        {
            _lastBtStateKey = stateKey;
            _lastBtText = btText;

            if (hasBattery)
            {
                var batBrush = batteryPercent!.Value <= 20
                    ? BtBatteryLowBrush
                    : (batteryPercent.Value <= 49 ? BtBatteryMedBrush : BtBatteryGoodBrush);

                BluetoothIcon.Foreground = BtConnectedBrush;
                BluetoothBatteryText.Text = btText;
                BluetoothBatteryText.Foreground = batBrush;
                BluetoothBatteryText.Visibility = Visibility.Visible;
                BluetoothPill.Padding = new Thickness(8, 0, 8, 0);
            }
            else
            {
                BluetoothIcon.Foreground = connectedCount > 0 ? BtConnectedBrush : BtIdleBrush;
                BluetoothBatteryText.Text = string.Empty;
                BluetoothBatteryText.Visibility = Visibility.Collapsed;
                BluetoothPill.Padding = new Thickness(0);
            }
        }

        if (_lastBtTooltip != tooltip)
        {
            _lastBtTooltip = tooltip;
            BluetoothPill.ToolTip = tooltip;
        }
    }

    private void OpenFlyoutForPill(Border pill, QuickFlyoutMode mode)
    {
        Point center = pill.TranslatePoint(new Point(pill.ActualWidth / 2.0, 0), this);
        double anchorCenterX = Left + center.X;
        IntPtr targetHwnd = _lastActiveHwnd != IntPtr.Zero ? _lastActiveHwnd : _tracker.LastActiveHwnd;
        _toggleQuickFlyout(mode, anchorCenterX, targetHwnd);
    }

    // --- macOS Traffic Light Window Controls ---

    private void MacClose_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _tracker.CloseWindow(_lastActiveHwnd);
    }

    private void MacMinimize_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _tracker.MinimizeWindow(_lastActiveHwnd);
        UpdateAdaptiveBackdrop(scheduleSettle: true);
    }

    private IntPtr ResolveActiveTargetHwnd()
    {
        return _lastActiveHwnd != IntPtr.Zero ? _lastActiveHwnd : _tracker.LastActiveHwnd;
    }

    private void MacMaximize_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _tracker.ToggleMaximizeWindow(_lastActiveHwnd);
        UpdateAdaptiveBackdrop(scheduleSettle: true);
    }

    private void MacMaximize_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        IntPtr target = ResolveActiveTargetHwnd();
        var menu = new ContextMenu();

        var miLeft = new MenuItem { Header = "Mitad izquierda  (Alt+Shift+←)" };
        miLeft.Click += (_, _) => _windowManager.SnapLeft(target, _settings.TilingGap);

        var miRight = new MenuItem { Header = "Mitad derecha  (Alt+Shift+→)" };
        miRight.Click += (_, _) => _windowManager.SnapRight(target, _settings.TilingGap);

        var miCenter = new MenuItem { Header = "Centrar ventana  (Alt+Shift+C)" };
        miCenter.Click += (_, _) => _windowManager.SnapCenter(target);

        var miFullGap = new MenuItem { Header = "Ajustar con márgenes  (Alt+Shift+↑)" };
        miFullGap.Click += (_, _) => _windowManager.SnapFullWithGap(target, _settings.TilingGap);

        var miTileAll = new MenuItem { Header = "Organizar todo en mosaico  (Alt+Shift+T)" };
        miTileAll.Click += (_, _) => _windowManager.TileAllVisibleWindows(_tracker, _settings.TilingGap, gridMode: false);

        var miGrid = new MenuItem { Header = "Organizar todo en cuadrícula (2×2)" };
        miGrid.Click += (_, _) => _windowManager.TileAllVisibleWindows(_tracker, _settings.TilingGap, gridMode: true);

        menu.Items.Add(miLeft);
        menu.Items.Add(miRight);
        menu.Items.Add(miCenter);
        menu.Items.Add(miFullGap);
        menu.Items.Add(new Separator());
        menu.Items.Add(miTileAll);
        menu.Items.Add(miGrid);

        menu.PlacementTarget = MacMaximizeBtn;
        menu.IsOpen = true;
    }

    // --- Left & Center Interactions ---

    private void UserPill_Click(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var miStart = new MenuItem { Header = "Menú Inicio de Windows" };
        miStart.Click += (_, _) => Win32.SendWinKeyOnly();

        var miSettings = new MenuItem { Header = "Personalizar SeelenLite..." };
        miSettings.Click += (_, _) => _openSettings();

        var miExplorer = new MenuItem { Header = "Abrir Explorador de archivos" };
        miExplorer.Click += (_, _) => Win32.LaunchUri("explorer.exe");

        var miLock = new MenuItem { Header = "Bloquear pantalla" };
        miLock.Click += (_, _) => Win32.LockWorkStation();

        var miExit = new MenuItem { Header = "Salir de SeelenLite (restaurar barra)" };
        miExit.Click += (_, _) => _exitApp();

        menu.Items.Add(miStart);
        menu.Items.Add(miSettings);
        menu.Items.Add(miExplorer);
        menu.Items.Add(new Separator());
        menu.Items.Add(miLock);
        menu.Items.Add(miExit);

        menu.PlacementTarget = UserPill;
        menu.IsOpen = true;
    }

    private void ActiveAppPill_Click(object sender, MouseButtonEventArgs e)
    {
        IntPtr target = _lastActiveHwnd != IntPtr.Zero ? _lastActiveHwnd : _tracker.LastActiveHwnd;
        if (target != IntPtr.Zero && Win32.IsActionableWindow(target))
        {
            if (Win32.IsIconic(target))
                Win32.ShowWindow(target, Win32.SW_RESTORE);
            Win32.SetForegroundWindow(target);
        }
    }

    private void ClockPill_Click(object sender, MouseButtonEventArgs e)
    {
        _toggleCalendar();
    }

    // --- Right Pills -> QuickFlyoutWindow + ControlCenter ---

    private void KeyboardPill_Click(object sender, MouseButtonEventArgs e)
    {
        OpenFlyoutForPill(KeyboardPill, QuickFlyoutMode.Keyboard);
    }

    private void BluetoothPill_Click(object sender, MouseButtonEventArgs e)
    {
        OpenFlyoutForPill(BluetoothPill, QuickFlyoutMode.Bluetooth);
        var bt = SystemStatusService.GetBluetoothSummary(forceRefresh: false);
        ApplyBluetoothVisual(bt.ConnectedCount, bt.PrimaryBatteryPercent, bt.TooltipText);
    }

    private void NetworkPill_Click(object sender, MouseButtonEventArgs e)
    {
        OpenFlyoutForPill(NetworkPill, QuickFlyoutMode.Network);
    }

    private void VolumePill_Click(object sender, MouseButtonEventArgs e)
    {
        OpenFlyoutForPill(VolumePill, QuickFlyoutMode.Volume);
    }

    private void VolumePill_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CoreAudio.ToggleSpeakerMute();
        UpdateVolumeOnly();
    }

    private void VolumePill_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var (vol, _) = CoreAudio.GetSpeakerState();
        int delta = e.Delta > 0 ? 4 : -4;
        CoreAudio.SetSpeakerVolume(vol + delta);
        UpdateVolumeOnly();
    }

    private void PowerPill_Click(object sender, MouseButtonEventArgs e)
    {
        OpenFlyoutForPill(PowerPill, QuickFlyoutMode.Power);
    }

    private void NotificationsPill_Click(object sender, MouseButtonEventArgs e)
    {
        OpenFlyoutForPill(NotificationsPill, QuickFlyoutMode.Notifications);
    }

    private void ControlCenterPill_Click(object sender, MouseButtonEventArgs e)
    {
        _toggleControlCenter();
    }
}
