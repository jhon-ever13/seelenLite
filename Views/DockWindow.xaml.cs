using System.Diagnostics;
using System.Text;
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
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace SeelenLite.Views;

public partial class DockWindow : Window
{
    private sealed class DockItemTag
    {
        public string Name { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public IntPtr Hwnd { get; set; }
        public bool IsPinned { get; set; }
        public bool IsRunning { get; set; }
        public bool IsSpecialStart { get; set; }
        public bool IsRecycleBin { get; set; }
        public ScaleTransform Scale { get; } = new(1, 1);
        public TranslateTransform Lift { get; } = new(0, 0);
        public FrameworkElement? Visual { get; set; }
        public Border? Indicator { get; set; }
    }

    // Frozen shared visual assets (zero brush/font allocations per dock rebuild)
    private static readonly FontFamily SegoeFluentFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly LinearGradientBrush SeparatorBrush = CreateFrozenSeparatorBrush();
    private static readonly LinearGradientBrush SpecialIconBgBrush = CreateFrozenVerticalGradient(
        Color.FromArgb(175, 39, 53, 82), Color.FromArgb(155, 25, 34, 54));
    private static readonly LinearGradientBrush SpecialIconBorderBrush = CreateFrozenVerticalGradient(
        Color.FromArgb(100, 255, 255, 255), Color.FromArgb(38, 255, 255, 255));
    private static readonly SolidColorBrush SpecialIconFgBrush = CreateFrozenBrush(154, 193, 255);
    private static readonly SolidColorBrush ActiveIndicatorBrush = CreateFrozenBrush(137, 180, 250);
    private static readonly SolidColorBrush RunningIndicatorBrush = CreateFrozenBrush(220, 232, 248, 195);
    private static readonly CubicEase EaseOut = CreateFrozenEase(EasingMode.EaseOut);
    private static readonly CubicEase EaseIn = CreateFrozenEase(EasingMode.EaseIn);
    private static readonly TimeSpan HiddenAutoHideInterval = TimeSpan.FromMilliseconds(125);
    private static readonly TimeSpan VisibleAutoHideInterval = TimeSpan.FromMilliseconds(50);

    public bool IsHidden => _isHidden;

    public void BringToFrontIfVisible()
    {
        if (!_isHidden && IsVisible && _hwnd != IntPtr.Zero && !_isClosing)
            Win32.EnsureTopmost(_hwnd);
    }

    private readonly AppSettings _settings;
    private readonly WindowTrackerService _tracker;
    private readonly Action _openSettings;
    private readonly Action _exitApp;

    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _autoHideTimer;
    private readonly List<DockItemTag> _currentItems = new();
    private readonly StringBuilder _sigBuilder = new(256);

    // Stable open-order tracking so windows (e.g. multiple Chrome profiles) NEVER jump positions on focus change
    private readonly Dictionary<IntPtr, long> _windowOrder = new();
    private readonly HashSet<IntPtr> _seenOpenHwnds = new();
    private readonly List<IntPtr> _staleHwnds = new();
    private readonly Dictionary<string, int> _exeWindowCounts = new(StringComparer.OrdinalIgnoreCase);
    private long _nextWindowOrder;

    private IntPtr _hwnd;
    private bool _isHidden;
    private bool _isClosing;
    private bool _isPointerHoveringDock;
    private bool _isContextMenuOpen;
    private int _slideGeneration;
    private long _lastHoverTick = Environment.TickCount64 + 1400;
    private string _lastSignature = string.Empty;
    private double _cachedHoverLabelWidth;

    // Cached display bounds & DPI (refreshed only on Loaded / DisplaySettingsChanged)
    private int _screenLeft;
    private int _screenRight = 1920;
    private int _screenBottom = 1080;
    private double _dpiY = 1.0;
    private int _dockPxHeight = 82;

