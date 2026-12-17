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
    private const int MaxCacheEntries = 64;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource? Value)>> CacheMap =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, ImageSource? Value)> CacheLru = new();

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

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
            IntPtr hIcon = IntPtr.Zero;
            Win32.SendMessageTimeout(hwnd, Win32.WM_GETICON, (IntPtr)Win32.ICON_BIG, IntPtr.Zero, 2, 80, out hIcon);
            if (hIcon == IntPtr.Zero)
                Win32.SendMessageTimeout(hwnd, Win32.WM_GETICON, (IntPtr)Win32.ICON_SMALL2, IntPtr.Zero, 2, 80, out hIcon);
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
            ExtractIconEx(imageres, index, out IntPtr large, out IntPtr small, 1);
            try
            {
                if (large != IntPtr.Zero)
                    result = ToImageSource(large);
            }
            finally
            {
                if (large != IntPtr.Zero) Win32.DestroyIcon(large);
                if (small != IntPtr.Zero) Win32.DestroyIcon(small);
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
