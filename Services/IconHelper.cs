using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SeelenLite.Native;

namespace SeelenLite.Services;

public static class IconHelper
{
    private const int MaxCacheEntries = 32;
    private const int MaxIconPixels = 48;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource? Value)>> CacheMap =
        new(MaxCacheEntries, StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, ImageSource? Value)> CacheLru = new();

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge, IntPtr phiconSmall, uint nIcons);

    public static void ClearCache()
    {
        lock (CacheLock)
        {
            CacheMap.Clear();
            CacheLru.Clear();
        }
    }

    public static ImageSource? GetIconFromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (TryGetCached(path, out var cached)) return cached;

        ImageSource? result = null;
        try
        {
            var shfi = new Win32.SHFILEINFO();
            uint flags = Win32.SHGFI_ICON | Win32.SHGFI_LARGEICON;
            if (!File.Exists(path) && !Directory.Exists(path))
                flags |= Win32.SHGFI_USEFILEATTRIBUTES;

            Win32.SHGetFileInfo(path, 0, ref shfi, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(), flags);
            if (shfi.hIcon != IntPtr.Zero)
            {
                // Owned HICON returned by SHGetFileInfo(SHGFI_ICON) -> always destroy
                try
                {
                    result = ToImageSource(shfi.hIcon);
                }
                finally
                {
                    Win32.DestroyIcon(shfi.hIcon);
                }
            }
        }
        catch { }

        PutCached(path, result);
        return result;
    }

    public static ImageSource? GetIconFromHwnd(IntPtr hwnd, string? fallbackExePath = null)
    {
        if (hwnd == IntPtr.Zero) return GetIconFromPath(fallbackExePath);

        try
        {
            // Shared HICONs returned by WM_GETICON / GetClassLongPtr belong to the target window/class:
            // NEVER call DestroyIcon on them.
            IntPtr hIcon = IntPtr.Zero;
            if (Win32.SendMessageTimeout(hwnd, Win32.WM_GETICON, (IntPtr)Win32.ICON_BIG, IntPtr.Zero, 2, 80, out IntPtr res) != IntPtr.Zero)
                hIcon = res;
            if (hIcon == IntPtr.Zero &&
                Win32.SendMessageTimeout(hwnd, Win32.WM_GETICON, (IntPtr)Win32.ICON_SMALL2, IntPtr.Zero, 2, 80, out res) != IntPtr.Zero)
                hIcon = res;
            if (hIcon == IntPtr.Zero)
                hIcon = Win32.GetClassLongPtr(hwnd, Win32.GCL_HICON);
            if (hIcon == IntPtr.Zero)
                hIcon = Win32.GetClassLongPtr(hwnd, Win32.GCL_HICONSM);

            if (hIcon != IntPtr.Zero)
            {
                string key = $"__hwnd:{hwnd}:hicon:{hIcon}";
                if (TryGetCached(key, out var cached))
                    return cached ?? GetIconFromPath(fallbackExePath);

                var img = ToImageSource(hIcon);
                if (img != null)
                {
                    PutCached(key, img);
                    return img;
                }
            }
        }
        catch { }

        return GetIconFromPath(fallbackExePath);
    }

    public static ImageSource? GetRecycleBinIcon(bool isFull)
    {
        string key = isFull ? "__recycle_full" : "__recycle_empty";
        if (TryGetCached(key, out var cached)) return cached;

        ImageSource? result = null;
        try
        {
            string imageres = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "imageres.dll");
            int index = isFull ? 49 : 50; // imageres.dll Recycle Bin full/empty
            IntPtr large = IntPtr.Zero;
            // Pass IntPtr.Zero for phiconSmall so Windows never allocates an unused small HICON handle
            ExtractIconEx(imageres, index, out large, IntPtr.Zero, 1);
            if (large != IntPtr.Zero)
            {
                // Owned HICON returned by ExtractIconEx -> always destroy
                try
                {
                    result = ToImageSource(large);
                }
                finally
                {
                    Win32.DestroyIcon(large);
                }
            }
        }
        catch { }

        PutCached(key, result);
        return result;
    }

    private static bool TryGetCached(string key, out ImageSource? value)
    {
        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var node))
            {
                if (node != CacheLru.First)
                {
                    CacheLru.Remove(node);
                    CacheLru.AddFirst(node);
                }
                value = node.Value.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static void PutCached(string key, ImageSource? value)
    {
        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var existing))
            {
                existing.Value = (key, value);
                if (existing != CacheLru.First)
                {
                    CacheLru.Remove(existing);
                    CacheLru.AddFirst(existing);
                }
                return;
            }

            if (CacheMap.Count >= MaxCacheEntries && CacheLru.Last is { } oldest)
            {
                CacheMap.Remove(oldest.Value.Key);
                CacheLru.RemoveLast();
            }

            var node = new LinkedListNode<(string Key, ImageSource? Value)>((key, value));
            CacheLru.AddFirst(node);
            CacheMap[key] = node;
        }
    }

    private static ImageSource? ToImageSource(IntPtr hIcon)
    {
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            if (src.PixelWidth <= 0 || src.PixelHeight <= 0)
                return null;

            // Downscale large icons (e.g. 128x128 / 256x256) to <= 48x48 and materialize into
            // a standalone frozen Bgra32 BitmapSource so the full-size WIC bitmap is never retained in RAM.
            if (src.PixelWidth > MaxIconPixels || src.PixelHeight > MaxIconPixels)
            {
                double scale = Math.Min(
                    (double)MaxIconPixels / src.PixelWidth,
                    (double)MaxIconPixels / src.PixelHeight);
                int targetW = Math.Max(1, (int)Math.Round(src.PixelWidth * scale));
                int targetH = Math.Max(1, (int)Math.Round(src.PixelHeight * scale));

                var resized = Imaging.CreateBitmapSourceFromHIcon(
                    hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(targetW, targetH));

                BitmapSource formatted = resized.Format == PixelFormats.Bgra32
                    ? resized
                    : new FormatConvertedBitmap(resized, PixelFormats.Bgra32, null, 0);

                int w = formatted.PixelWidth;
                int h = formatted.PixelHeight;
                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                formatted.CopyPixels(pixels, stride, 0);

                var compact = BitmapSource.Create(
                    w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
                compact.Freeze();
                return compact;
            }

            if (src.CanFreeze)
                src.Freeze();
            return src;
        }
        catch
        {
            return null;
        }
    }
}
