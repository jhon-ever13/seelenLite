using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SeelenLite.Native;
using SeelenLite.Services;

namespace SeelenLite.Views;

/// <summary>
/// Sleek macOS-style notification banner anchored directly below the Top Bar (top-right).
/// Non-activating, zero shaders, pauses auto-dismiss while hovered, and stays Hidden at idle.
/// </summary>
public partial class NotificationBannerWindow : Window
{
    private static readonly CubicEase EaseOut = CreateFrozenEase(EasingMode.EaseOut);
    private static readonly CubicEase EaseIn = CreateFrozenEase(EasingMode.EaseIn);

    private readonly Action _openNotificationsFlyout;
    private readonly DispatcherTimer _autoDismissTimer;
    private AppNotificationItem? _currentItem;
    private IntPtr _hwnd;
    private int _animGen;
    private bool _isClosing;

    public NotificationBannerWindow(Action openNotificationsFlyout)
    {
        InitializeComponent();
        _openNotificationsFlyout = openNotificationsFlyout;

        _autoDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.5) };
        _autoDismissTimer.Tick += (_, _) =>
        {
            _autoDismissTimer.Stop();
            DismissAnimated();
        };

        Loaded += OnLoaded;
    }

    private static CubicEase CreateFrozenEase(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.MakeToolWindow(_hwnd);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        _autoDismissTimer.Stop();
        base.OnClosing(e);
    }

    public void ShowBanner(AppNotificationItem item)
    {
        if (_isClosing) return;

        _animGen++;
        _currentItem = item;
        _autoDismissTimer.Stop();

        AppNameText.Text = item.AppName;
        TimeText.Text = NotificationService.FormatRelativeTime(item.ArrivalTime);
        TitleText.Text = item.Title;
        if (string.IsNullOrWhiteSpace(item.Body))
        {
            BodyText.Text = string.Empty;
            BodyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            BodyText.Text = item.Body;
            BodyText.Visibility = Visibility.Visible;
        }

        Left = SystemParameters.PrimaryScreenWidth - Width - 4;
        Top = 40;

        BeginAnimation(OpacityProperty, null);
        BannerTransform.BeginAnimation(TranslateTransform.YProperty, null);
        Opacity = 0;
        BannerTransform.Y = -10;

        if (!IsVisible)
            Show();

        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32.MakeToolWindow(_hwnd);
        }
        Win32.EnsureTopmost(_hwnd);

        Opacity = 1;
        BannerTransform.Y = 0;

        var dur = TimeSpan.FromMilliseconds(180);
        var fadeIn = new DoubleAnimation(0, 1, dur) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
        var slideIn = new DoubleAnimation(-10, 0, dur) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(fadeIn, 60);
        Timeline.SetDesiredFrameRate(slideIn, 60);
        BeginAnimation(OpacityProperty, fadeIn);
        BannerTransform.BeginAnimation(TranslateTransform.YProperty, slideIn);

        _autoDismissTimer.Start();
    }

    public void DismissImmediate()
    {
        _animGen++;
        _autoDismissTimer.Stop();
        BeginAnimation(OpacityProperty, null);
        BannerTransform.BeginAnimation(TranslateTransform.YProperty, null);
        if (IsVisible)
            Hide();
    }

    private void DismissAnimated()
    {
        if (!IsVisible || _isClosing) return;

        int gen = ++_animGen;
        _autoDismissTimer.Stop();

        var dur = TimeSpan.FromMilliseconds(170);
        var fadeOut = new DoubleAnimation(Opacity, 0, dur) { EasingFunction = EaseIn, FillBehavior = FillBehavior.HoldEnd };
        var slideOut = new DoubleAnimation(0, -8, dur) { EasingFunction = EaseIn, FillBehavior = FillBehavior.HoldEnd };
        Timeline.SetDesiredFrameRate(fadeOut, 60);
        Timeline.SetDesiredFrameRate(slideOut, 60);
        fadeOut.Completed += (_, _) =>
        {
            if (gen == _animGen && !_isClosing && IsVisible)
            {
                BeginAnimation(OpacityProperty, null);
                BannerTransform.BeginAnimation(TranslateTransform.YProperty, null);
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fadeOut);
        BannerTransform.BeginAnimation(TranslateTransform.YProperty, slideOut);
    }

    private void Banner_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _autoDismissTimer.Stop();
    }

    private void Banner_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (IsVisible && !_isClosing)
            _autoDismissTimer.Start();
    }

    private void Close_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        DismissAnimated();
    }

    private void Banner_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var item = _currentItem;
        DismissImmediate();

        if (item != null && !string.IsNullOrWhiteSpace(item.LaunchUri))
        {
            Win32.LaunchUri(item.LaunchUri);
        }
        else
        {
            _openNotificationsFlyout();
        }
    }
}
