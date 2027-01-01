using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SeelenLite.Models;

public class PinnedApp
{
    public string Name { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
}

public class AppSettings
{
    public string UserDisplayName { get; set; } = Environment.UserName;
    public bool HideWindowsTaskbar { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool Use24HourClock { get; set; } = false;

    // Appearance
    public string ThemePreset { get; set; } = "Catppuccin"; // Catppuccin, MacOSDark, OceanBlue, MinimalMono
    public double PillOpacity { get; set; } = 0.82;
    public double DockOpacity { get; set; } = 0.78;
    public bool AdaptiveTopBarBackground { get; set; } = true;

    // Top Bar Modules
    public bool ShowUserPill { get; set; } = true;
    public bool ShowMacControls { get; set; } = true;
    public bool ShowActiveWindow { get; set; } = true;
    public bool ShowWindowNavigator { get; set; } = true;
    public bool ShowKeyboardLayout { get; set; } = true;
    public bool ShowBluetooth { get; set; } = true;
    public bool ShowNetwork { get; set; } = true;
    public bool ShowVolume { get; set; } = true;
    public bool ShowPower { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool RedirectToastsToTopBar { get; set; } = true;

    // Windows & Tiling / Wallpaper
    public string WindowCornerStyle { get; set; } = "Round"; // Default, Round, RoundSmall, Square
    public bool EnableActiveWindowBorder { get; set; } = true;
    public string ActiveBorderColor { get; set; } = "Auto"; // Auto, Cyan, Lavender, Mint, Rose, White, None
    public int TilingGap { get; set; } = 10;
    public string WallpaperFolder { get; set; } = string.Empty;
    public string WallpaperFit { get; set; } = "Fill"; // Fill, Fit, Center, Span

    // Dock
    public bool DockAutoHide { get; set; } = true;
    public double DockIconSize { get; set; } = 44;
    public double DockMagnification { get; set; } = 1.48;
    public bool ShowRecycleBinInDock { get; set; } = true;
    public List<PinnedApp> PinnedApps { get; set; } = new();

    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SeelenLite");

    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.UserDisplayName))
                        loaded.UserDisplayName = Environment.UserName;
                    return loaded;
                }
            }
        }
        catch { }

        var defaults = CreateDefaults();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
            ApplyStartupRegistry();
        }
        catch { }
    }

    public void ApplyStartupRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;
            if (StartWithWindows)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                    key.SetValue("SeelenLite", $"\"{exePath}\" --startup");
            }
            else
            {
                key.DeleteValue("SeelenLite", false);
            }
        }
        catch { }
    }

    private static AppSettings CreateDefaults()
    {
        var s = new AppSettings();
        // Explorer
        s.PinnedApps.Add(new PinnedApp
        {
            Name = "Explorador de archivos",
            ExecutablePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
        });

        // Edge
        string edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        if (File.Exists(edge))
            s.PinnedApps.Add(new PinnedApp { Name = "Microsoft Edge", ExecutablePath = edge });

        // Chrome
        string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        if (File.Exists(chrome))
            s.PinnedApps.Add(new PinnedApp { Name = "Google Chrome", ExecutablePath = chrome });

        // Terminal
        string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
        if (File.Exists(wt))
            s.PinnedApps.Add(new PinnedApp { Name = "Terminal", ExecutablePath = wt });

        // Notepad
        string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\notepad.exe");
        if (File.Exists(notepad))
            s.PinnedApps.Add(new PinnedApp { Name = "Bloc de notas", ExecutablePath = notepad });

        return s;
    }
}
