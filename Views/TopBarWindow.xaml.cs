using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

    private readonly AppSettings _settings;
    private readonly WindowTrackerService _tracker;
    private readonly SystemStatusService _statusService;
    private readonly Action _toggleCalendar;
    private readonly Action _toggleControlCenter;
    private readonly Action<QuickFlyoutMode, double, IntPtr> _toggleQuickFlyout;
    private readonly Action _openSettings;
    private readonly Action _exitApp;

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _statusTimer;
    private IntPtr _hwnd;
    private IntPtr _lastActiveHwnd;
    private bool _appBarRegistered;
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
    private ImageSource? _lastAppIcon;

    private const int EXIT_HOTKEY_ID = 9001;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private HwndSource? _hwndSource;
    private uint _taskbarCreatedMsg;
    private Action? _onExplorerRestarted;

    public void SetExplorerRestartCallback(Action callback) => _onExplorerRestarted = callback;

    public TopBarWindow(
        AppSettings settings,
        WindowTrackerService tracker,
        SystemStatusService statusService,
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
        _toggleCalendar = toggleCalendar;
        _toggleControlCenter = toggleControlCenter;
        _toggleQuickFlyout = toggleQuickFlyout;
        _openSettings = openSettings;
        _exitApp = exitApp;

        Loaded += OnLoaded;
        Closing += OnClosing;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();

        // Optimized poll interval backed by perf-core cached snapshot
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _statusTimer.Tick += (_, _) => UpdateLiveInfo();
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

        // Register global Ctrl+Alt+Q emergency exit hotkey + Explorer restart notification
        _taskbarCreatedMsg = Win32.RegisterWindowMessage("TaskbarCreated");
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        Win32.RegisterHotKey(_hwnd, EXIT_HOTKEY_ID, Win32.MOD_CONTROL | Win32.MOD_ALT, (uint)KeyInterop.VirtualKeyFromKey(Key.Q));

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;

        RegisterAppBar();
        ApplySettings();
        UpdateClock();
        UpdateLiveInfo();

        _clockTimer.Start();
        _statusTimer.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            if (_appBarRegistered)
            {
                UnregisterAppBar();
                RegisterAppBar();
            }
        });
    }

    public void ReassertTopBar()
    {
        if (_hwnd == IntPtr.Zero) return;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        UnregisterAppBar();
        RegisterAppBar();
        Win32.EnsureTopmost(_hwnd);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            var (_, _, _, fg) = _tracker.GetForegroundWindowInfo();
            if (fg != IntPtr.Zero)
                _lastActiveHwnd = fg;
        }
        else if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == EXIT_HOTKEY_ID)
        {
            handled = true;
            _exitApp();
        }
        else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            Dispatcher.BeginInvoke(() => _onExplorerRestarted?.Invoke());
        }
        return IntPtr.Zero;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _clockTimer.Stop();
        _statusTimer.Stop();
        if (_hwnd != IntPtr.Zero)
            Win32.UnregisterHotKey(_hwnd, EXIT_HOTKEY_ID);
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
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        string formatted = _settings.Use24HourClock
            ? now.ToString("ddd d MMM, HH:mm", EsCulture)
            : $"{now.ToString("ddd d MMM, hh:mm", EsCulture)} {(now.Hour >= 12 ? "PM" : "AM")}";

        if (_lastClockText != formatted)
        {
            _lastClockText = formatted;
            ClockText.Text = formatted;
        }
    }

    private void UpdateLiveInfo()
    {
        var (appName, title, icon, fgHwnd) = _tracker.GetForegroundWindowInfo();
        _lastActiveHwnd = fgHwnd;

        if (ActiveAppNameText.Text != appName)
            ActiveAppNameText.Text = appName;

        if (ActiveWindowTitleText.Text != title)
            ActiveWindowTitleText.Text = title;

        if (icon != null && !ReferenceEquals(_lastAppIcon, icon))
        {
            _lastAppIcon = icon;
            ActiveAppIcon.Source = icon;
        }

        var snap = _statusService.GetSnapshot(fgHwnd);
        if (_lastKeyboardCode != snap.KeyboardCode)
        {
            _lastKeyboardCode = snap.KeyboardCode;
            KeyboardText.Text = snap.KeyboardCode;
        }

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

        // Volume icon & tooltip
        string volGlyph = (snap.SpeakerMuted || snap.SpeakerVolume == 0)
            ? "\uE74F"
            : (snap.SpeakerVolume < 35 ? "\uE993" : (snap.SpeakerVolume < 70 ? "\uE994" : "\uE767"));
        if (_lastVolGlyph != volGlyph)
        {
            _lastVolGlyph = volGlyph;
            VolumeIcon.Text = volGlyph;
        }

        string volTip = snap.SpeakerMuted
            ? "Silenciado (Clic: panel | Clic der.: activar | Rueda: ajustar)"
            : $"Volumen: {snap.SpeakerVolume}% (Clic: panel | Clic der.: silenciar | Rueda: ajustar)";
        if (_lastVolTooltip != volTip)
        {
            _lastVolTooltip = volTip;
            VolumePill.ToolTip = volTip;
        }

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
    }

    private void MacMaximize_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _tracker.ToggleMaximizeWindow(_lastActiveHwnd);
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
        UpdateLiveInfo();
    }

    private void VolumePill_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var (vol, _) = CoreAudio.GetSpeakerState();
        int delta = e.Delta > 0 ? 4 : -4;
        CoreAudio.SetSpeakerVolume(vol + delta);
        UpdateLiveInfo();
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
