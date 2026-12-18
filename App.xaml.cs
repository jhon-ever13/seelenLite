using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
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

    private TopBarWindow? _topBar;
    private DockWindow? _dock;
    private CalendarPopupWindow? _calendarPopup;
    private ControlCenterWindow? _controlCenter;
    private QuickFlyoutWindow? _quickFlyout;
    private SettingsWindow? _settingsWindow;
    private NotifyIcon? _trayIcon;
    private int _originalTaskbarState;
    private bool _taskbarStateModified;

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

            _originalTaskbarState = Win32.GetTaskbarState();
            SetupTrayIcon();

            // Popups (_calendarPopup, _controlCenter, _quickFlyout, _settingsWindow)
            // are lazy-created on first click to minimize startup RAM usage.
            _topBar = new TopBarWindow(
                _settings,
                _tracker,
                _statusService,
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

            // Gently trim RAM once initial UI has settled & re-assert shell state after boot
            var initTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(isWindowsBoot ? 4 : 2) };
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

    private void SetupTrayIcon()
    {
        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "SeelenLite — Escritorio ligero estilo macOS",
            Visible = true
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("Personalizar SeelenLite", null, (_, _) => Dispatcher.Invoke(OpenSettings));
        menu.Items.Add("Mostrar / Ocultar barra de Windows", null, (_, _) => Dispatcher.Invoke(() =>
        {
            _settings.HideWindowsTaskbar = !_settings.HideWindowsTaskbar;
            _settings.Save();
            ApplyAllSettings();
        }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir y restaurar barra de Windows", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettings);
    }

    private void ToggleCalendar()
    {
        if (_controlCenter?.IsVisible == true)
            _controlCenter.Hide();
        if (_quickFlyout?.IsVisible == true)
            _quickFlyout.Hide();

        _calendarPopup ??= new CalendarPopupWindow(_settings);
        _calendarPopup.TogglePopup();
    }

    private void ToggleControlCenter()
    {
        if (_calendarPopup?.IsVisible == true)
            _calendarPopup.Hide();
        if (_quickFlyout?.IsVisible == true)
            _quickFlyout.Hide();

        _controlCenter ??= new ControlCenterWindow(OpenSettings, ExitApplication);
        _controlCenter.TogglePanel();
    }

    private void ToggleQuickFlyout(QuickFlyoutMode mode, double anchorCenterX, IntPtr targetForegroundHwnd)
    {
        if (_calendarPopup?.IsVisible == true)
            _calendarPopup.Hide();
        if (_controlCenter?.IsVisible == true)
            _controlCenter.Hide();

        _quickFlyout ??= new QuickFlyoutWindow(_statusService);
        _quickFlyout.ToggleFlyout(mode, anchorCenterX, targetForegroundHwnd);
    }

    private void OpenSettings()
    {
        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, ApplyAllSettings, ExitApplication);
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

        _topBar?.ApplySettings();
        _dock?.ApplySettings();
    }

    private void ExitApplication()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        RestoreSystemState();
        _quickFlyout?.Close();
        _calendarPopup?.Close();
        _controlCenter?.Close();
        _settingsWindow?.Close();
        _dock?.Close();
        _topBar?.Close();

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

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
