using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FoldBridge.Windows.Ui;

/// <summary>
/// Each display's own desktop picture as a small frozen thumbnail, so the desk layout looks
/// like the user's real desk. Uses the shell's per-monitor wallpaper API, then the single
/// desktop wallpaper, then the shell's transcoded copy; any failure simply leaves a gradient.
/// </summary>
internal static class Wallpapers
{
    public static Dictionary<string, ImageSource> Load(IReadOnlyList<WindowsDisplay> displays)
    {
        var result = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        var perMonitor = PerMonitorPaths();
        var fallback = FallbackPath();
        foreach (var display in displays)
        {
            var path = perMonitor
                .Where(item => item.Bounds.Intersects(display.Bounds))
                .OrderByDescending(item => Overlap(item.Bounds, display.Bounds))
                .Select(item => item.Path)
                .FirstOrDefault(File.Exists) ?? fallback;
            if (path is not null && Thumbnail(path) is { } image) result[display.DeviceName] = image;
        }
        return result;
    }

    private static ImageSource? Thumbnail(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 720;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<(ScreenRectangle Bounds, string Path)> PerMonitorPaths()
    {
        var result = new List<(ScreenRectangle, string)>();
        try
        {
            var wallpaper = (IDesktopWallpaper)new DesktopWallpaperClass();
            try
            {
                var count = wallpaper.GetMonitorDevicePathCount();
                for (uint index = 0; index < count; index++)
                {
                    var monitor = wallpaper.GetMonitorDevicePathAt(index);
                    var path = wallpaper.GetWallpaper(monitor);
                    var rect = wallpaper.GetMonitorRECT(monitor);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        result.Add((new ScreenRectangle(rect.Left, rect.Top, rect.Right, rect.Bottom), path));
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(wallpaper);
            }
        }
        catch (Exception)
        {
            // Older shells, slideshows, or Spotlight: fall back to the single wallpaper.
        }
        return result;
    }

    private static string? FallbackPath()
    {
        try
        {
            var buffer = new char[520];
            if (SystemParametersInfo(0x0073, (uint)buffer.Length, buffer, 0))
            {
                var path = new string(buffer).TrimEnd('\0');
                if (File.Exists(path)) return path;
            }
        }
        catch (Exception)
        {
        }
        var transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }

    private static long Overlap(ScreenRectangle a, ScreenRect b) =>
        (long)Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) *
        Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));

    private readonly record struct ScreenRectangle(int Left, int Top, int Right, int Bottom)
    {
        public bool Intersects(ScreenRect other) =>
            other.Left < Right && Left < other.Right && other.Top < Bottom && Top < other.Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, char[] value, uint winIni);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint monitorIndex);

        uint GetMonitorDevicePathCount();

        NativeRect GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    }

    [ComImport]
    [Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass
    {
    }
}
