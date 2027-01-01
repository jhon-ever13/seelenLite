using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using SeelenLite.Models;
using SeelenLite.Native;

namespace SeelenLite.Services;

public sealed record AppNotificationItem(
    long Id,
    string AppName,
    string Title,
    string Body,
    DateTime ArrivalTime,
    string LaunchUri);

/// <summary>
/// Event-driven, zero-NuGet Windows 10/11 notification reader backed by native winsqlite3.dll
/// and FileSystemWatcher on wpndatabase.db-wal (0% idle CPU).
/// </summary>
public sealed class NotificationService : IDisposable
{
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_OPEN_READONLY = 0x00000001;

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int sqlite3_open_v2(string filename, out IntPtr db, int flags, IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int sqlite3_prepare_v2(IntPtr db, string sql, int nByte, out IntPtr stmt, IntPtr tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int col);

    private readonly AppSettings _settings;
    private readonly string _notifDir;
    private readonly string _dbPath;
    private readonly object _sync = new();
    private readonly HashSet<long> _dismissedIds = new();

    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private System.Threading.Timer? _suppressTimer;
    private int _suppressTicksLeft;

    private List<AppNotificationItem> _cachedItems = new();
    private long _highestSeenId;
    private long _highestNotifiedId;
    private long _clearedBeforeId;
    private bool _disposed;

    public event Action<AppNotificationItem>? NewNotificationArrived;
    public event Action? NotificationsChanged;

    public int UnreadCount
    {
        get
        {
            lock (_sync)
            {
                int count = 0;
                for (int i = 0; i < _cachedItems.Count; i++)
                {
                    if (_cachedItems[i].Id > _highestSeenId)
                        count++;
                }
                return count;
            }
        }
    }

    public AppNotificationItem? LatestNotification
    {
        get
        {
            lock (_sync)
            {
                return _cachedItems.Count > 0 ? _cachedItems[0] : null;
            }
        }
    }

    public NotificationService(AppSettings settings)
    {
        _settings = settings;
        _notifDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Notifications");
        _dbPath = Path.Combine(_notifDir, "wpndatabase.db");

        // Initial load: populate list cleanly, treat pre-existing notifications as already alerted (no banner flood on startup)
        RefreshInternal(fireBanners: false);
        lock (_sync)
        {
            if (_cachedItems.Count > 0)
            {
                _highestNotifiedId = _cachedItems[0].Id;
                // Keep unread count showing up to recent notifications from today
                long todayMinId = 0;
                DateTime todayStart = DateTime.Today;
                for (int i = 0; i < _cachedItems.Count; i++)
                {
                    if (_cachedItems[i].ArrivalTime < todayStart)
                    {
                        todayMinId = _cachedItems[i].Id;
                        break;
                    }
                }
                _highestSeenId = todayMinId;
            }
        }

        StartWatcher();
    }

    private void StartWatcher()
    {
        try
        {
            if (!Directory.Exists(_notifDir)) return;

            _debounceTimer = new System.Threading.Timer(_ => OnDebouncedDbChange(), null, Timeout.Infinite, Timeout.Infinite);
            _suppressTimer = new System.Threading.Timer(_ => OnSuppressTick(), null, Timeout.Infinite, Timeout.Infinite);

            _watcher = new FileSystemWatcher(_notifDir)
            {
                Filter = "wpndatabase.db*",
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _watcher.Changed += OnDbFileChanged;
            _watcher.Created += OnDbFileChanged;
        }
        catch { }
    }

    private void OnDbFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;

        // Immediately suppress any bottom-right native Windows toast if enabled
        if (_settings.RedirectToastsToTopBar)
            StartToastSuppressionBurst();

        try
        {
            _debounceTimer?.Change(140, Timeout.Infinite);
        }
        catch { }
    }

    private void StartToastSuppressionBurst()
    {
        try
        {
            Interlocked.Exchange(ref _suppressTicksLeft, 16); // ~1.28s window, 0 idle polling!
            _suppressTimer?.Change(25, 80);
        }
        catch { }
    }

    private void OnSuppressTick()
    {
        if (_disposed || !_settings.RedirectToastsToTopBar)
        {
            StopSuppressTimer();
            return;
        }

        try
        {
            Win32.SuppressBottomRightWindowsToast();
        }
        catch { }

        if (Interlocked.Decrement(ref _suppressTicksLeft) <= 0)
            StopSuppressTimer();
    }

    private void StopSuppressTimer()
    {
        try { _suppressTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }

    private void OnDebouncedDbChange()
    {
        if (_disposed) return;
        RefreshInternal(fireBanners: true);
    }

    public List<AppNotificationItem> GetNotifications(bool forceRefresh = true)
    {
        if (forceRefresh)
            RefreshInternal(fireBanners: false);

        lock (_sync)
        {
            return new List<AppNotificationItem>(_cachedItems);
        }
    }

    public void MarkAllAsRead()
    {
        bool changed = false;
        lock (_sync)
        {
            if (_cachedItems.Count > 0 && _highestSeenId < _cachedItems[0].Id)
            {
                _highestSeenId = _cachedItems[0].Id;
                changed = true;
            }
        }
        if (changed)
            NotificationsChanged?.Invoke();
    }

    public void DismissNotification(long id)
    {
        lock (_sync)
        {
            _dismissedIds.Add(id);
            _cachedItems.RemoveAll(n => n.Id == id);
            if (_highestSeenId < id)
                _highestSeenId = id;
        }
        NotificationsChanged?.Invoke();
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            if (_cachedItems.Count > 0)
            {
                long maxId = _cachedItems[0].Id;
                if (maxId > _clearedBeforeId) _clearedBeforeId = maxId;
                if (maxId > _highestSeenId) _highestSeenId = maxId;
                if (maxId > _highestNotifiedId) _highestNotifiedId = maxId;
            }
            _cachedItems.Clear();
            _dismissedIds.Clear();
        }
        NotificationsChanged?.Invoke();
    }

    private void RefreshInternal(bool fireBanners)
    {
        var fresh = QueryToastNotifications(limit: 20);
        if (fresh == null) return;

        AppNotificationItem? newestToBanner = null;
        bool changed = false;

        lock (_sync)
        {
            var filtered = new List<AppNotificationItem>(fresh.Count);
            for (int i = 0; i < fresh.Count; i++)
            {
                var item = fresh[i];
                if (item.Id <= _clearedBeforeId || _dismissedIds.Contains(item.Id))
                    continue;
                filtered.Add(item);
            }

            if (filtered.Count != _cachedItems.Count ||
                (filtered.Count > 0 && (_cachedItems.Count == 0 || filtered[0].Id != _cachedItems[0].Id)))
            {
                changed = true;
            }

            if (fireBanners && filtered.Count > 0 && filtered[0].Id > _highestNotifiedId)
            {
                newestToBanner = filtered[0];
                _highestNotifiedId = filtered[0].Id;
            }

            _cachedItems = filtered;
        }

        if (changed)
            NotificationsChanged?.Invoke();

        if (newestToBanner != null && _settings.RedirectToastsToTopBar)
            NewNotificationArrived?.Invoke(newestToBanner);
    }

    private List<AppNotificationItem>? QueryToastNotifications(int limit)
    {
        if (!File.Exists(_dbPath))
            return new List<AppNotificationItem>();

        IntPtr db = IntPtr.Zero;
        IntPtr stmt = IntPtr.Zero;

        try
        {
            if (sqlite3_open_v2(_dbPath, out db, SQLITE_OPEN_READONLY, IntPtr.Zero) != SQLITE_OK || db == IntPtr.Zero)
                return null;

            sqlite3_busy_timeout(db, 150);

            string sql =
                $"SELECT n.Id, h.PrimaryId, n.ArrivalTime, n.Payload " +
                $"FROM Notification n " +
                $"LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                $"WHERE n.Type = 'toast' " +
                $"ORDER BY n.ArrivalTime DESC LIMIT {limit};";

            if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != SQLITE_OK || stmt == IntPtr.Zero)
                return null;

            var list = new List<AppNotificationItem>(limit);
            while (sqlite3_step(stmt) == SQLITE_ROW)
            {
                long id = sqlite3_column_int64(stmt, 0);
                string primaryId = ReadUtf8Column(stmt, 1);
                long fileTime = sqlite3_column_int64(stmt, 2);
                string xml = ReadUtf8Column(stmt, 3);

                DateTime arrival = DateTime.Now;
                if (fileTime > 0)
                {
                    try { arrival = DateTime.FromFileTime(fileTime); } catch { }
                }

                ParseToastXml(primaryId, xml, out string appName, out string title, out string body, out string launchUri);
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                    continue;

                if (string.IsNullOrWhiteSpace(title))
                {
                    title = body;
                    body = string.Empty;
                }

                list.Add(new AppNotificationItem(id, appName, title, body, arrival, launchUri));
            }

            return list;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (stmt != IntPtr.Zero)
                try { sqlite3_finalize(stmt); } catch { }
            if (db != IntPtr.Zero)
                try { sqlite3_close(db); } catch { }
        }
    }