    public DockWindow(
        AppSettings settings,
        WindowTrackerService tracker,
        Action openSettings,
        Action exitApp)
    {
        InitializeComponent();
        _settings = settings;
        _tracker = tracker;
        _openSettings = openSettings;
        _exitApp = exitApp;

        Loaded += OnLoaded;
        Closing += OnClosing;
        SizeChanged += (_, _) => CenterDockHorizontally();

        // Only runs while Dock is visible (stopped completely when hidden — zero idle EnumWindows!)
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (!_isHidden && !_isClosing)
                RefreshDockItems(force: false);
        };

        // Adaptive zero-alloc cursor poll: 110ms when hidden (~9 Hz), 45ms only while Dock is visible
        _autoHideTimer = new DispatcherTimer { Interval = VisibleAutoHideInterval };
        _autoHideTimer.Tick += (_, _) => UpdateAutoHide();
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

    private static LinearGradientBrush CreateFrozenSeparatorBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(88, 255, 255, 255), 0.35));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(88, 255, 255, 255), 0.65));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
        brush.Freeze();
        return brush;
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

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        RefreshDisplayMetrics();

        ApplySettings();
        UpdateAutoHideTimerInterval();

        if (!_isHidden)
            _refreshTimer.Start();
        _autoHideTimer.Start();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        _slideGeneration++;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _refreshTimer.Stop();
        _autoHideTimer.Stop();
        DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(RefreshDisplayMetrics);
    }

    private void RefreshDisplayMetrics()
    {
        if (_isClosing) return;

        var source = PresentationSource.FromVisual(this);
        _dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? _dpiY;

        Win32.RECT screenRect = Win32.GetPrimaryScreenRect();
        _screenLeft = screenRect.Left;
        _screenRight = screenRect.Right;
        _screenBottom = screenRect.Bottom;

        MaxWidth = SystemParameters.PrimaryScreenWidth;
        Top = SystemParameters.PrimaryScreenHeight - Height;
        CenterDockHorizontally();
        _dockPxHeight = (int)((_settings.DockIconSize + 36) * _dpiY);
    }

    private void CenterDockHorizontally()
    {
        if (_isClosing) return;
        double w = ActualWidth;
        if (double.IsNaN(w) || w <= 0) return;
        double targetLeft = Math.Max(0, (SystemParameters.PrimaryScreenWidth - w) / 2.0);
        if (Math.Abs(Left - targetLeft) > 0.5)
            Left = targetLeft;
    }

    private void UpdateAutoHideTimerInterval()
    {
        TimeSpan desired = (_isHidden || !_settings.DockAutoHide)
            ? HiddenAutoHideInterval
            : VisibleAutoHideInterval;
        if (_autoHideTimer.Interval != desired)
            _autoHideTimer.Interval = desired;
    }

    public void ApplySettings()
    {
        byte topAlpha = (byte)Math.Clamp((int)(_settings.DockOpacity * 255 * 1.05), 88, 245);
        byte botAlpha = (byte)Math.Clamp((int)(_settings.DockOpacity * 255 * 0.94), 78, 236);

        var (topColor, botColor) = _settings.ThemePreset switch
        {
            "MacOSDark" => (Color.FromArgb(topAlpha, 30, 31, 38), Color.FromArgb(botAlpha, 20, 21, 27)),
            "OceanBlue" => (Color.FromArgb(topAlpha, 15, 35, 60), Color.FromArgb(botAlpha, 10, 24, 43)),
            "MinimalMono" => (Color.FromArgb(topAlpha, 22, 22, 26), Color.FromArgb(botAlpha, 14, 14, 17)),
            _ => (Color.FromArgb(topAlpha, 21, 27, 40), Color.FromArgb(botAlpha, 15, 20, 31))
        };

        DockContainer.Background = CreateFrozenVerticalGradient(topColor, botColor);
        _dockPxHeight = (int)((_settings.DockIconSize + 36) * _dpiY);
        _lastSignature = string.Empty;

        if (!_settings.DockAutoHide && _isHidden)
        {
            SlideDock(show: true);
        }
        else if (!_isHidden)
        {
            RefreshDockItems(force: true);
            UpdateLayout();
            CenterDockHorizontally();
        }

        UpdateAutoHideTimerInterval();
    }

    private void UpdateAutoHide()
    {
        if (_isClosing) return;

        // Zero-allocation Win32 cursor query using cached primary monitor bounds
        if (!Win32.GetCursorPos(out Win32.POINT cursor))
            return;

        // Only check/suppress native taskbar when mouse approaches bottom 40px edge
        if (_settings.HideWindowsTaskbar && cursor.Y >= _screenBottom - 40)
            Win32.SuppressWindowsTaskbarIfVisible();

        if (!_settings.DockAutoHide)
        {
            if (_isHidden) SlideDock(show: true);
            return;
        }

        long now = Environment.TickCount64;

        if (_isContextMenuOpen)
        {
            _lastHoverTick = now;
            if (_isHidden) SlideDock(show: true);
            return;
        }

        bool inScreenX = cursor.X >= _screenLeft && cursor.X <= _screenRight;

        // Trigger zone: bottom 8 pixels of screen reveals the Dock (macOS style)
        bool nearBottomEdge = inScreenX && cursor.Y >= _screenBottom - 8;

        // While visible, keep open while cursor is inside the bottom dock band
        bool inOpenDockZone = !_isHidden && inScreenX && cursor.Y >= _screenBottom - _dockPxHeight - 36;

        if (nearBottomEdge || inOpenDockZone || _isPointerHoveringDock)
        {
            _lastHoverTick = now;
            if (_isHidden) SlideDock(show: true);
            return;
        }

        // Smooth grace period before sliding back down
        if (now - _lastHoverTick < 280)
            return;

        // True macOS auto-hide: stays hidden whenever mouse is not at bottom
        if (!_isHidden)
            SlideDock(show: false);
    }

    private void SlideDock(bool show)
    {
        if (_isClosing) return;

        int gen = ++_slideGeneration;
        _isHidden = !show;
        UpdateAutoHideTimerInterval();

        double hiddenY = Height + 28;

        if (show)
        {
            RefreshDockItems(force: false);
            if (!_refreshTimer.IsEnabled)
                _refreshTimer.Start();

            double startY;
            if (!IsVisible)
            {
                DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                DockSlideTransform.Y = hiddenY;
                startY = hiddenY;
                IsHitTestVisible = true;

                // ShowActivated="False" ensures Show() never steals focus from active apps
                Show();
                UpdateLayout();
                CenterDockHorizontally();
            }
            else
            {
                startY = DockSlideTransform.Y;
                IsHitTestVisible = true;
            }

            if (_hwnd == IntPtr.Zero)
                _hwnd = new WindowInteropHelper(this).Handle;
            Win32.EnsureTopmost(_hwnd);

            DockSlideTransform.Y = 0;
            var anim = new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(155))
            {
                EasingFunction = EaseOut,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(anim, 30);
            DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, anim);
        }
        else
        {
            _refreshTimer.Stop();
            _isPointerHoveringDock = false;
            IsHitTestVisible = false;
            HoverLabelBorder.Visibility = Visibility.Collapsed;
            ResetIconTransforms();

            if (!IsVisible)
            {
                DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                DockSlideTransform.Y = hiddenY;
                return;
            }

            double startY = DockSlideTransform.Y;
            DockSlideTransform.Y = hiddenY;

            var anim = new DoubleAnimation(startY, hiddenY, TimeSpan.FromMilliseconds(185))
            {
                EasingFunction = EaseIn,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(anim, 30);
            anim.Completed += (_, _) =>
            {
                // Truly Hide() once slide-down finishes so DWM stops compositing the Dock surface
                if (gen == _slideGeneration && _isHidden && !_isClosing && IsVisible)
                    Hide();
            };
            DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, anim);
        }
    }

    private void RefreshDockItems(bool force)
    {
        var openWindows = _tracker.GetOpenTaskbarWindows();
        bool isRecycleBinFull = SystemStatusService.IsRecycleBinFullCached();

        // Stabilize window positions by first-seen open order (instead of Win32 Z-order)
        // so switching between Chrome profiles or open apps never shuffles icons in the Dock.
        _seenOpenHwnds.Clear();
        _exeWindowCounts.Clear();
        for (int i = 0; i < openWindows.Count; i++)
        {
            var w = openWindows[i];
            _seenOpenHwnds.Add(w.Hwnd);
            if (!_windowOrder.ContainsKey(w.Hwnd))
                _windowOrder[w.Hwnd] = ++_nextWindowOrder;

            if (!string.IsNullOrEmpty(w.ExecutablePath))
            {
                _exeWindowCounts.TryGetValue(w.ExecutablePath, out int cnt);
                _exeWindowCounts[w.ExecutablePath] = cnt + 1;
            }
        }

        if (_windowOrder.Count > _seenOpenHwnds.Count)
        {
            _staleHwnds.Clear();
            foreach (var hwndKey in _windowOrder.Keys)
            {
                if (!_seenOpenHwnds.Contains(hwndKey))
                    _staleHwnds.Add(hwndKey);
            }
            for (int i = 0; i < _staleHwnds.Count; i++)
                _windowOrder.Remove(_staleHwnds[i]);
        }

        openWindows.Sort((a, b) => _windowOrder[a.Hwnd].CompareTo(_windowOrder[b.Hwnd]));

        // Build structure-only signature (excludes IsActive so focus changes update indicator IN-PLACE with zero allocations!)
        _sigBuilder.Clear();
        for (int i = 0; i < _settings.PinnedApps.Count; i++)
        {
            if (i > 0) _sigBuilder.Append(',');
            _sigBuilder.Append(_settings.PinnedApps[i].ExecutablePath);
        }
        _sigBuilder.Append('|');
        IntPtr activeHwnd = IntPtr.Zero;
        for (int i = 0; i < openWindows.Count; i++)
        {
            if (i > 0) _sigBuilder.Append(',');
            var w = openWindows[i];
            _sigBuilder.Append(w.Hwnd);
            if (w.IsActive) activeHwnd = w.Hwnd;
        }
        _sigBuilder.Append('|').Append(_settings.DockIconSize)
                   .Append('|').Append(_settings.ShowRecycleBinInDock ? '1' : '0')
                   .Append('|').Append(isRecycleBinFull ? '1' : '0');

        string sig = _sigBuilder.ToString();

        if (!force && sig == _lastSignature)
        {
            // Zero-allocation in-place active bar update!
            UpdateActiveIndicatorsInPlace(activeHwnd);
            return;
        }

        // Avoid jarring rebuild while user is actively magnifying icons
        if (!force && _isPointerHoveringDock)
            return;

        _lastSignature = sig;
        DockItemsPanel.Children.Clear();
        _currentItems.Clear();

        double size = _settings.DockIconSize;

        // 1. Start / Launcher Button (leftmost)
        AddSpecialButton("Inicio", "\uE71D", isStart: true, size: size);

        // 2. Pinned Apps (always bound to earliest-opened matching window, never stolen by Z-order)
        var matchedHwnds = new HashSet<IntPtr>();
        foreach (var pinned in _settings.PinnedApps)
        {
            WindowInfo? running = null;
            for (int i = 0; i < openWindows.Count; i++)
            {
                var w = openWindows[i];
                if (!matchedHwnds.Contains(w.Hwnd) &&
                    !string.IsNullOrEmpty(w.ExecutablePath) &&
                    w.ExecutablePath.Equals(pinned.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                {
                    running = w;
                    break;
                }
            }

            if (running != null) matchedHwnds.Add(running.Hwnd);

            string displayLabel = pinned.Name;
            if (running != null &&
                !string.IsNullOrEmpty(running.ExecutablePath) &&
                _exeWindowCounts.TryGetValue(running.ExecutablePath, out int sameExeCount) &&
                sameExeCount > 1 &&
                !string.IsNullOrWhiteSpace(running.Title))
            {
                displayLabel = FormatHoverWindowLabel(running.Title);
            }

            var icon = running?.Icon ?? IconHelper.GetIconFromPath(pinned.ExecutablePath);
            AddAppIcon(
                name: displayLabel,
                exePath: pinned.ExecutablePath,
                hwnd: running?.Hwnd ?? IntPtr.Zero,
                icon: icon,
                isPinned: true,
                isRunning: running != null,
                isActive: running?.IsActive == true,
                size: size);
        }

        // 3. Unpinned Running Apps (locked in exact opening order)
        bool addedUnpinnedSep = false;
        for (int i = 0; i < openWindows.Count; i++)
        {
            var win = openWindows[i];
            if (matchedHwnds.Contains(win.Hwnd)) continue;

            if (!addedUnpinnedSep)
            {
                AddSeparator(size);
                addedUnpinnedSep = true;
            }

            string displayLabel = win.AppName;
            if (!string.IsNullOrEmpty(win.ExecutablePath) &&
                _exeWindowCounts.TryGetValue(win.ExecutablePath, out int sameExeCount) &&
                sameExeCount > 1 &&
                !string.IsNullOrWhiteSpace(win.Title))
            {
                displayLabel = FormatHoverWindowLabel(win.Title);
            }

            AddAppIcon(
                name: displayLabel,
                exePath: win.ExecutablePath,
                hwnd: win.Hwnd,
                icon: win.Icon,
                isPinned: false,
                isRunning: true,
                isActive: win.IsActive,
                size: size);
        }

        // 4. Recycle Bin
        if (_settings.ShowRecycleBinInDock)
        {
            AddSeparator(size);
            var rbIcon = IconHelper.GetRecycleBinIcon(isRecycleBinFull);
            var tag = new DockItemTag
            {
                Name = "Papelera de reciclaje",
                IsRecycleBin = true
            };
            AddVisualItem(tag, rbIcon, rbIcon == null ? "\uE74D" : null, isRunning: false, isActive: false, size: size);
        }
    }

    private void UpdateActiveIndicatorsInPlace(IntPtr activeHwnd)
    {
        for (int i = 0; i < _currentItems.Count; i++)
        {
            var item = _currentItems[i];
            if (!item.IsRunning || item.Indicator == null) continue;

            bool isActive = activeHwnd != IntPtr.Zero && item.Hwnd == activeHwnd;
            double targetW = isActive ? 14 : 4.5;
            if (Math.Abs(item.Indicator.Width - targetW) > 0.1)
            {
                item.Indicator.Width = targetW;
                item.Indicator.Height = isActive ? 3.5 : 4.5;
                item.Indicator.CornerRadius = new CornerRadius(isActive ? 1.75 : 2.25);
                item.Indicator.Background = isActive ? ActiveIndicatorBrush : RunningIndicatorBrush;
            }
        }
    }

    private static string FormatHoverWindowLabel(string title)
    {
        string trimmed = title.Trim();
        return trimmed.Length <= 34 ? trimmed : trimmed[..33].TrimEnd() + "…";
    }

    private void AddSeparator(double size)
    {
        var sep = new Rectangle
        {
            Width = 1,
            Height = size * 0.64,
            Fill = SeparatorBrush,
            Margin = new Thickness(7, 0, 7, 9),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        DockItemsPanel.Children.Add(sep);
    }

    private void AddSpecialButton(string name, string glyph, bool isStart, double size)
    {
        var tag = new DockItemTag
        {
            Name = name,
            IsSpecialStart = isStart
        };
        AddVisualItem(tag, null, glyph, isRunning: false, isActive: false, size: size);
    }

    private void AddAppIcon(string name, string exePath, IntPtr hwnd, ImageSource? icon, bool isPinned, bool isRunning, bool isActive, double size)
    {
        var tag = new DockItemTag
        {
            Name = name,
            ExecutablePath = exePath,
            Hwnd = hwnd,
            IsPinned = isPinned
        };
        AddVisualItem(tag, icon, null, isRunning, isActive, size);
    }

    private void AddVisualItem(DockItemTag tag, ImageSource? icon, string? glyph, bool isRunning, bool isActive, double size)
    {
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(tag.Scale);
        transformGroup.Children.Add(tag.Lift);

        var container = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(4.5, 0, 4.5, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = transformGroup,
            Tag = tag
        };

        var iconFrame = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.25),
            Background = glyph != null ? SpecialIconBgBrush : Brushes.Transparent,
            BorderBrush = glyph != null ? SpecialIconBorderBrush : Brushes.Transparent,
            BorderThickness = glyph != null ? new Thickness(1) : new Thickness(0)
        };

        if (icon != null)
        {
            var img = new Image
            {
                Source = icon,
                Width = size * 0.88,
                Height = size * 0.88,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            iconFrame.Child = img;
        }
        else
        {
            iconFrame.Child = new TextBlock
            {
                Text = glyph ?? "\uE71D",
                FontFamily = SegoeFluentFont,
                FontSize = size * 0.45,
                Foreground = SpecialIconFgBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        // Crisp macOS/Seelen running dot or active pill indicator
        var indicator = new Border
        {
            Width = isActive ? 14 : 4.5,
            Height = isActive ? 3.5 : 4.5,
            CornerRadius = new CornerRadius(isActive ? 1.75 : 2.25),
            Margin = new Thickness(0, 4.5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = isRunning
                ? (isActive ? ActiveIndicatorBrush : RunningIndicatorBrush)
                : Brushes.Transparent
        };

        container.Children.Add(iconFrame);
        container.Children.Add(indicator);

        container.MouseLeftButtonUp += DockItem_LeftClick;
        container.MouseRightButtonUp += DockItem_RightClick;

        tag.IsRunning = isRunning;
        tag.Indicator = indicator;
        tag.Visual = container;
        _currentItems.Add(tag);
        DockItemsPanel.Children.Add(container);
    }

    // --- macOS Magnification Effect ---
    private void DockContainer_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerHoveringDock = true;
        _lastHoverTick = Environment.TickCount64;

        Point mousePos = e.GetPosition(DockItemsPanel);
        double maxZoom = Math.Max(1.0, _settings.DockMagnification);
        double radius = _settings.DockIconSize * 2.6;

        DockItemTag? closest = null;
        double closestDist = double.MaxValue;

        for (int i = 0; i < _currentItems.Count; i++)
        {
            var item = _currentItems[i];
            if (item.Visual == null) continue;
            Point center = item.Visual.TranslatePoint(new Point(item.Visual.ActualWidth / 2.0, item.Visual.ActualHeight / 2.0), DockItemsPanel);
            double dist = Math.Abs(mousePos.X - center.X);

            if (dist < closestDist)
            {
                closestDist = dist;
                closest = item;
            }

            if (dist < radius && maxZoom > 1.01)
            {
                double t = Math.Cos((dist / radius) * (Math.PI / 2.0));
                double scale = 1.0 + (maxZoom - 1.0) * (t * t);
                item.Scale.ScaleX = scale;
                item.Scale.ScaleY = scale;
                item.Lift.Y = -(scale - 1.0) * 14.0;
            }
            else
            {
                item.Scale.ScaleX = 1.0;
                item.Scale.ScaleY = 1.0;
                item.Lift.Y = 0.0;
            }
        }

        if (closest != null && closestDist < _settings.DockIconSize * 0.78 && closest.Visual != null)
        {
            bool needsMeasure = false;

            if (HoverLabelText.Text != closest.Name)
            {
                HoverLabelText.Text = closest.Name;
                needsMeasure = true;
            }

            if (HoverLabelBorder.Visibility != Visibility.Visible)
            {
                HoverLabelBorder.Visibility = Visibility.Visible;
                needsMeasure = true;
            }

            if (needsMeasure || _cachedHoverLabelWidth <= 0)
            {
                HoverLabelBorder.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                _cachedHoverLabelWidth = HoverLabelBorder.DesiredSize.Width;
            }

            Point itemPos = closest.Visual.TranslatePoint(new Point(closest.Visual.ActualWidth / 2.0, 0), DockContainer);
            double labelWidth = _cachedHoverLabelWidth > 0 ? _cachedHoverLabelWidth : HoverLabelBorder.ActualWidth;
            double maxX = Math.Max(0, DockContainer.ActualWidth + 7.0 - labelWidth);
            double labelX = Math.Clamp(itemPos.X + 3.5 - (labelWidth / 2.0), 0, maxX);
            HoverLabelTransform.X = labelX;
        }
        else
        {
            HoverLabelBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void ResetIconTransforms()
    {
        for (int i = 0; i < _currentItems.Count; i++)
        {
            var item = _currentItems[i];
            item.Scale.ScaleX = 1.0;
            item.Scale.ScaleY = 1.0;
            item.Lift.Y = 0.0;
        }
    }

    private void DockContainer_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerHoveringDock = false;
        _lastHoverTick = Environment.TickCount64;
        HoverLabelBorder.Visibility = Visibility.Collapsed;
        ResetIconTransforms();
    }

    // --- Click Handlers ---
    private void DockItem_LeftClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement fe || fe.Tag is not DockItemTag tag) return;

        if (tag.IsSpecialStart)
        {
            Win32.SendWinKeyOnly();
            return;
        }

        if (tag.IsRecycleBin)
        {
            Win32.LaunchUri("shell:RecycleBinFolder");
            return;
        }

        if (tag.Hwnd != IntPtr.Zero && Win32.IsWindowVisible(tag.Hwnd))
        {
            if (Win32.GetForegroundWindow() == tag.Hwnd && !Win32.IsIconic(tag.Hwnd))
            {
                Win32.MinimizeWindow(tag.Hwnd);
            }
            else
            {
                Win32.ActivateWindow(tag.Hwnd);
            }
            return;
        }

        if (!string.IsNullOrEmpty(tag.ExecutablePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = tag.ExecutablePath,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private void DockItem_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement fe || fe.Tag is not DockItemTag tag) return;

        var menu = new ContextMenu();

        if (!tag.IsSpecialStart && !tag.IsRecycleBin && !string.IsNullOrEmpty(tag.ExecutablePath))
        {
            var miNew = new MenuItem { Header = $"Abrir {tag.Name}" };
            miNew.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(tag.ExecutablePath) { UseShellExecute = true }); } catch { }
            };
            menu.Items.Add(miNew);

            if (tag.IsPinned)
            {
                var miUnpin = new MenuItem { Header = "Desanclar del Dock" };
                miUnpin.Click += (_, _) =>
                {
                    _settings.PinnedApps.RemoveAll(a => a.ExecutablePath.Equals(tag.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    _settings.Save();
                    RefreshDockItems(force: true);
                };
                menu.Items.Add(miUnpin);
            }
            else
            {
                var miPin = new MenuItem { Header = "Anclar al Dock" };
                miPin.Click += (_, _) =>
                {
                    _settings.PinnedApps.Add(new PinnedApp { Name = tag.Name, ExecutablePath = tag.ExecutablePath });
                    _settings.Save();
                    RefreshDockItems(force: true);
                };
                menu.Items.Add(miPin);
            }
        }

        if (tag.Hwnd != IntPtr.Zero)
        {
            var miClose = new MenuItem { Header = "Cerrar ventana" };
            miClose.Click += (_, _) => Win32.CloseWindow(tag.Hwnd);
            menu.Items.Add(miClose);
        }

        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());

        var miSettings = new MenuItem { Header = "Personalizar SeelenLite..." };
        miSettings.Click += (_, _) => _openSettings();
        menu.Items.Add(miSettings);

        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) => { _isContextMenuOpen = false; _lastHoverTick = Environment.TickCount64; };
        menu.PlacementTarget = fe;
        menu.IsOpen = true;
    }

    private void DockContainer_RightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var miSettings = new MenuItem { Header = "Personalizar SeelenLite..." };
        miSettings.Click += (_, _) => _openSettings();

        var miExit = new MenuItem { Header = "Salir de SeelenLite (restaurar barra)" };
        miExit.Click += (_, _) => _exitApp();

        menu.Items.Add(miSettings);
        menu.Items.Add(new Separator());
        menu.Items.Add(miExit);

        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) => { _isContextMenuOpen = false; _lastHoverTick = Environment.TickCount64; };
        menu.PlacementTarget = DockContainer;
        menu.IsOpen = true;
    }
}
