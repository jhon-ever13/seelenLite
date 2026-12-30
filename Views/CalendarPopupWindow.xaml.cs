using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SeelenLite.Models;
using SeelenLite.Native;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace SeelenLite.Views;

public partial class CalendarPopupWindow : Window
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _tickTimer;
    private static readonly CultureInfo EsCulture = new("es-ES");
    private static readonly FontFamily DayFontFamily = new("Segoe UI");

    // Pre-frozen brushes to keep GC allocations at zero during hover & month switching
    private static readonly Brush TodayBgBrush = CreateFrozenGradient(
        Color.FromRgb(149, 192, 255), Color.FromRgb(116, 165, 248));
    private static readonly Brush TodayBorderBrush = CreateFrozenSolid(Color.FromArgb(165, 200, 224, 255));
    private static readonly Brush TodayFgBrush = CreateFrozenSolid(Color.FromRgb(14, 19, 32));

    private static readonly Brush SelectedBgBrush = CreateFrozenSolid(Color.FromArgb(72, 203, 166, 247));
    private static readonly Brush SelectedBorderBrush = CreateFrozenSolid(Color.FromArgb(160, 203, 166, 247));

    private static readonly Brush HoverBgBrush = CreateFrozenSolid(Color.FromArgb(95, 58, 72, 102));
    private static readonly Brush HoverBorderBrush = CreateFrozenSolid(Color.FromArgb(65, 255, 255, 255));

    private static readonly Brush CurrentMonthFgBrush = CreateFrozenSolid(Color.FromRgb(236, 241, 252));
    private static readonly Brush WeekendFgBrush = CreateFrozenSolid(Color.FromRgb(210, 198, 238));
    private static readonly Brush OtherMonthFgBrush = CreateFrozenSolid(Color.FromArgb(92, 158, 168, 196));

    private static readonly CubicEase EaseOut = CreateFrozenEase();
    private static readonly DoubleAnimation OpenFadeAnim = CreateFrozenAnim(0, 1);
    private static readonly DoubleAnimation OpenSlideAnim = CreateFrozenAnim(-4, 0);

    public event Action? PopupHidden;

    private readonly Border[] _dayCells = new Border[42];
    private readonly TextBlock[] _dayLabels = new TextBlock[42];
    private readonly DateTime[] _cellDates = new DateTime[42];

    private DateTime _displayMonth;
    private DateTime _selectedDate;
    private DateTime _lastHeaderDate = DateTime.MinValue;
    private DateTime _lastClosedAt = DateTime.MinValue;
    private double _lastAnchorCenterX;
    private IntPtr _hwnd;
    private bool _isClosing;
    private bool _isProgrammaticHide;

    public CalendarPopupWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _displayMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _selectedDate = DateTime.Today;

        InitializeCalendarCells();

        _tickTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _tickTimer.Tick += OnTickTimer;

        Loaded += OnLoaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private static SolidColorBrush CreateFrozenSolid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenGradient(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
        brush.Freeze();
        return brush;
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

    private void OnTickTimer(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _tickTimer.Stop();
            return;
        }
        UpdateClockHeader();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.MakeToolWindow(_hwnd);
        PositionWindow(_lastAnchorCenterX);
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
            _tickTimer.Stop();
            StopAnimations();
            if (!_isClosing)
                PopupHidden?.Invoke();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        _tickTimer.Stop();
        StopAnimations();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _tickTimer.Stop();
        _tickTimer.Tick -= OnTickTimer;
        Loaded -= OnLoaded;
        IsVisibleChanged -= OnIsVisibleChanged;
        DaysGrid.Children.Clear();
        Array.Clear(_dayCells);
        Array.Clear(_dayLabels);
        PopupHidden = null;
        base.OnClosed(e);
    }

    private void HidePopup()
    {
        _tickTimer.Stop();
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

    private void PositionWindow(double anchorCenterX = 0)
    {
        double screenWidth = SystemParameters.PrimaryScreenWidth;
        double minLeft = 4;
        double maxLeft = Math.Max(minLeft, screenWidth - Width - 4);
        double desiredLeft = anchorCenterX > 0
            ? anchorCenterX - (Width / 2.0)
            : maxLeft;

        Left = Math.Clamp(desiredLeft, minLeft, maxLeft);
        Top = 42;
    }

    public void TogglePopup() => TogglePopup(_lastAnchorCenterX);

    public void TogglePopup(double anchorCenterX)
    {
        if (IsVisible)
        {
            HidePopup();
            return;
        }

        // Prevent immediate reopen when user clicked clock pill to dismiss
        if ((DateTime.UtcNow - _lastClosedAt).TotalMilliseconds < 240)
            return;

        _lastAnchorCenterX = anchorCenterX;
        _displayMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _selectedDate = DateTime.Today;
        _lastHeaderDate = DateTime.MinValue;
        UpdateClockHeader();
        UpdateCalendarGrid();
        PositionWindow(anchorCenterX);

        StopAnimations();
        Opacity = 0;
        CardTransform.Y = -4;

        Show();
        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(this).Handle;
        Win32.EnsureTopmost(_hwnd);
        Activate();
        _tickTimer.Start();

        Opacity = 1;
        CardTransform.Y = 0;
        BeginAnimation(OpacityProperty, OpenFadeAnim);
        CardTransform.BeginAnimation(TranslateTransform.YProperty, OpenSlideAnim);
    }

    private void InitializeCalendarCells()
    {
        DaysGrid.Children.Clear();
        for (int i = 0; i < 42; i++)
        {
            int index = i;
            var txt = new TextBlock
            {
                FontFamily = DayFontFamily,
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var cell = new Border
            {
                Width = 36,
                Height = 33,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(1.5),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = txt
            };

            cell.MouseEnter += (_, _) => OnCellHover(index, true);
            cell.MouseLeave += (_, _) => OnCellHover(index, false);
            cell.MouseLeftButtonUp += (_, _) => OnCellClick(index);

            _dayCells[i] = cell;
            _dayLabels[i] = txt;
            DaysGrid.Children.Add(cell);
        }
    }

    private void OnCellHover(int index, bool entering)
    {
        DateTime cellDate = _cellDates[index];
        if (cellDate == DateTime.Today || cellDate == _selectedDate)
            return;

        _dayCells[index].Background = entering ? HoverBgBrush : Brushes.Transparent;
        _dayCells[index].BorderBrush = entering ? HoverBorderBrush : Brushes.Transparent;
    }

    private void OnCellClick(int index)
    {
        DateTime clicked = _cellDates[index];
        _selectedDate = clicked;
        if (clicked.Month != _displayMonth.Month || clicked.Year != _displayMonth.Year)
            _displayMonth = new DateTime(clicked.Year, clicked.Month, 1);
        UpdateCalendarGrid();
    }

    private void UpdateClockHeader()
    {
        var now = DateTime.Now;
        if (_settings.Use24HourClock)
        {
            BigTimeText.Text = now.ToString("HH:mm", EsCulture);
            BigSecondsText.Text = now.ToString(":ss", EsCulture);
        }
        else
        {
            BigTimeText.Text = now.ToString("hh:mm", EsCulture);
            string suffix = now.Hour >= 12 ? "PM" : "AM";
            BigSecondsText.Text = $":{now:ss} {suffix}";
        }

        if (now.Date != _lastHeaderDate)
        {
            _lastHeaderDate = now.Date;
            string fullDate = now.ToString("dddd, d 'de' MMMM 'de' yyyy", EsCulture);
            FullDateText.Text = char.ToUpper(fullDate[0], EsCulture) + fullDate[1..];

            int week = ISOWeek.GetWeekOfYear(now);
            WeekBadgeText.Text = $"Sem {week}";
        }
    }

    private void UpdateCalendarGrid()
    {
        string monthName = _displayMonth.ToString("MMMM yyyy", EsCulture);
        MonthYearText.Text = char.ToUpper(monthName[0], EsCulture) + monthName[1..];

        // Monday = 0 ... Sunday = 6
        int firstOffset = ((int)_displayMonth.DayOfWeek + 6) % 7;
        DateTime startDate = _displayMonth.AddDays(-firstOffset);
        DateTime today = DateTime.Today;

        for (int i = 0; i < 42; i++)
        {
            DateTime cellDate = startDate.AddDays(i);
            _cellDates[i] = cellDate;

            bool isCurrentMonth = cellDate.Month == _displayMonth.Month;
            bool isToday = cellDate == today;
            bool isSelected = cellDate == _selectedDate;
            bool isWeekend = cellDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

            Border cell = _dayCells[i];
            TextBlock txt = _dayLabels[i];

            txt.Text = cellDate.Day.ToString();
            txt.FontWeight = isToday ? FontWeights.Bold : (isSelected ? FontWeights.SemiBold : FontWeights.Medium);

            if (isToday)
            {
                cell.Background = TodayBgBrush;
                cell.BorderBrush = TodayBorderBrush;
                txt.Foreground = TodayFgBrush;
            }
            else if (isSelected)
            {
                cell.Background = SelectedBgBrush;
                cell.BorderBrush = SelectedBorderBrush;
                txt.Foreground = CurrentMonthFgBrush;
            }
            else
            {
                cell.Background = Brushes.Transparent;
                cell.BorderBrush = Brushes.Transparent;
                txt.Foreground = isCurrentMonth
                    ? (isWeekend ? WeekendFgBrush : CurrentMonthFgBrush)
                    : OtherMonthFgBrush;
            }
        }

        UpdateSelectedFooter(today);
    }

    private void UpdateSelectedFooter(DateTime today)
    {
        int diff = (_selectedDate - today).Days;
        string shortDate = _selectedDate.ToString("ddd d MMM yyyy", EsCulture);
        shortDate = char.ToUpper(shortDate[0], EsCulture) + shortDate[1..];

        SelectedInfoText.Text = diff switch
        {
            0 => $"Hoy · Día {today.DayOfYear} del año",
            1 => $"Mañana · {shortDate}",
            -1 => $"Ayer · {shortDate}",
            > 1 => $"En {diff} días · {shortDate}",
            _ => $"Hace {-diff} días · {shortDate}"
        };
    }

    private void PrevMonth_Click(object sender, MouseButtonEventArgs e)
    {
        _displayMonth = _displayMonth.AddMonths(-1);
        UpdateCalendarGrid();
    }

    private void NextMonth_Click(object sender, MouseButtonEventArgs e)
    {
        _displayMonth = _displayMonth.AddMonths(1);
        UpdateCalendarGrid();
    }

    private void Today_Click(object sender, MouseButtonEventArgs e)
    {
        _displayMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _selectedDate = DateTime.Today;
        UpdateCalendarGrid();
    }
}