    private static string ReadUtf8Column(IntPtr stmt, int col)
    {
        int len = sqlite3_column_bytes(stmt, col);
        if (len <= 0) return string.Empty;
        IntPtr ptr = sqlite3_column_blob(stmt, col);
        if (ptr == IntPtr.Zero) return string.Empty;
        return Marshal.PtrToStringUTF8(ptr, len) ?? string.Empty;
    }

    private static void ParseToastXml(
        string primaryId,
        string xml,
        out string appName,
        out string title,
        out string body,
        out string launchUri)
    {
        title = string.Empty;
        body = string.Empty;
        launchUri = string.Empty;

        try
        {
            if (!string.IsNullOrWhiteSpace(xml))
            {
                var doc = XDocument.Parse(xml);
                var toast = doc.Root;
                if (toast != null)
                {
                    string actType = (string?)toast.Attribute("activationType") ?? string.Empty;
                    string launch = (string?)toast.Attribute("launch") ?? string.Empty;
                    if (actType.Equals("protocol", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(launch))
                    {
                        launchUri = launch;
                    }

                    var texts = new List<string>(3);
                    foreach (var el in doc.Descendants("text"))
                    {
                        string val = el.Value.Trim();
                        if (!string.IsNullOrWhiteSpace(val))
                            texts.Add(val);
                    }

                    if (texts.Count > 0) title = texts[0];
                    if (texts.Count == 2) body = texts[1];
                    else if (texts.Count > 2) body = string.Join(" · ", texts.Skip(1));
                }
            }
        }
        catch { }

        appName = ResolveFriendlyAppName(primaryId, launchUri);
    }

    private static string ResolveFriendlyAppName(string primaryId, string launchUri)
    {
        if (launchUri.StartsWith("antigravity-ide:", StringComparison.OrdinalIgnoreCase))
            return "Antigravity IDE";

        if (string.IsNullOrWhiteSpace(primaryId))
            return "Windows";

        if (primaryId.Contains("SkyDrive", StringComparison.OrdinalIgnoreCase) ||
            primaryId.Contains("OneDrive", StringComparison.OrdinalIgnoreCase))
            return "OneDrive";
        if (primaryId.Contains("ScreenSketch", StringComparison.OrdinalIgnoreCase))
            return "Recortes";
        if (primaryId.Contains("immersivecontrolpanel", StringComparison.OrdinalIgnoreCase))
            return "Configuración";
        if (primaryId.Contains("VisualStudioCode", StringComparison.OrdinalIgnoreCase))
            return "VS Code";
        if (primaryId.Contains("nvidia", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA App";
        if (primaryId.Contains("Chrome", StringComparison.OrdinalIgnoreCase))
            return "Google Chrome";
        if (primaryId.Contains("MSEdge", StringComparison.OrdinalIgnoreCase) ||
            primaryId.Contains("MicrosoftEdge", StringComparison.OrdinalIgnoreCase))
            return "Microsoft Edge";
        if (primaryId.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
            return "WhatsApp";
        if (primaryId.Contains("Discord", StringComparison.OrdinalIgnoreCase))
            return "Discord";
        if (primaryId.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
            return "Spotify";
        if (primaryId.Contains("Telegram", StringComparison.OrdinalIgnoreCase))
            return "Telegram";
        if (primaryId.Contains("Outlook", StringComparison.OrdinalIgnoreCase) ||
            primaryId.Contains("WindowsCommunicationsApps", StringComparison.OrdinalIgnoreCase))
            return "Correo";
        if (primaryId.Contains("Windows.Defender", StringComparison.OrdinalIgnoreCase) ||
            primaryId.Contains("SecHealthUI", StringComparison.OrdinalIgnoreCase))
            return "Seguridad de Windows";

        // Clean package family IDs (e.g., "Vendor.MyApp_8wekyb3d8bbwe!App" -> "MyApp")
        string clean = primaryId;
        int bang = clean.IndexOf('!');
        if (bang > 0) clean = clean[..bang];
        int underscore = clean.IndexOf('_');
        if (underscore > 0) clean = clean[..underscore];
        int lastDot = clean.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < clean.Length)
            clean = clean[(lastDot + 1)..];

        return string.IsNullOrWhiteSpace(clean) ? "Windows" : clean;
    }

    public static string FormatRelativeTime(DateTime arrival)
    {
        var diff = DateTime.Now - arrival;
        if (diff.TotalSeconds < 60) return "Ahora";
        if (diff.TotalMinutes < 60) return $"Hace {(int)diff.TotalMinutes} min";
        if (arrival.Date == DateTime.Today) return arrival.ToString("HH:mm");
        if (arrival.Date == DateTime.Today.AddDays(-1)) return $"Ayer {arrival:HH:mm}";
        return arrival.ToString("dd/MM HH:mm");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnDbFileChanged;
            _watcher.Created -= OnDbFileChanged;
            _watcher.Dispose();
            _watcher = null;
        }
        _debounceTimer?.Dispose();
        _debounceTimer = null;
        _suppressTimer?.Dispose();
        _suppressTimer = null;
    }
}
