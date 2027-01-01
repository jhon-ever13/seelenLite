using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SeelenLite.Native;
using SeelenLite.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace SeelenLite.Views;

public enum QuickFlyoutMode
{
    Keyboard,
    Bluetooth,
    Network,
    Volume,
    Power,
    Notifications
}

public partial class QuickFlyoutWindow : Window
{
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily UiSemiboldFont = new("Segoe UI Semibold");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI Semibold");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Pre-frozen accent & neutral brushes (zero per-open GC churn)
    private static readonly Brush PeachFg = CreateFrozen(Color.FromRgb(250, 179, 135));
    private static readonly Brush PeachBadgeBg = CreateFrozen(Color.FromArgb(44, 250, 179, 135));
    private static readonly Brush PeachBadgeBorder = CreateFrozen(Color.FromArgb(78, 250, 179, 135));

    private static readonly Brush RoseFg = CreateFrozen(Color.FromRgb(243, 139, 168));
    private static readonly Brush RoseBadgeBg = CreateFrozen(Color.FromArgb(46, 243, 139, 168));
    private static readonly Brush RoseBadgeBorder = CreateFrozen(Color.FromArgb(84, 243, 139, 168));

    private static readonly Brush BlueFg = CreateFrozen(Color.FromRgb(137, 180, 250));
    private static readonly Brush BlueBadgeBg = CreateFrozen(Color.FromArgb(44, 137, 180, 250));
    private static readonly Brush BlueBadgeBorder = CreateFrozen(Color.FromArgb(80, 137, 180, 250));

    private static readonly Brush PeriwinkleFg = CreateFrozen(Color.FromRgb(180, 190, 254));
    private static readonly Brush PeriwinkleBadgeBg = CreateFrozen(Color.FromArgb(44, 180, 190, 254));
    private static readonly Brush PeriwinkleBadgeBorder = CreateFrozen(Color.FromArgb(80, 180, 190, 254));

    private static readonly Brush TealFg = CreateFrozen(Color.FromRgb(148, 226, 213));
    private static readonly Brush TealBadgeBg = CreateFrozen(Color.FromArgb(42, 148, 226, 213));
    private static readonly Brush TealBadgeBorder = CreateFrozen(Color.FromArgb(78, 148, 226, 213));

    private static readonly Brush CyanFg = CreateFrozen(Color.FromRgb(137, 220, 235));
    private static readonly Brush CyanBadgeBg = CreateFrozen(Color.FromArgb(42, 137, 220, 235));
    private static readonly Brush CyanBadgeBorder = CreateFrozen(Color.FromArgb(78, 137, 220, 235));

    private static readonly Brush GreenFg = CreateFrozen(Color.FromRgb(166, 227, 161));
    private static readonly Brush GreenPillBg = CreateFrozen(Color.FromArgb(40, 166, 227, 161));
    private static readonly Brush GreenPillBorder = CreateFrozen(Color.FromArgb(105, 166, 227, 161));

    private static readonly Brush NeutralPillBg = CreateFrozen(Color.FromArgb(82, 30, 39, 59));
    private static readonly Brush NeutralPillBorder = CreateFrozen(Color.FromArgb(44, 255, 255, 255));
    private static readonly Brush NeutralPillFg = CreateFrozen(Color.FromRgb(188, 200, 224));

    private static readonly Brush PrimaryTextFg = CreateFrozen(Color.FromRgb(242, 246, 252));
    private static readonly Brush SecondaryTextFg = CreateFrozen(Color.FromRgb(208, 218, 236));
    private static readonly Brush MutedTextFg = CreateFrozen(Color.FromRgb(142, 157, 184));

    private static readonly CubicEase EaseOut = CreateFrozenEase();
    private static readonly DoubleAnimation OpenFadeAnim = CreateFrozenAnim(0, 1);
    private static readonly DoubleAnimation OpenSlideAnim = CreateFrozenAnim(-4, 0);

    public event Action? PopupHidden;

    private readonly NotificationService? _notifications;
    private QuickFlyoutMode _activeMode = QuickFlyoutMode.Volume;
    private QuickFlyoutMode? _lastClosedMode;
    private DateTime _lastClosedAt = DateTime.MinValue;
    private IntPtr _targetForegroundHwnd;
    private IntPtr _hwnd;
    private bool _suppressEvents = true;
    private bool _isClosing;
    private bool _isProgrammaticHide;

    public bool IsShowingNotifications => IsVisible && _activeMode == QuickFlyoutMode.Notifications;

