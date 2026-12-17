using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SeelenLite.Models;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace SeelenLite.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action _onSettingsChanged;
    private readonly Action _exitApp;
    private readonly DispatcherTimer _ramTimer;
    private bool _loading = true;

    public SettingsWindow(AppSettings settings, Action onSettingsChanged, Action exitApp)
    {
        InitializeComponent();
        _settings = settings;
        _onSettingsChanged = onSettingsChanged;
        _exitApp = exitApp;

        LoadFromSettings();

        _ramTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _ramTimer.Tick += (_, _) => UpdateRamUsage();
        Loaded += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.Win32.EnableDarkTitleBar(hwnd);
            Native.Win32.SetRoundedCorners(hwnd);
            UpdateRamUsage();
            _ramTimer.Start();
        };
        Closed += (_, _) => _ramTimer.Stop();
    }

    private void UpdateRamUsage()
    {
        using var proc = Process.GetCurrentProcess();
        double mb = proc.WorkingSet64 / (1024.0 * 1024.0);
        RamBadgeText.Text = $"RAM actual: {mb:F1} MB";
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

            PillOpacitySlider.Value = _settings.PillOpacity;
            DockOpacitySlider.Value = _settings.DockOpacity;

            DockAutoHideCheck.IsChecked = _settings.DockAutoHide;
            ShowRecycleCheck.IsChecked = _settings.ShowRecycleBinInDock;
            DockSizeSlider.Value = _settings.DockIconSize;
            DockZoomSlider.Value = _settings.DockMagnification;

            ModUserCheck.IsChecked = _settings.ShowUserPill;
            ModMacControlsCheck.IsChecked = _settings.ShowMacControls;
            ModActiveWinCheck.IsChecked = _settings.ShowActiveWindow;
            ModKeyboardCheck.IsChecked = _settings.ShowKeyboardLayout;
            ModBluetoothCheck.IsChecked = _settings.ShowBluetooth;
            ModNetworkCheck.IsChecked = _settings.ShowNetwork;
            ModVolumeCheck.IsChecked = _settings.ShowVolume;
            ModPowerCheck.IsChecked = _settings.ShowPower;
            ModNotifCheck.IsChecked = _settings.ShowNotifications;

            RefreshPinnedList();
            UpdateLabels();
        }
        finally
        {
            _loading = false;
        }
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

        _settings.PillOpacity = PillOpacitySlider.Value;
        _settings.DockOpacity = DockOpacitySlider.Value;

        _settings.DockAutoHide = DockAutoHideCheck.IsChecked == true;
        _settings.ShowRecycleBinInDock = ShowRecycleCheck.IsChecked == true;
        _settings.DockIconSize = DockSizeSlider.Value;
        _settings.DockMagnification = DockZoomSlider.Value;

        _settings.ShowUserPill = ModUserCheck.IsChecked == true;
        _settings.ShowMacControls = ModMacControlsCheck.IsChecked == true;
        _settings.ShowActiveWindow = ModActiveWinCheck.IsChecked == true;
        _settings.ShowKeyboardLayout = ModKeyboardCheck.IsChecked == true;
        _settings.ShowBluetooth = ModBluetoothCheck.IsChecked == true;
        _settings.ShowNetwork = ModNetworkCheck.IsChecked == true;
        _settings.ShowVolume = ModVolumeCheck.IsChecked == true;
        _settings.ShowPower = ModPowerCheck.IsChecked == true;
        _settings.ShowNotifications = ModNotifCheck.IsChecked == true;

        UpdateLabels();
        _settings.Save();
        _onSettingsChanged();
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

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        _exitApp();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
