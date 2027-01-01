using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SeelenLite.Models;
using SeelenLite.Services;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace SeelenLite.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly WindowTrackerService _tracker;
    private readonly WindowManagerService _windowManager;
    private readonly Action _onSettingsChanged;
    private readonly Action _exitApp;
    private readonly DispatcherTimer _ramTimer;
    private bool _loading = true;

    public SettingsWindow(
        AppSettings settings,
        WindowTrackerService tracker,
        WindowManagerService windowManager,
        Action onSettingsChanged,
        Action exitApp)
    {
        InitializeComponent();
        _settings = settings;
        _tracker = tracker;
        _windowManager = windowManager;
        _onSettingsChanged = onSettingsChanged;
        _exitApp = exitApp;

        LoadFromSettings();

        _ramTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _ramTimer.Tick += OnRamTimerTick;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        Native.Win32.EnableDarkTitleBar(hwnd);
        Native.Win32.SetRoundedCorners(hwnd);
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            UpdateRamUsage();
            _ramTimer.Start();
        }
    }

    private void OnRamTimerTick(object? sender, EventArgs e)
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            _ramTimer.Stop();
            return;
        }
        UpdateRamUsage();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            _ramTimer.Stop();
        }
        else if (IsVisible && IsLoaded)
        {
            UpdateRamUsage();
            _ramTimer.Start();
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            _ramTimer.Stop();
        }
        else if (IsLoaded && WindowState != WindowState.Minimized)
        {
            UpdateRamUsage();
            _ramTimer.Start();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _ramTimer.Stop();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _ramTimer.Stop();
        _ramTimer.Tick -= OnRamTimerTick;
        Loaded -= OnLoaded;
        StateChanged -= OnStateChanged;
        IsVisibleChanged -= OnIsVisibleChanged;
        PinnedAppsList.ItemsSource = null;
        base.OnClosed(e);
    }

    private void UpdateRamUsage()
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
            return;

        using var proc = Process.GetCurrentProcess();
        double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        double privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
        RamBadgeText.Text = $"RAM: {wsMb:F1} MB (Priv: {privMb:F0} MB)";
    }

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            UserNameBox.Text = _settings.UserDisplayName;
            HideTaskbarCheck.IsChecked = _settings.HideWindowsTaskbar;
            StartWithWindowsCheck.IsChecked = _settings.StartWithWindows;
            Clock24Check.IsChecked = _settings.Use24HourClock;

            foreach (ComboBoxItem item in ThemeCombo.Items)
            {
                if ((item.Tag as string) == _settings.ThemePreset)
                {
                    ThemeCombo.SelectedItem = item;
                    break;
                }
            }
            if (ThemeCombo.SelectedIndex < 0) ThemeCombo.SelectedIndex = 0;

            AdaptiveTopBarCheck.IsChecked = _settings.AdaptiveTopBarBackground;
            PillOpacitySlider.Value = _settings.PillOpacity;
            DockOpacitySlider.Value = _settings.DockOpacity;

            DockAutoHideCheck.IsChecked = _settings.DockAutoHide;
            ShowRecycleCheck.IsChecked = _settings.ShowRecycleBinInDock;
            DockSizeSlider.Value = _settings.DockIconSize;
            DockZoomSlider.Value = _settings.DockMagnification;

            ModUserCheck.IsChecked = _settings.ShowUserPill;
            ModMacControlsCheck.IsChecked = _settings.ShowMacControls;
            ModActiveWinCheck.IsChecked = _settings.ShowActiveWindow;
            ModWindowNavCheck.IsChecked = _settings.ShowWindowNavigator;
            ModKeyboardCheck.IsChecked = _settings.ShowKeyboardLayout;
            ModBluetoothCheck.IsChecked = _settings.ShowBluetooth;
            ModNetworkCheck.IsChecked = _settings.ShowNetwork;
            ModVolumeCheck.IsChecked = _settings.ShowVolume;
            ModPowerCheck.IsChecked = _settings.ShowPower;
            ModNotifCheck.IsChecked = _settings.ShowNotifications;
            RedirectToastsCheck.IsChecked = _settings.RedirectToastsToTopBar;

            SelectComboByTag(CornerStyleCombo, _settings.WindowCornerStyle);
            ActiveBorderCheck.IsChecked = _settings.EnableActiveWindowBorder;
            SelectComboByTag(BorderColorCombo, _settings.ActiveBorderColor);
            TilingGapSlider.Value = _settings.TilingGap;
            SelectComboByTag(WallpaperFitCombo, _settings.WallpaperFit);
            if (!string.IsNullOrWhiteSpace(_settings.WallpaperFolder))
                WallpaperStatusText.Text = $"Carpeta activa: {_settings.WallpaperFolder}";

            RefreshPinnedList();
            UpdateLabels();
        }
        finally
        {
            _loading = false;
        }
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if ((item.Tag as string) == tag)
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void RefreshPinnedList()
    {
        PinnedAppsList.ItemsSource = null;
        PinnedAppsList.ItemsSource = _settings.PinnedApps;
    }

    private void UpdateLabels()
    {
        PillOpacityLabel.Text = $"Opacidad de píldoras superiores: {(int)Math.Round(PillOpacitySlider.Value * 100)}%";
        DockOpacityLabel.Text = $"Opacidad del Dock: {(int)Math.Round(DockOpacitySlider.Value * 100)}%";
        DockSizeLabel.Text = $"Tamaño de íconos del Dock: {(int)DockSizeSlider.Value} px";
        DockZoomLabel.Text = $"Intensidad de lupa (hover): {DockZoomSlider.Value:F2}x";
        TilingGapLabel.Text = $"Espacio entre ventanas en mosaico (Gap): {(int)TilingGapSlider.Value} px";
    }

    private void AnySettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;

        _settings.UserDisplayName = string.IsNullOrWhiteSpace(UserNameBox.Text) ? Environment.UserName : UserNameBox.Text.Trim();
        _settings.HideWindowsTaskbar = HideTaskbarCheck.IsChecked == true;
        _settings.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        _settings.Use24HourClock = Clock24Check.IsChecked == true;

        if (ThemeCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string tag)
            _settings.ThemePreset = tag;

        _settings.AdaptiveTopBarBackground = AdaptiveTopBarCheck.IsChecked == true;
        _settings.PillOpacity = PillOpacitySlider.Value;
        _settings.DockOpacity = DockOpacitySlider.Value;

        _settings.DockAutoHide = DockAutoHideCheck.IsChecked == true;
        _settings.ShowRecycleBinInDock = ShowRecycleCheck.IsChecked == true;
        _settings.DockIconSize = DockSizeSlider.Value;
        _settings.DockMagnification = DockZoomSlider.Value;

        _settings.ShowUserPill = ModUserCheck.IsChecked == true;
        _settings.ShowMacControls = ModMacControlsCheck.IsChecked == true;
        _settings.ShowActiveWindow = ModActiveWinCheck.IsChecked == true;
        _settings.ShowWindowNavigator = ModWindowNavCheck.IsChecked == true;
        _settings.ShowKeyboardLayout = ModKeyboardCheck.IsChecked == true;
        _settings.ShowBluetooth = ModBluetoothCheck.IsChecked == true;
        _settings.ShowNetwork = ModNetworkCheck.IsChecked == true;
        _settings.ShowVolume = ModVolumeCheck.IsChecked == true;
        _settings.ShowPower = ModPowerCheck.IsChecked == true;
        _settings.ShowNotifications = ModNotifCheck.IsChecked == true;
        _settings.RedirectToastsToTopBar = RedirectToastsCheck.IsChecked == true;

        if (CornerStyleCombo.SelectedItem is ComboBoxItem cornerItem && cornerItem.Tag is string cornerTag)
            _settings.WindowCornerStyle = cornerTag;
        _settings.EnableActiveWindowBorder = ActiveBorderCheck.IsChecked == true;
        if (BorderColorCombo.SelectedItem is ComboBoxItem borderItem && borderItem.Tag is string borderTag)
            _settings.ActiveBorderColor = borderTag;
        _settings.TilingGap = (int)Math.Round(TilingGapSlider.Value);
        if (WallpaperFitCombo.SelectedItem is ComboBoxItem fitItem && fitItem.Tag is string fitTag)
            _settings.WallpaperFit = fitTag;

        UpdateLabels();
        _settings.Save();
        _onSettingsChanged();
    }

    private void TileNow_Click(object sender, RoutedEventArgs e)
    {
        _windowManager.TileAllVisibleWindows(_tracker, _settings.TilingGap, gridMode: false);
    }

    private void TileGridNow_Click(object sender, RoutedEventArgs e)
    {
        _windowManager.TileAllVisibleWindows(_tracker, _settings.TilingGap, gridMode: true);
    }

    private void PickWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Selecciona una imagen para tu fondo de pantalla",
            Filter = "Imágenes (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Todos los archivos (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            string file = dlg.FileName;
            string? folder = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(folder))
                _settings.WallpaperFolder = folder;

            _settings.Save();
            if (WindowManagerService.ApplyWallpaper(file, _settings.WallpaperFit))
                WallpaperStatusText.Text = $"Fondo aplicado: {Path.GetFileName(file)}";
        }
    }

    private void NextWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_settings.WallpaperFolder) || !Directory.Exists(_settings.WallpaperFolder))
        {
            PickWallpaper_Click(sender, e);
            return;
        }

        string? applied = _windowManager.NextWallpaperFromFolder(_settings.WallpaperFolder, _settings.WallpaperFit);
        if (!string.IsNullOrEmpty(applied))
            WallpaperStatusText.Text = $"Fondo aplicado: {Path.GetFileName(applied)}";
    }

    private void AddPinnedApp_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Selecciona una aplicación para anclar al Dock",
            Filter = "Aplicaciones (*.exe)|*.exe|Todos los archivos (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            string exe = dlg.FileName;
            string name = Path.GetFileNameWithoutExtension(exe);
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                    name = info.FileDescription.Trim();
            }
            catch { }

            if (!_settings.PinnedApps.Any(a => a.ExecutablePath.Equals(exe, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.PinnedApps.Add(new PinnedApp { Name = name, ExecutablePath = exe });
                _settings.Save();
                RefreshPinnedList();
                _onSettingsChanged();
            }
        }
    }

    private void RemovePinnedApp_Click(object sender, RoutedEventArgs e)
    {
        if (PinnedAppsList.SelectedItem is PinnedApp app)
        {
            _settings.PinnedApps.Remove(app);
            _settings.Save();
            RefreshPinnedList();
            _onSettingsChanged();
        }
    }

    private void NavModule_Checked(object sender, RoutedEventArgs e)
    {
        if (PageGeneral == null || PageTheme == null || PageDock == null || PageWindows == null || PageTopBar == null)
            return;

        PageGeneral.Visibility = ReferenceEquals(sender, NavGeneral) ? Visibility.Visible : Visibility.Collapsed;
        PageTheme.Visibility = ReferenceEquals(sender, NavTheme) ? Visibility.Visible : Visibility.Collapsed;
        PageDock.Visibility = ReferenceEquals(sender, NavDock) ? Visibility.Visible : Visibility.Collapsed;
        PageWindows.Visibility = ReferenceEquals(sender, NavWindows) ? Visibility.Visible : Visibility.Collapsed;
        PageTopBar.Visibility = ReferenceEquals(sender, NavTopBar) ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll?.ScrollToTop();
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        _exitApp();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
