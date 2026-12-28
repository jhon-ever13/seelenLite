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
    private static readonly DoubleAnimation OpenFadeAnim = CreateFrozenAnim(0, 1);
    private static readonly DoubleAnimation OpenSlideAnim = CreateFrozenAnim(-4, 0);

    public event Action? PopupHidden;

    private readonly Action _openSettings;
    private readonly Action _exitApp;
    private bool _suppressSliderEvents = true;
    private bool _brightnessSupported;
    private DateTime _lastClosedAt = DateTime.MinValue;
    private IntPtr _hwnd;
    private bool _isClosing;
    private bool _isProgrammaticHide;

    public ControlCenterWindow(Action openSettings, Action exitApp)
    {
        InitializeComponent();
        _openSettings = openSettings;
        _exitApp = exitApp;

        Loaded += OnLoaded;
        IsVisibleChanged += OnIsVisibleChanged;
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

    private static DoubleAnimation CreateFrozenAnim(double from, double to)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop
        };
        Timeline.SetDesiredFrameRate(anim, 30);
        anim.Freeze();
        return anim;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.MakeToolWindow(_hwnd);
        PositionWindow();
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            HidePopup();
            e.Handled = true;
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_isClosing || _isProgrammaticHide || !IsVisible)
            return;

        _lastClosedAt = DateTime.UtcNow;
        HidePopup();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is true && e.NewValue is false)
        {
            StopAnimations();
            if (!_isClosing)
                PopupHidden?.Invoke();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        StopAnimations();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Loaded -= OnLoaded;
        IsVisibleChanged -= OnIsVisibleChanged;
        PopupHidden = null;
        base.OnClosed(e);
    }

    private void HidePopup()
    {
        if (!IsVisible) return;
        _isProgrammaticHide = true;
        try
        {
            Hide();
        }
        finally
        {
            _isProgrammaticHide = false;
        }
    }

    private void StopAnimations()
    {
        BeginAnimation(OpacityProperty, null);
        CardTransform.BeginAnimation(TranslateTransform.YProperty, null);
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
            HidePopup();
            return;
        }

        if ((DateTime.UtcNow - _lastClosedAt).TotalMilliseconds < 240)
            return;

        RefreshState();
        PositionWindow();

        StopAnimations();
        Opacity = 0;
        CardTransform.Y = -4;

        Show();
        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(this).Handle;
        Win32.EnsureTopmost(_hwnd);
        Activate();

        Opacity = 1;
        CardTransform.Y = 0;
        BeginAnimation(OpacityProperty, OpenFadeAnim);
        CardTransform.BeginAnimation(TranslateTransform.YProperty, OpenSlideAnim);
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

            // Live Bluetooth tile status + connected device battery %
            var bt = SystemStatusService.GetBluetoothSummary(forceRefresh: true);
            TileBluetooth.Style = (Style)FindResource(bt.ConnectedCount > 0 ? "ActiveTileButton" : "TileButton");
            if (bt.ConnectedCount > 0)
            {
                BluetoothTileStatusText.Text = bt.PrimaryBatteryPercent.HasValue
                    ? $"{bt.PrimaryDeviceName} · {bt.PrimaryBatteryPercent.Value}%"
                    : bt.PrimaryDeviceName;
                BluetoothTileStatusText.Foreground = ActiveSubFg;
            }
            else
            {
                BluetoothTileStatusText.Text = bt.TotalPairedCount > 0
                    ? $"{bt.TotalPairedCount} emparejados"
                    : "Sin conectar";
                BluetoothTileStatusText.Foreground = InactiveSubFg;
            }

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
        HidePopup();
        Win32.LaunchUri("ms-settings:bluetooth");
    }

    private void Wifi_Click(object sender, MouseButtonEventArgs e)
    {
        HidePopup();
        Win32.LaunchUri("ms-availablenetworks:");
    }

    private void Hotspot_Click(object sender, MouseButtonEventArgs e)
    {
        HidePopup();
        Win32.LaunchUri("ms-settings:network-mobilehotspot");
    }

    private void Hdr_Click(object sender, MouseButtonEventArgs e)
    {
        HidePopup();
        Win32.LaunchUri("ms-settings:display");
    }

    private void DarkMode_Click(object sender, MouseButtonEventArgs e)
    {
        bool nowDark = SystemStatusService.ToggleWindowsDarkMode();
        UpdateDarkModeTile(nowDark);
    }

    private void NightLight_Click(object sender, MouseButtonEventArgs e)
    {
        HidePopup();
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
        HidePopup();
        _openSettings();
    }

    private void Power_Click(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var miLock = new MenuItem { Header = "Bloquear" };
        miLock.Click += (_, _) => { HidePopup(); Win32.LockWorkStation(); };

        var miSleep = new MenuItem { Header = "Suspender" };
        miSleep.Click += (_, _) => { HidePopup(); Win32.SetSuspendState(false, false, false); };

        var miRestart = new MenuItem { Header = "Reiniciar equipo" };
        miRestart.Click += (_, _) =>
        {
            HidePopup();
            Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
        };

        var miShutdown = new MenuItem { Header = "Apagar equipo" };
        miShutdown.Click += (_, _) =>
        {
            HidePopup();
            Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
        };

        var miExit = new MenuItem { Header = "Salir de SeelenLite (restaurar barra)" };
        miExit.Click += (_, _) => { HidePopup(); _exitApp(); };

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
