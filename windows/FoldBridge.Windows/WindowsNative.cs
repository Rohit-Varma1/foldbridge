using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FoldBridge.Windows;

internal static class WindowsNative
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint MonitorInfoPrimary = 0x00000001;

    public static IReadOnlyList<WindowsDisplay> GetDisplays()
    {
        var displays = new List<WindowsDisplay>();
        Win32Exception? callbackFailure = null;
        MonitorEnumProc callback = (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx
            {
                Size = Marshal.SizeOf<MonitorInfoEx>(),
                DeviceName = string.Empty,
            };
            if (!GetMonitorInfo(monitor, ref info))
            {
                callbackFailure = new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not read a Windows display");
                return false;
            }

            displays.Add(
                new WindowsDisplay(
                    info.DeviceName,
                    new ScreenRect(
                        info.Monitor.Left,
                        info.Monitor.Top,
                        info.Monitor.Right,
                        info.Monitor.Bottom),
                    (info.Flags & MonitorInfoPrimary) != 0));
            return true;
        };

        var enumerationSucceeded = EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            callback,
            IntPtr.Zero);
        if (callbackFailure is not null)
        {
            throw callbackFailure;
        }
        if (!enumerationSucceeded)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not enumerate Windows displays");
        }

        return displays
            .OrderBy(display => display.Bounds.Left)
            .ThenBy(display => display.Bounds.Top)
            .ThenBy(display => display.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static ScreenRect GetVirtualScreenBounds()
    {
        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        return new ScreenRect(
            left,
            top,
            left + GetSystemMetrics(SmCxVirtualScreen),
            top + GetSystemMetrics(SmCyVirtualScreen));
    }

    public static void SetCursorPosition(ScreenPoint point)
    {
        if (!SetCursorPos(point.X, point.Y))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not restore the Windows cursor");
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private delegate bool MonitorEnumProc(
        IntPtr monitor,
        IntPtr deviceContext,
        IntPtr monitorRect,
        IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(
        IntPtr deviceContext,
        IntPtr clipRect,
        MonitorEnumProc callback,
        IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);
}

internal sealed class WindowsCursorGate : IDisposable
{
    private readonly object _sync = new();
    private bool _active;

    public void CaptureAt(ScreenPoint point)
    {
        lock (_sync)
        {
            if (_active) return;
            var onePixel = new NativeRect(point.X, point.Y, point.X + 1, point.Y + 1);
            if (!ClipCursorRect(ref onePixel))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not hold the Windows cursor at the handoff edge");
            }
            _active = true;
        }
    }

    public void Release(ScreenPoint? restorePosition = null)
    {
        lock (_sync)
        {
            if (!_active) return;

            // Never restore a captured rectangle here. Windows can report a
            // transient primary-monitor-only clip even when the virtual desktop
            // extends onto another display. Restoring that stale rectangle strands
            // the cursor at the laptop edge. NULL always returns control to the
            // complete current virtual desktop.
            ClipCursorPointer(IntPtr.Zero);
            _active = false;

            if (restorePosition is { } point)
            {
                WindowsNative.SetCursorPosition(point);
            }
        }
    }

    public void FailOpen(ScreenPoint? restorePosition = null)
    {
        lock (_sync)
        {
            ClipCursorPointer(IntPtr.Zero);
            _active = false;
            if (restorePosition is { } point)
            {
                WindowsNative.SetCursorPosition(point);
            }
        }
    }

    internal static void ForceSystemRelease() => ClipCursorPointer(IntPtr.Zero);

    public void Dispose()
    {
        FailOpen();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect(int left, int top, int right, int bottom)
    {
        public int Left = left;
        public int Top = top;
        public int Right = right;
        public int Bottom = bottom;
    }

    [DllImport("user32.dll", EntryPoint = "ClipCursor", SetLastError = true)]
    private static extern bool ClipCursorRect(ref NativeRect rect);

    [DllImport("user32.dll", EntryPoint = "ClipCursor", SetLastError = true)]
    private static extern bool ClipCursorPointer(IntPtr rect);
}