    public QuickFlyoutWindow(SystemStatusService statusService, NotificationService? notifications = null)
    {
        InitializeComponent();
        _notifications = notifications;
        _ = statusService;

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
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            HideFlyout();
            e.Handled = true;
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_isClosing || _isProgrammaticHide || !IsVisible)
            return;

        _lastClosedAt = DateTime.UtcNow;
        _lastClosedMode = _activeMode;
        HideFlyout();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is true && e.NewValue is false)
        {
            StopAnimations();
            ClearDynamicPanels();
            if (!_isClosing)
                PopupHidden?.Invoke();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        StopAnimations();
        ClearDynamicPanels();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Loaded -= OnLoaded;
        IsVisibleChanged -= OnIsVisibleChanged;
        PopupHidden = null;
        base.OnClosed(e);
    }

    private void HideFlyout()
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

    private void ClearDynamicPanels()
    {
        KeyboardListPanel.Children.Clear();
        BluetoothListPanel.Children.Clear();
        PowerPlansPanel.Children.Clear();
        NotificationsListPanel.Children.Clear();
    }

    public void ToggleFlyout(QuickFlyoutMode mode, double anchorCenterX)
        => ToggleFlyout(mode, anchorCenterX, IntPtr.Zero);

    public void ToggleFlyout(QuickFlyoutMode mode, double anchorCenterX, IntPtr targetForegroundHwnd)
    {
        if (IsVisible)
        {
            if (_activeMode == mode)
            {
                HideFlyout();
                return;
            }

            // Switching directly from one mode to another while already open
            _activeMode = mode;
            _targetForegroundHwnd = targetForegroundHwnd;
            ShowMode(mode, anchorCenterX);
            return;
        }

        // Debounce rapid reopen when user clicks the same top-bar pill to dismiss
        if (_lastClosedMode == mode && (DateTime.UtcNow - _lastClosedAt).TotalMilliseconds < 240)
            return;

        _activeMode = mode;
        _targetForegroundHwnd = targetForegroundHwnd;
        ShowMode(mode, anchorCenterX);
    }

    private void ShowMode(QuickFlyoutMode mode, double anchorCenterX)
    {
        ClearDynamicPanels();
        SwitchVisiblePanel(mode);
        PopulateMode(mode);
        PositionWindow(anchorCenterX);

        StopAnimations();
        Opacity = 0;
        CardTransform.Y = -4;

        if (!IsVisible)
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

    private void PositionWindow(double anchorCenterX)
    {
        double screenWidth = SystemParameters.PrimaryScreenWidth;
        double minLeft = 2;
        double maxLeft = Math.Max(minLeft, screenWidth - Width - 2);
        double desiredLeft = anchorCenterX > 0 ? anchorCenterX - (Width / 2.0) : maxLeft;

        Left = Math.Clamp(desiredLeft, minLeft, maxLeft);
        Top = 42;
    }

    private void SwitchVisiblePanel(QuickFlyoutMode mode)
    {
        PanelKeyboard.Visibility = mode == QuickFlyoutMode.Keyboard ? Visibility.Visible : Visibility.Collapsed;
        PanelBluetooth.Visibility = mode == QuickFlyoutMode.Bluetooth ? Visibility.Visible : Visibility.Collapsed;
        PanelNetwork.Visibility = mode == QuickFlyoutMode.Network ? Visibility.Visible : Visibility.Collapsed;
        PanelVolume.Visibility = mode == QuickFlyoutMode.Volume ? Visibility.Visible : Visibility.Collapsed;
        PanelPower.Visibility = mode == QuickFlyoutMode.Power ? Visibility.Visible : Visibility.Collapsed;
        PanelNotifications.Visibility = mode == QuickFlyoutMode.Notifications ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetHeader(string glyph, string title, Brush iconFg, Brush badgeBg, Brush badgeBorder, string statusText, Brush? statusBg = null, Brush? statusBorder = null, Brush? statusFg = null)
    {
        HeaderIcon.Text = glyph;
        HeaderIcon.Foreground = iconFg;
        HeaderIconBadge.Background = badgeBg;
        HeaderIconBadge.BorderBrush = badgeBorder;
        HeaderTitle.Text = title;

        if (string.IsNullOrEmpty(statusText))
        {
            HeaderBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeaderBadge.Visibility = Visibility.Visible;
            HeaderBadgeText.Text = statusText;
            HeaderBadge.Background = statusBg ?? NeutralPillBg;
            HeaderBadge.BorderBrush = statusBorder ?? NeutralPillBorder;
            HeaderBadgeText.Foreground = statusFg ?? NeutralPillFg;
        }
    }

    private void PopulateMode(QuickFlyoutMode mode)
    {
        switch (mode)
        {
            case QuickFlyoutMode.Keyboard:
                PopulateKeyboard();
                break;
            case QuickFlyoutMode.Bluetooth:
                PopulateBluetooth();
                break;
            case QuickFlyoutMode.Network:
                PopulateNetwork();
                break;
            case QuickFlyoutMode.Volume:
                PopulateVolume();
                break;
            case QuickFlyoutMode.Power:
                PopulatePower();
                break;
            case QuickFlyoutMode.Notifications:
                PopulateNotifications();
                break;
        }
    }

    // =========================================================================
    // 1. KEYBOARD LAYOUTS
    // =========================================================================

    private void PopulateKeyboard(IntPtr selectedOverrideHkl = default)
    {
        var layouts = SystemStatusService.GetInstalledKeyboardLayouts(_targetForegroundHwnd);
        KeyboardListPanel.Children.Clear();

        string activeCode = "ESP";
        if (selectedOverrideHkl != IntPtr.Zero)
        {
            var match = layouts.FirstOrDefault(l => l.Hkl == selectedOverrideHkl);
            if (match != null) activeCode = match.Code;
        }
        else
        {
            var active = layouts.FirstOrDefault(l => l.IsActive);
            if (active != null) activeCode = active.Code;
        }

        SetHeader("\uE765", "Distribución de teclado", PeachFg, PeachBadgeBg, PeachBadgeBorder, activeCode, PeachBadgeBg, PeachBadgeBorder, PeachFg);

        if (layouts.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No se detectaron distribuciones instaladas.",
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedTextFg,
                Margin = new Thickness(4, 8, 4, 8)
            };
            KeyboardListPanel.Children.Add(empty);
            return;
        }

        var normalRowStyle = (Style)FindResource("SelectableRow");
        var activeRowStyle = (Style)FindResource("ActiveSelectableRow");

        for (int i = 0; i < layouts.Count; i++)
        {
            var item = layouts[i];
            bool isActive = selectedOverrideHkl != IntPtr.Zero
                ? item.Hkl == selectedOverrideHkl
                : item.IsActive;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var codePill = new Border
            {
                MinWidth = 40,
                Padding = new Thickness(7, 3, 7, 3),
                CornerRadius = new CornerRadius(7),
                Background = isActive ? PeachBadgeBg : NeutralPillBg,
                BorderBrush = isActive ? PeachBadgeBorder : NeutralPillBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = item.Code,
                    FontFamily = MonoFont,
                    FontWeight = FontWeights.Bold,
                    FontSize = 11,
                    Foreground = isActive ? PeachFg : NeutralPillFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(codePill, 0);

            var nameText = new TextBlock
            {
                Text = item.DisplayName,
                FontFamily = isActive ? UiSemiboldFont : UiFont,
                FontSize = 12.5,
                Foreground = isActive ? PrimaryTextFg : SecondaryTextFg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameText, 1);

            grid.Children.Add(codePill);
            grid.Children.Add(nameText);

            if (isActive)
            {
                var check = new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = IconFont,
                    FontSize = 12.5,
                    Foreground = GreenFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 2, 0)
                };
                Grid.SetColumn(check, 2);
                grid.Children.Add(check);
            }

            var row = new Border
            {
                Style = isActive ? activeRowStyle : normalRowStyle,
                Child = grid
            };
            if (i == layouts.Count - 1)
                row.Margin = new Thickness(0);

            var captured = item;
            row.MouseLeftButtonUp += (_, _) =>
            {
                SystemStatusService.SwitchKeyboardLayout(_targetForegroundHwnd, captured.Hkl);
                PopulateKeyboard(captured.Hkl);
            };

            KeyboardListPanel.Children.Add(row);
        }
    }

    private void OpenLanguageSettings_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-settings:regionlanguage");
    }

    // =========================================================================
    // 2. BLUETOOTH DEVICES
    // =========================================================================

    private void PopulateBluetooth()
    {
        var devices = SystemStatusService.GetBluetoothDevices();
        BluetoothListPanel.Children.Clear();

        int connectedCount = devices.Count(d => d.Connected);
        if (devices.Count == 0)
        {
            SetHeader("\uE702", "Bluetooth", RoseFg, RoseBadgeBg, RoseBadgeBorder, "Sin dispositivos");
            BluetoothScroll.Visibility = Visibility.Collapsed;
            BluetoothEmptyState.Visibility = Visibility.Visible;
            return;
        }

        if (connectedCount > 0)
        {
            string label = connectedCount == 1 ? "1 conectado" : $"{connectedCount} conectados";
            SetHeader("\uE702", "Bluetooth", RoseFg, RoseBadgeBg, RoseBadgeBorder, label, GreenPillBg, GreenPillBorder, GreenFg);
        }
        else
        {
            string label = devices.Count == 1 ? "1 emparejado" : $"{devices.Count} emparejados";
            SetHeader("\uE702", "Bluetooth", RoseFg, RoseBadgeBg, RoseBadgeBorder, label);
        }

        BluetoothEmptyState.Visibility = Visibility.Collapsed;
        BluetoothScroll.Visibility = Visibility.Visible;

        var deviceRowStyle = (Style)FindResource("DeviceRow");

        for (int i = 0; i < devices.Count; i++)
        {
            var dev = devices[i];
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconCircle = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = dev.Connected ? GreenPillBg : RoseBadgeBg,
                BorderBrush = dev.Connected ? GreenPillBorder : RoseBadgeBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "\uE702",
                    FontFamily = IconFont,
                    FontSize = 12.5,
                    Foreground = dev.Connected ? GreenFg : RoseFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconCircle, 0);

            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(new TextBlock
            {
                Text = dev.Name,
                FontFamily = UiSemiboldFont,
                FontSize = 12,
                Foreground = PrimaryTextFg,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string subText;
            if (dev.Connected && dev.BatteryPercent.HasValue)
            {
                subText = string.IsNullOrWhiteSpace(dev.Address)
                    ? "Conectado"
                    : $"Conectado · {dev.Address}";
            }
            else if (!dev.Connected && dev.BatteryPercent.HasValue)
            {
                subText = $"Última batería: {dev.BatteryPercent.Value}%";
            }
            else
            {
                subText = string.IsNullOrWhiteSpace(dev.Address)
                    ? (dev.Connected ? "Dispositivo activo" : "Dispositivo guardado")
                    : dev.Address;
            }

            infoStack.Children.Add(new TextBlock
            {
                Text = subText,
                FontFamily = (!dev.Connected && dev.BatteryPercent.HasValue) ? UiFont : MonoFont,
                FontSize = (!dev.Connected && dev.BatteryPercent.HasValue) ? 10.5 : 10,
                Foreground = MutedTextFg,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(infoStack, 1);

            var badgeContent = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Brush statusBg;
            Brush statusBorder;

            if (dev.Connected && dev.BatteryPercent.HasValue)
            {
                int pct = dev.BatteryPercent.Value;
                Brush batFg = pct <= 20 ? RoseFg : (pct <= 49 ? PeachFg : GreenFg);
                statusBg = pct <= 20 ? RoseBadgeBg : (pct <= 49 ? PeachBadgeBg : GreenPillBg);
                statusBorder = pct <= 20 ? RoseBadgeBorder : (pct <= 49 ? PeachBadgeBorder : GreenPillBorder);

                badgeContent.Children.Add(new TextBlock
                {
                    Text = GetBatteryLevelGlyph(pct),
                    FontFamily = IconFont,
                    FontSize = 12,
                    Foreground = batFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 5, 0)
                });
                badgeContent.Children.Add(new TextBlock
                {
                    Text = $"{pct}%",
                    FontFamily = MonoFont,
                    FontWeight = FontWeights.Bold,
                    FontSize = 11,
                    Foreground = batFg,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else
            {
                statusBg = dev.Connected ? GreenPillBg : NeutralPillBg;
                statusBorder = dev.Connected ? GreenPillBorder : NeutralPillBorder;

                if (dev.Connected)
                {
                    badgeContent.Children.Add(new Ellipse
                    {
                        Width = 5.5,
                        Height = 5.5,
                        Fill = GreenFg,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0)
                    });
                }
                badgeContent.Children.Add(new TextBlock
                {
                    Text = dev.Connected ? "Conectado" : "Emparejado",
                    FontFamily = UiSemiboldFont,
                    FontSize = 10.5,
                    Foreground = dev.Connected ? GreenFg : MutedTextFg,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var statusPill = new Border
            {
                Background = statusBg,
                BorderBrush = statusBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = badgeContent
            };
            Grid.SetColumn(statusPill, 2);

            grid.Children.Add(iconCircle);
            grid.Children.Add(infoStack);
            grid.Children.Add(statusPill);

            var devRow = new Border
            {
                Style = deviceRowStyle,
                Child = grid
            };
            if (i == devices.Count - 1)
                devRow.Margin = new Thickness(0);
            BluetoothListPanel.Children.Add(devRow);
        }
    }

    private static string GetBatteryLevelGlyph(int percent)
    {
        // Segoe MDL2 / Fluent Icons horizontal battery levels E850 (0%) .. E85A (100%)
        int step = Math.Clamp((percent + 5) / 10, 0, 10);
        return char.ConvertFromUtf32(0xE850 + step);
    }

    private void OpenBluetoothSettings_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-settings:bluetooth");
    }

    // =========================================================================
    // 3. NETWORK / WI-FI / ETHERNET
    // =========================================================================

    private void PopulateNetwork()
    {
        var net = SystemStatusService.GetNetworkDetails(forceRefresh: true);

        string glyph = !net.IsConnected ? "\uEB55" : (net.IsWifi ? "\uE701" : "\uE839");

        if (net.IsConnected)
        {
            SetHeader(glyph, "Red e Internet", BlueFg, BlueBadgeBg, BlueBadgeBorder, "Conectado", GreenPillBg, GreenPillBorder, GreenFg);
            NetHeroBadge.Background = BlueBadgeBg;
            NetHeroBadge.BorderBrush = BlueBadgeBorder;
            NetHeroIcon.Foreground = BlueFg;
        }
        else
        {
            SetHeader(glyph, "Red e Internet", RoseFg, RoseBadgeBg, RoseBadgeBorder, "Sin conexión", RoseBadgeBg, RoseBadgeBorder, RoseFg);
            NetHeroBadge.Background = RoseBadgeBg;
            NetHeroBadge.BorderBrush = RoseBadgeBorder;
            NetHeroIcon.Foreground = RoseFg;
        }

        NetHeroIcon.Text = glyph;
        NetAdapterNameText.Text = string.IsNullOrWhiteSpace(net.AdapterName)
            ? (net.IsConnected ? (net.IsWifi ? "Wi-Fi" : "Ethernet") : "Sin conexión")
            : net.AdapterName;

        NetDescriptionText.Text = string.IsNullOrWhiteSpace(net.Description)
            ? (net.IsConnected ? "Adaptador activo" : "No hay adaptadores de red activos")
            : net.Description;

        NetTypeText.Text = !net.IsConnected
            ? "Desconectado"
            : (net.IsWifi ? "Wi-Fi" : "Ethernet");

        if (!net.IsConnected || net.SpeedMbps <= 0)
        {
            NetSpeedText.Text = "—";
        }
        else if (net.SpeedMbps >= 1000 && net.SpeedMbps % 1000 == 0)
        {
            NetSpeedText.Text = $"{net.SpeedMbps / 1000} Gbps";
        }
        else
        {
            NetSpeedText.Text = $"{net.SpeedMbps} Mbps";
        }

        NetIpv4Text.Text = !net.IsConnected || string.IsNullOrWhiteSpace(net.IPv4Address)
            ? "—"
            : net.IPv4Address;
    }

    private void OpenAvailableNetworks_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-availablenetworks:");
    }

    private void OpenNetworkSettings_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-settings:network");
    }

    // =========================================================================
    // 4. VOLUME / AUDIO
    // =========================================================================

    private void PopulateVolume()
    {
        _suppressEvents = true;
        try
        {
            var (spkVol, spkMute) = CoreAudio.GetSpeakerState();
            var (micVol, micMute) = CoreAudio.GetMicState();
            string speakerName = CoreAudio.GetDefaultSpeakerName();
            string micName = CoreAudio.GetDefaultMicName();

            VolSpeakerLabel.Text = string.IsNullOrWhiteSpace(speakerName) ? "Altavoces" : speakerName;
            VolMicLabel.Text = string.IsNullOrWhiteSpace(micName) ? "Micrófono" : micName;

            VolSpeakerSlider.Value = spkVol;
            VolMicSlider.Value = micVol;

            UpdateSpeakerVisuals(spkVol, spkMute);
            UpdateMicVisuals(micVol, micMute);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void UpdateSpeakerVisuals(int vol, bool muted)
    {
        bool effectivelyMuted = muted || vol == 0;
        string glyph = effectivelyMuted ? "\uE74F" : (vol < 35 ? "\uE993" : (vol < 70 ? "\uE994" : "\uE767"));

        VolSpeakerPctText.Text = muted ? "Silenciado" : $"{vol}%";
        VolSpeakerPctText.Foreground = effectivelyMuted ? RoseFg : PeriwinkleFg;

        VolSpeakerMuteIcon.Text = glyph;
        VolSpeakerMuteIcon.Foreground = effectivelyMuted ? RoseFg : PeriwinkleFg;
        VolSpeakerMuteBtn.Style = (Style)FindResource(effectivelyMuted ? "MutedIconBtn" : "SmallIconBtn");

        if (muted)
            SetHeader("\uE74F", "Audio y Volumen", RoseFg, RoseBadgeBg, RoseBadgeBorder, "Silenciado", RoseBadgeBg, RoseBadgeBorder, RoseFg);
        else if (vol == 0)
            SetHeader("\uE74F", "Audio y Volumen", RoseFg, RoseBadgeBg, RoseBadgeBorder, "0%", RoseBadgeBg, RoseBadgeBorder, RoseFg);
        else
            SetHeader(glyph, "Audio y Volumen", PeriwinkleFg, PeriwinkleBadgeBg, PeriwinkleBadgeBorder, $"{vol}%", PeriwinkleBadgeBg, PeriwinkleBadgeBorder, PeriwinkleFg);

        UpdatePresetChips(muted ? 0 : vol);
    }

    private void UpdateMicVisuals(int vol, bool muted)
    {
        bool effectivelyMuted = muted || vol == 0;
        VolMicPctText.Text = muted ? "Silenciado" : $"{vol}%";
        VolMicPctText.Foreground = effectivelyMuted ? RoseFg : CyanFg;

        VolMicMuteIcon.Text = effectivelyMuted ? "\uF781" : "\uE720";
        VolMicMuteIcon.Foreground = effectivelyMuted ? RoseFg : CyanFg;
        VolMicMuteBtn.Style = (Style)FindResource(effectivelyMuted ? "MutedIconBtn" : "SmallIconBtn");
    }

    private void UpdatePresetChips(int activePercent)
    {
        var normal = (Style)FindResource("PresetChip");
        var active = (Style)FindResource("ActivePresetChip");

        Preset0Btn.Style = activePercent == 0 ? active : normal;
        Preset25Btn.Style = activePercent == 25 ? active : normal;
        Preset50Btn.Style = activePercent == 50 ? active : normal;
        Preset75Btn.Style = activePercent == 75 ? active : normal;
        Preset100Btn.Style = activePercent == 100 ? active : normal;
    }

    private void VolSpeakerSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressEvents || VolSpeakerPctText == null || VolSpeakerMuteIcon == null || VolSpeakerMuteBtn == null)
            return;

        int val = (int)Math.Round(e.NewValue);
        CoreAudio.SetSpeakerVolume(val);
        UpdateSpeakerVisuals(val, muted: false);
    }

    private void VolMicSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressEvents || VolMicPctText == null || VolMicMuteIcon == null || VolMicMuteBtn == null)
            return;

        int val = (int)Math.Round(e.NewValue);
        CoreAudio.SetMicVolume(val);
        UpdateMicVisuals(val, muted: false);
    }

    private void VolSpeakerMute_Click(object sender, MouseButtonEventArgs e)
    {
        CoreAudio.ToggleSpeakerMute();
        PopulateVolume();
    }

    private void VolMicMute_Click(object sender, MouseButtonEventArgs e)
    {
        CoreAudio.ToggleMicMute();
        PopulateVolume();
    }

    private void VolumePreset_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border b && b.Tag is string tag && int.TryParse(tag, out int target))
        {
            CoreAudio.SetSpeakerVolume(target);
            PopulateVolume();
        }
    }

    private void OpenSoundMixer_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-settings:apps-volume");
    }

    // =========================================================================
    // 5. POWER / BATTERY & POWER PLANS
    // =========================================================================

    private void PopulatePower()
    {
        var pwr = SystemStatusService.GetPowerDetails();

        if (!pwr.HasBattery)
        {
            SetHeader("\uE83E", "Energía y Batería", TealFg, TealBadgeBg, TealBadgeBorder, "CA", TealBadgeBg, TealBadgeBorder, TealFg);
            PowerHeroIcon.Text = "\uE83E";
            PowerHeroIcon.Foreground = TealFg;
            PowerHeadlineText.Text = "Corriente alterna";
            PowerRemainingText.Text = string.IsNullOrWhiteSpace(pwr.ActivePlanName)
                ? "Alimentación directa"
                : $"Plan: {pwr.ActivePlanName}";
            PowerBigPctText.Text = "CA";
            PowerBigPctText.Foreground = TealFg;
            PowerProgressBar.Value = 100;
            PowerProgressBar.Foreground = TealFg;
        }
        else
        {
            int pct = Math.Clamp(pwr.Percent, 0, 100);
            bool low = !pwr.IsCharging && pct <= 30;
            bool critical = !pwr.IsCharging && pct <= 15;

            Brush accentFg = critical ? RoseFg : (low ? PeachFg : TealFg);
            Brush accentBg = critical ? RoseBadgeBg : (low ? PeachBadgeBg : TealBadgeBg);
            Brush accentBorder = critical ? RoseBadgeBorder : (low ? PeachBadgeBorder : TealBadgeBorder);
            string glyph = pwr.IsCharging ? "\uE83E" : "\uE83F";

            SetHeader(glyph, "Energía y Batería", accentFg, accentBg, accentBorder, $"{pct}%", accentBg, accentBorder, accentFg);
            PowerHeroIcon.Text = glyph;
            PowerHeroIcon.Foreground = accentFg;
            PowerHeadlineText.Text = pwr.IsCharging
                ? (pct >= 100 ? "Batería cargada" : "Cargando batería")
                : "En batería";

            if (pwr.IsCharging)
            {
                PowerRemainingText.Text = pct >= 100 ? "Conectado a corriente" : "Conectado · Cargando";
            }
            else if (pwr.BatteryLifeRemainingMinutes > 0)
            {
                int hrs = pwr.BatteryLifeRemainingMinutes / 60;
                int mins = pwr.BatteryLifeRemainingMinutes % 60;
                PowerRemainingText.Text = hrs > 0
                    ? $"{hrs} h {mins} min restantes"
                    : $"{mins} min restantes";
            }
            else
            {
                PowerRemainingText.Text = $"Plan: {pwr.ActivePlanName}";
            }

            PowerBigPctText.Text = $"{pct}%";
            PowerBigPctText.Foreground = accentFg;
            PowerProgressBar.Value = pct;
            PowerProgressBar.Foreground = accentFg;
        }

        // Power Plans list
        PowerPlansPanel.Children.Clear();
        var normalStyle = (Style)FindResource("SelectableRow");
        var activeStyle = (Style)FindResource("ActiveSelectableRow");

        for (int i = 0; i < pwr.Plans.Count; i++)
        {
            var plan = pwr.Plans[i];
            string lower = plan.Name.ToLowerInvariant();
            string planGlyph;
            Brush planIconFg;
            if (lower.Contains("ahorro") || lower.Contains("saver") || lower.Contains("eco"))
            {
                planGlyph = "\uEC0A";
                planIconFg = GreenFg;
            }
            else if (lower.Contains("alto") || lower.Contains("máximo") || lower.Contains("maximo") || lower.Contains("high") || lower.Contains("ultimate"))
            {
                planGlyph = "\uE945";
                planIconFg = PeachFg;
            }
            else
            {
                planGlyph = "\uEC49";
                planIconFg = BlueFg;
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconTxt = new TextBlock
            {
                Text = planGlyph,
                FontFamily = IconFont,
                FontSize = 13,
                Foreground = planIconFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(iconTxt, 0);

            var nameTxt = new TextBlock
            {
                Text = plan.Name,
                FontFamily = plan.IsActive ? UiSemiboldFont : UiFont,
                FontSize = 12,
                Foreground = plan.IsActive ? PrimaryTextFg : SecondaryTextFg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameTxt, 1);

            grid.Children.Add(iconTxt);
            grid.Children.Add(nameTxt);

            if (plan.IsActive)
            {
                var check = new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = IconFont,
                    FontSize = 12.5,
                    Foreground = GreenFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 2, 0)
                };
                Grid.SetColumn(check, 2);
                grid.Children.Add(check);
            }

            var row = new Border
            {
                Style = plan.IsActive ? activeStyle : normalStyle,
                Child = grid
            };
            if (i == pwr.Plans.Count - 1)
                row.Margin = new Thickness(0);

            var captured = plan;
            row.MouseLeftButtonUp += (_, _) =>
            {
                if (SystemStatusService.SetPowerPlan(captured.SchemeGuid))
                    PopulatePower();
            };

            PowerPlansPanel.Children.Add(row);
        }
    }

    private void PowerLock_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LockWorkStation();
    }

    private void PowerSleep_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.SetSuspendState(false, false, false);
    }

    private void PowerRestart_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    private void PowerShutdown_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    // =========================================================================
    // 6. NOTIFICATIONS (Live Windows Notifications)
    // =========================================================================

    public void RefreshNotificationsIfVisible()
    {
        if (IsShowingNotifications)
            PopulateNotifications();
    }

    private void PopulateNotifications()
    {
        NotificationsListPanel.Children.Clear();
        var items = _notifications?.GetNotifications(forceRefresh: true) ?? new List<AppNotificationItem>();
        _notifications?.MarkAllAsRead();

        if (items.Count == 0)
        {
            SetHeader("\uEA8F", "Notificaciones", CyanFg, CyanBadgeBg, CyanBadgeBorder, "Al día", GreenPillBg, GreenPillBorder, GreenFg);
            NotificationsScroll.Visibility = Visibility.Collapsed;
            NotificationsEmptyState.Visibility = Visibility.Visible;
            ClearNotificationsBtn.Opacity = 0.45;
            return;
        }

        string countLabel = items.Count == 1 ? "1 aviso" : $"{items.Count} avisos";
        SetHeader("\uEA8F", "Notificaciones", CyanFg, CyanBadgeBg, CyanBadgeBorder, countLabel, CyanBadgeBg, CyanBadgeBorder, CyanFg);
        NotificationsEmptyState.Visibility = Visibility.Collapsed;
        NotificationsScroll.Visibility = Visibility.Visible;
        ClearNotificationsBtn.Opacity = 1.0;

        var rowStyle = (Style)FindResource("SelectableRow");
        int maxDisplay = Math.Min(items.Count, 15);

        for (int i = 0; i < maxDisplay; i++)
        {
            var item = items[i];
            var outerStack = new StackPanel();

            // Top meta line: AppName · RelativeTime + Dismiss X button
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var metaPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            metaPanel.Children.Add(new TextBlock
            {
                Text = item.AppName,
                FontFamily = UiSemiboldFont,
                FontSize = 10.5,
                Foreground = CyanFg,
                VerticalAlignment = VerticalAlignment.Center
            });
            metaPanel.Children.Add(new TextBlock
            {
                Text = " · " + NotificationService.FormatRelativeTime(item.ArrivalTime),
                FontFamily = UiFont,
                FontSize = 10,
                Foreground = MutedTextFg,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(metaPanel, 0);
            topGrid.Children.Add(metaPanel);

            var dismissBtn = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = NeutralPillBg,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Descartar notificación",
                Child = new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = IconFont,
                    FontSize = 8.5,
                    Foreground = SecondaryTextFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            long capturedId = item.Id;
            dismissBtn.MouseLeftButtonUp += (_, args) =>
            {
                args.Handled = true;
                _notifications?.DismissNotification(capturedId);
                PopulateNotifications();
            };
            Grid.SetColumn(dismissBtn, 1);
            topGrid.Children.Add(dismissBtn);

            outerStack.Children.Add(topGrid);

            outerStack.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontFamily = UiSemiboldFont,
                FontSize = 12,
                Foreground = PrimaryTextFg,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0)
            });

            if (!string.IsNullOrWhiteSpace(item.Body))
            {
                outerStack.Children.Add(new TextBlock
                {
                    Text = item.Body,
                    FontFamily = UiFont,
                    FontSize = 11,
                    Foreground = SecondaryTextFg,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 32,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            var card = new Border
            {
                Style = rowStyle,
                Padding = new Thickness(10, 8, 10, 8),
                Child = outerStack
            };
            if (i == maxDisplay - 1)
                card.Margin = new Thickness(0);

            var capturedItem = item;
            card.MouseLeftButtonUp += (_, _) =>
            {
                HideFlyout();
                if (!string.IsNullOrWhiteSpace(capturedItem.LaunchUri))
                    Win32.LaunchUri(capturedItem.LaunchUri);
                else
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Win32.SendWinKeyCombo(Win32.VK_N));
            };

            NotificationsListPanel.Children.Add(card);
        }
    }

    private void ClearNotifications_Click(object sender, MouseButtonEventArgs e)
    {
        _notifications?.ClearAll();
        PopulateNotifications();
    }

    private void OpenNotificationCenter_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Win32.SendWinKeyCombo(Win32.VK_N));
    }

    private void OpenFocusSettings_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-settings:quiethours");
    }

    private void OpenNotificationSettings_Click(object sender, MouseButtonEventArgs e)
    {
        HideFlyout();
        Win32.LaunchUri("ms-settings:notifications");
    }
}
