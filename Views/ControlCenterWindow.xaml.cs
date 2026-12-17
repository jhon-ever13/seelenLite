using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SeelenLite.Native;
using SeelenLite.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace SeelenLite.Views;

public partial class ControlCenterWindow : Window
{
    private static readonly Brush SpeakerActiveFg = CreateFrozen(Color.FromRgb(180, 190, 254));
    private static readonly Brush MicActiveFg = CreateFrozen(Color.FromRgb(137, 220, 235));
    private static readonly Brush MutedFg = CreateFrozen(Color.FromRgb(243, 139, 168));

    private static readonly Brush ActiveSubFg = CreateFrozen(Color.FromRgb(181, 206, 255));
    private static readonly Brush InactiveSubFg = CreateFrozen(Color.FromRgb(142, 157, 184));

    private static readonly CubicEase EaseOut = CreateFrozenEase();

    private readonly Action _openSettings;
    private readonly Action _exitApp;
    private bool _suppressSliderEvents = true;
    private bool _brightnessSupported;
    private DateTime _lastClosedAt = DateTime.MinValue;
    private IntPtr _hwnd;

    public ControlCenterWindow(Action openSettings, Action exitApp)
    {
        InitializeComponent();
        _openSettings = openSettings;
        _exitApp = exitApp;

        Loaded += OnLoaded;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Hide();
        };
        Deactivated += (_, _) =>
        {
            _lastClosedAt = DateTime.UtcNow;
            Hide();
        };
    }

    private static SolidColorBrush CreateFrozen(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.MakeToolWindow(_hwnd);
        PositionWindow();
    }

    public void PositionWindow()
    {
        Left = SystemParameters.PrimaryScreenWidth - Width - 2;
        Top = 42;
    }

    public void TogglePanel()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        if ((DateTime.UtcNow - _lastClosedAt).TotalMilliseconds < 240)
            return;

        RefreshState();
        PositionWindow();

        BeginAnimation(OpacityProperty, null);
        CardTransform.BeginAnimation(TranslateTransform.YProperty, null);
        Opacity = 0;
        CardTransform.Y = -4;

        Show();
        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(this).Handle;
        Win32.EnsureTopmost(_hwnd);
        Activate();

        var duration = TimeSpan.FromMilliseconds(140);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOut });
        CardTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4, 0, duration) { EasingFunction = EaseOut });
    }

    private void RefreshState()
    {
        _suppressSliderEvents = true;
        try
        {
            // Speaker
            var (spkVol, spkMute) = CoreAudio.GetSpeakerState();
            SpeakerSlider.Value = spkVol;
            SpeakerPctText.Text = spkMute ? "Sil." : $"{spkVol}%";
            ApplyMuteVisual(SpeakerMuteBtn, SpeakerMuteIcon, spkMute || spkVol == 0, "\uE74F", "\uE767", SpeakerActiveFg);

            // Microphone
            var (micVol, micMute) = CoreAudio.GetMicState();
            MicSlider.Value = micVol;
            MicPctText.Text = micMute ? "Sil." : $"{micVol}%";
            ApplyMuteVisual(MicMuteBtn, MicMuteIcon, micMute || micVol == 0, "\uF781", "\uE720", MicActiveFg);

            // Dark mode tile highlight
            bool isDark = SystemStatusService.IsWindowsDarkMode();
            UpdateDarkModeTile(isDark);

            // Live Network tile highlight (O(1) cached read)
            var net = SystemStatusService.GetNetworkDetails(forceRefresh: false);
            TileWifi.Style = (Style)FindResource(net.IsConnected ? "ActiveTileButton" : "TileButton");
            WifiTileIcon.Text = !net.IsConnected ? "\uEB55" : (net.IsWifi ? "\uE701" : "\uE839");
            WifiTileTitle.Text = !net.IsConnected ? "Red" : (net.IsWifi ? "Wi-Fi" : "Ethernet");
            WifiTileStatusText.Text = net.IsConnected
                ? (string.IsNullOrWhiteSpace(net.AdapterName) ? "Conectado" : net.AdapterName)
                : "Sin conexión";
            WifiTileStatusText.Foreground = net.IsConnected ? ActiveSubFg : InactiveSubFg;

            // Brightness (DDC/CI)
            var hwndForMon = _hwnd != IntPtr.Zero ? _hwnd : Win32.GetForegroundWindow();
            var (monName, curBright, supported) = SystemStatusService.GetMonitorBrightness(hwndForMon);
            MonitorNameText.Text = monName;
            _brightnessSupported = supported;
            BrightnessSlider.IsEnabled = supported;
            BrightnessSlider.Opacity = supported ? 1.0 : 0.45;
            BrightnessSlider.Value = curBright;
            BrightnessPctText.Text = supported ? $"{curBright}%" : "N/A";
            BrightnessStatusTag.Text = supported ? "DDC/CI" : "No compatible";
        }
        finally
        {
            _suppressSliderEvents = false;
        }
    }

    private void UpdateDarkModeTile(bool isDark)
    {
        TileDarkMode.Style = (Style)FindResource(isDark ? "ActiveTileButton" : "TileButton");
        DarkModeStatusText.Text = isDark ? "Activado" : "Desactivado";
        DarkModeStatusText.Foreground = isDark ? ActiveSubFg : InactiveSubFg;
    }

    private void ApplyMuteVisual(Border btn, TextBlock icon, bool muted, string mutedGlyph, string activeGlyph, Brush activeBrush)
    {
        icon.Text = muted ? mutedGlyph : activeGlyph;
        icon.Foreground = muted ? MutedFg : activeBrush;
        btn.Style = (Style)FindResource(muted ? "MutedIconBtn" : "SmallIconBtn");
    }

    private void Bluetooth_Click(object sender, MouseButtonEventArgs e)
    {
        Hide();
        Win32.LaunchUri("ms-settings:bluetooth");
    }

    private void Wifi_Click(object sender, MouseButtonEventArgs e)
    {
        Hide();
        Win32.LaunchUri("ms-availablenetworks:");
    }

    private void Hotspot_Click(object sender, MouseButtonEventArgs e)
    {
        Hide();
        Win32.LaunchUri("ms-settings:network-mobilehotspot");
    }

    private void Hdr_Click(object sender, MouseButtonEventArgs e)
    {
        Hide();
        Win32.LaunchUri("ms-settings:display");
    }

    private void DarkMode_Click(object sender, MouseButtonEventArgs e)
    {
        bool nowDark = SystemStatusService.ToggleWindowsDarkMode();
        UpdateDarkModeTile(nowDark);
    }

    private void NightLight_Click(object sender, MouseButtonEventArgs e)
    {
        Hide();
        Win32.LaunchUri("ms-settings:nightlight");
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressSliderEvents || !_brightnessSupported || BrightnessPctText == null) return;
        int val = (int)Math.Round(e.NewValue);
        BrightnessPctText.Text = $"{val}%";
        SystemStatusService.SetMonitorBrightness(_hwnd, val);
    }

    private void SpeakerSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressSliderEvents || SpeakerPctText == null || SpeakerMuteIcon == null || SpeakerMuteBtn == null) return;
        int val = (int)Math.Round(e.NewValue);
        SpeakerPctText.Text = $"{val}%";
        ApplyMuteVisual(SpeakerMuteBtn, SpeakerMuteIcon, val == 0, "\uE74F", "\uE767", SpeakerActiveFg);
        CoreAudio.SetSpeakerVolume(val);
    }

    private void SpeakerMute_Click(object sender, MouseButtonEventArgs e)
    {
        CoreAudio.ToggleSpeakerMute();
        RefreshState();
    }

    private void MicSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressSliderEvents || MicPctText == null || MicMuteIcon == null || MicMuteBtn == null) return;
        int val = (int)Math.Round(e.NewValue);
        MicPctText.Text = $"{val}%";
        ApplyMuteVisual(MicMuteBtn, MicMuteIcon, val == 0, "\uF781", "\uE720", MicActiveFg);
        CoreAudio.SetMicVolume(val);
    }

    private void MicMute_Click(object sender, MouseButtonEventArgs e)
    {
        CoreAudio.ToggleMicMute();
        RefreshState();
    }

    private void Settings_Click(object sender, MouseButtonEventArgs e)
    {
        Hide();
        _openSettings();
    }

    private void Power_Click(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var miLock = new MenuItem { Header = "Bloquear" };
        miLock.Click += (_, _) => { Hide(); Win32.LockWorkStation(); };

        var miSleep = new MenuItem { Header = "Suspender" };
        miSleep.Click += (_, _) => { Hide(); Win32.SetSuspendState(false, false, false); };

        var miRestart = new MenuItem { Header = "Reiniciar equipo" };
        miRestart.Click += (_, _) =>
        {
            Hide();
            Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
        };

        var miShutdown = new MenuItem { Header = "Apagar equipo" };
        miShutdown.Click += (_, _) =>
        {
            Hide();
            Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
        };

        var miExit = new MenuItem { Header = "Salir de SeelenLite (restaurar barra)" };
        miExit.Click += (_, _) => { Hide(); _exitApp(); };

        menu.Items.Add(miLock);
        menu.Items.Add(miSleep);
        menu.Items.Add(new Separator());
        menu.Items.Add(miRestart);
        menu.Items.Add(miShutdown);
        menu.Items.Add(new Separator());
        menu.Items.Add(miExit);

        menu.PlacementTarget = PowerBtn;
        menu.IsOpen = true;
    }
}
