using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SeelenLite.Models;
using SeelenLite.Native;
using SeelenLite.Services;
using SeelenLite.Views;
using Application = System.Windows.Application;

namespace SeelenLite;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private AppSettings _settings = null!;
    private WindowTrackerService _tracker = null!;
    private SystemStatusService _statusService = null!;
    private WindowManagerService _windowManager = null!;
    private NotificationService _notifications = null!;

    private TopBarWindow? _topBar;
    private DockWindow? _dock;
    private NotificationBannerWindow? _notificationBanner;
    private CalendarPopupWindow? _calendarPopup;
    private ControlCenterWindow? _controlCenter;
    private QuickFlyoutWindow? _quickFlyout;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _popupReclaimTimer;
    private DispatcherTimer? _idleMemoryTrimTimer;
    private int _originalTaskbarState;
    private bool _taskbarStateModified;

    private const long IdleTrimThresholdBytes = 24L * 1024 * 1024; // Trim gently only if WorkingSet > 24 MB

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "SeelenLite_SingleInstance_Mutex", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            LogError(args.ExceptionObject?.ToString());
            RestoreSystemState();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            LogError(args.Exception.ToString());
            args.Handled = true;
        };
        SessionEnding += (_, _) => RestoreSystemState();

        bool isWindowsBoot = e.Args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));

        try
        {
            // During Windows boot, Explorer's Shell_TrayWnd may not exist yet.
            // Wait safely until the desktop shell is ready before hiding taskbar / registering AppBar.
            if (isWindowsBoot || !Win32.IsShellReady())
            {
                for (int i = 0; i < 40 && !Win32.IsShellReady(); i++)
                    await Task.Delay(400);

                if (isWindowsBoot)
                    await Task.Delay(1500);
            }

            _settings = AppSettings.Load();
            _tracker = new WindowTrackerService();
            _statusService = new SystemStatusService();
            _windowManager = new WindowManagerService();
            _notifications = new NotificationService(_settings);
            _notifications.NewNotificationArrived += OnNewNotificationArrived;

            _originalTaskbarState = Win32.GetTaskbarState();

            // Popups (_calendarPopup, _controlCenter, _quickFlyout, _settingsWindow)
            // are lazy-created on first click to minimize startup RAM usage.
            _topBar = new TopBarWindow(
                _settings,
                _tracker,
                _statusService,
                _windowManager,
                _notifications,
                ToggleCalendar,
                ToggleControlCenter,
                ToggleQuickFlyout,
                OpenSettings,
                ExitApplication);
            _topBar.SetExplorerRestartCallback(OnExplorerRestarted);

            _dock = new DockWindow(_settings, _tracker, OpenSettings, ExitApplication);

            // Set taskbar to auto-hide + hidden BEFORE registering TopBar AppBar so Explorer
            // natively computes WorkArea = (0, 38, 1920, 1080) with zero bottom gap.
            if (_settings.HideWindowsTaskbar)
            {
                Win32.SetTaskbarAutoHide(true);
                _taskbarStateModified = true;
                Win32.SetWindowsTaskbarVisible(false);
            }

            _topBar.Show();
            _dock.Show();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            // Auto-reclaim idle popup windows after 45s of all popups remaining hidden
            _popupReclaimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
            _popupReclaimTimer.Tick += (_, _) => ReclaimIdlePopups();

            // Periodic low-priority WorkingSet trim when completely idle (keeps Task Manager RAM ~12-25 MB)
            _idleMemoryTrimTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(60)
            };
            _idleMemoryTrimTimer.Tick += (_, _) =>
            {
                if (!IsAnyPopupVisible() &&
                    (_settingsWindow == null || !_settingsWindow.IsVisible) &&
                    (_dock == null || _dock.IsHidden) &&
                    Environment.WorkingSet > IdleTrimThresholdBytes)
                {
                    Win32.TrimWorkingSetLightweight();
                }
            };
            _idleMemoryTrimTimer.Start();

            // Enable Windows 11 Efficiency Mode (EcoQoS + Ignore high-res timer) & gently trim startup RAM
            Win32.EnableProcessEfficiencyMode();

            var initTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(isWindowsBoot ? 4 : 2) };
            initTimer.Tick += (_, _) =>
            {
                initTimer.Stop();
                if (_settings.HideWindowsTaskbar)
                {
                    Win32.SetTaskbarAutoHide(true);
                    Win32.SetWindowsTaskbarVisible(false);
                    if (isWindowsBoot)
                        _topBar?.ReassertTopBar();
                }
                Win32.TrimMemory();
            };
            initTimer.Start();
        }
        catch (Exception ex)
        {
            LogError($"Startup failure: {ex}");
            RestoreSystemState();
            System.Windows.MessageBox.Show(
                $"Error al iniciar SeelenLite:\n{ex.Message}",
                "SeelenLite",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    private async void OnExplorerRestarted()
    {
        try
        {
            await Task.Delay(900);
            if (_settings.HideWindowsTaskbar)
            {
                Win32.SetTaskbarAutoHide(true);
                _taskbarStateModified = true;
                Win32.SetWindowsTaskbarVisible(false);
            }
            _topBar?.ReassertTopBar();
        }
        catch { }
    }

    private async void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        try
        {
            await Task.Delay(1500);
            Dispatcher.Invoke(() =>
            {
                if (_settings.HideWindowsTaskbar)
                {
                    Win32.SetTaskbarAutoHide(true);
                    Win32.SetWindowsTaskbarVisible(false);
                }
                _topBar?.ReassertTopBar();
            });
        }
        catch { }
    }

    private bool IsAnyPopupVisible() =>
        _calendarPopup?.IsVisible == true ||
        _controlCenter?.IsVisible == true ||
        _quickFlyout?.IsVisible == true;

    private bool HasAnyPopupInstance() =>
        _calendarPopup != null ||
        _controlCenter != null ||
        _quickFlyout != null;

    private void OnAnyPopupHidden()
    {
        SyncPopupReclaimTimer();
    }

    private void SyncPopupReclaimTimer()
    {
        if (_popupReclaimTimer == null) return;

        if (IsAnyPopupVisible() || !HasAnyPopupInstance())
        {
            _popupReclaimTimer.Stop();
            return;
        }

        // Reset the 45-second idle countdown cleanly whenever all popups are hidden
        _popupReclaimTimer.Stop();
        _popupReclaimTimer.Start();
    }

    private void ReclaimIdlePopups()
    {
        _popupReclaimTimer?.Stop();

        // Never close a popup if any popup is currently visible
        if (IsAnyPopupVisible())
            return;

        bool reclaimedAny = false;

        if (_calendarPopup != null && !_calendarPopup.IsVisible)
        {
            var win = _calendarPopup;
            win.PopupHidden -= OnAnyPopupHidden;
            _calendarPopup = null;
            win.Close();
            reclaimedAny = true;
        }

        if (_controlCenter != null && !_controlCenter.IsVisible)
        {
            var win = _controlCenter;
            win.PopupHidden -= OnAnyPopupHidden;
            _controlCenter = null;
            win.Close();
            reclaimedAny = true;
        }

        if (_quickFlyout != null && !_quickFlyout.IsVisible)
        {
            var win = _quickFlyout;
            win.PopupHidden -= OnAnyPopupHidden;
            _quickFlyout = null;
            win.Close();
            reclaimedAny = true;
        }

        if (reclaimedAny)
        {
            Win32.TrimMemory();
        }
    }

    private void OnNewNotificationArrived(AppNotificationItem item)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_settings.RedirectToastsToTopBar || !_settings.ShowNotifications)
                return;

            // If Notifications flyout is already open, refresh it silently instead of popping a banner over it
            if (_quickFlyout?.IsVisible == true && _quickFlyout.IsShowingNotifications)
            {
                _quickFlyout.RefreshNotificationsIfVisible();
                return;
            }

            _notificationBanner ??= new NotificationBannerWindow(() => _topBar?.OpenNotificationsFlyout());
            _notificationBanner.ShowBanner(item);
        });
    }

    private void ToggleCalendar(double anchorCenterX)
    {
        _notificationBanner?.DismissImmediate();
        if (_controlCenter?.IsVisible == true)
            _controlCenter.Hide();
        if (_quickFlyout?.IsVisible == true)
            _quickFlyout.Hide();

        if (_calendarPopup == null)
        {
            var win = new CalendarPopupWindow(_settings);
            win.PopupHidden += OnAnyPopupHidden;
            win.Closed += (_, _) =>
            {
                win.PopupHidden -= OnAnyPopupHidden;
                if (ReferenceEquals(_calendarPopup, win))
                    _calendarPopup = null;
            };
            _calendarPopup = win;
        }

        _popupReclaimTimer?.Stop();
        _calendarPopup.TogglePopup(anchorCenterX);
        SyncPopupReclaimTimer();
    }

    private void ToggleControlCenter()
    {
        _notificationBanner?.DismissImmediate();
        if (_calendarPopup?.IsVisible == true)
            _calendarPopup.Hide();
        if (_quickFlyout?.IsVisible == true)
            _quickFlyout.Hide();

        if (_controlCenter == null)
        {
            var win = new ControlCenterWindow(OpenSettings, ExitApplication);
            win.PopupHidden += OnAnyPopupHidden;
            win.Closed += (_, _) =>
            {
                win.PopupHidden -= OnAnyPopupHidden;
                if (ReferenceEquals(_controlCenter, win))
                    _controlCenter = null;
            };
            _controlCenter = win;
        }

        _popupReclaimTimer?.Stop();
        _controlCenter.TogglePanel();
        SyncPopupReclaimTimer();
    }

    private void ToggleQuickFlyout(QuickFlyoutMode mode, double anchorCenterX, IntPtr targetForegroundHwnd)
    {
        _notificationBanner?.DismissImmediate();
        if (_calendarPopup?.IsVisible == true)
            _calendarPopup.Hide();
        if (_controlCenter?.IsVisible == true)
            _controlCenter.Hide();

        if (_quickFlyout == null)
        {
            var win = new QuickFlyoutWindow(_statusService, _notifications);
            win.PopupHidden += OnAnyPopupHidden;
            win.Closed += (_, _) =>
            {
                win.PopupHidden -= OnAnyPopupHidden;
                if (ReferenceEquals(_quickFlyout, win))
                    _quickFlyout = null;
            };
            _quickFlyout = win;
        }

        _popupReclaimTimer?.Stop();
        _quickFlyout.ToggleFlyout(mode, anchorCenterX, targetForegroundHwnd);
        SyncPopupReclaimTimer();
    }

    private void OpenSettings()
    {
        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _tracker, _windowManager, ApplyAllSettings, ExitApplication);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            Win32.TrimMemory();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ApplyAllSettings()
    {
        if (_settings.HideWindowsTaskbar)
        {
            Win32.SetTaskbarAutoHide(true);
            _taskbarStateModified = true;
            Win32.SetWindowsTaskbarVisible(false);
        }
        else
        {
            if (_taskbarStateModified)
            {
                Win32.SetTaskbarAutoHide((_originalTaskbarState & Win32.ABS_AUTOHIDE) != 0);
                _taskbarStateModified = false;
            }
            Win32.SetWindowsTaskbarVisible(true);
        }

        _windowManager?.ApplyStyleToAllOpenWindows(_tracker, _settings);
        _topBar?.ApplySettings();
        _dock?.ApplySettings();
    }

    private void ExitApplication()
    {
        _popupReclaimTimer?.Stop();
        _idleMemoryTrimTimer?.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _windowManager?.ResetLastBorder();
        RestoreSystemState();

        if (_quickFlyout != null)
        {
            _quickFlyout.PopupHidden -= OnAnyPopupHidden;
            _quickFlyout.Close();
            _quickFlyout = null;
        }
        if (_calendarPopup != null)
        {
            _calendarPopup.PopupHidden -= OnAnyPopupHidden;
            _calendarPopup.Close();
            _calendarPopup = null;
        }
        if (_controlCenter != null)
        {
            _controlCenter.PopupHidden -= OnAnyPopupHidden;
            _controlCenter.Close();
            _controlCenter = null;
        }

        _settingsWindow?.Close();
        _notificationBanner?.Close();
        _notificationBanner = null;
        _dock?.Close();
        _topBar?.Close();
        if (_notifications != null)
        {
            _notifications.NewNotificationArrived -= OnNewNotificationArrived;
            _notifications.Dispose();
        }
        CoreAudio.Dispose();

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    private void RestoreSystemState()
    {
        try
        {
            _topBar?.UnregisterAppBar();
            if (_taskbarStateModified)
            {
                Win32.SetTaskbarAutoHide((_originalTaskbarState & Win32.ABS_AUTOHIDE) != 0);
                _taskbarStateModified = false;
            }
            Win32.SetWindowsTaskbarVisible(true);
        }
        catch { }
    }

    private static void LogError(string? text)
    {
        try
        {
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SeelenLite");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}\r\n");
        }
        catch { }
    }
}
