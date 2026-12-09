using System.Reflection;
using System.Runtime.InteropServices;
using FoldBridge.Windows;

internal static class TouchpadScrollTests
{
    public static void DirectWindowDelivery()
    {
        var delivered = new List<SuppressedMouseInput>();
        using var host = CreateHost(delivered.Add, () => true);
        SetVisible(host, true);
        foreach (var delta in new[] { -120, -7, -1, 1, 7, 120 })
        {
            Require(WindowMessage(host, 0x020A, WheelParameter(delta)) == IntPtr.Zero,
                "window wheel must be consumed without default forwarding");
            Require(delivered[^1] == new SuppressedMouseInput(null, null, delta, "window"),
                "direct window scrolling lost its sign or sub-notch precision");
        }
        Require(delivered.Count == 6, "direct input was duplicated or dropped");
        WindowMessage(host, 0x024E, WheelParameter(-3));
        Require(delivered.Count == 7 && delivered[^1].WheelDelta == -3,
            "pointer wheel did not use the same vertical scroll route");
    }

    public static void ControlLifecycle()
    {
        var captured = false;
        var count = 0;
        using var host = CreateHost(_ => count++, () => captured);
        SetVisible(host, true);
        WindowMessage(host, 0x020A, WheelParameter(120));
        Require(count == 0 && HitTest(host) == -1, "Windows control intercepted scroll input");
        captured = true;
        WindowMessage(host, 0x020A, WheelParameter(120));
        Require(count == 1 && HitTest(host) == 1, "Android entry did not acquire the receiver");
        host.ReleaseScrollCapture();
        WindowMessage(host, 0x020A, WheelParameter(120));
        Require(count == 1 && HitTest(host) == -1, "late wheel survived receiver release");
        SetVisible(host, true);
        captured = false;
        WindowMessage(host, 0x020A, WheelParameter(120));
        Require(count == 1 && HitTest(host) == -1, "ended control kept capturing while hide was pending");
        captured = true;
        host.Dispose();
        WindowMessage(host, 0x020A, WheelParameter(120));
        Require(count == 1 && HitTest(host) == -1, "disposed receiver forwarded stale scrolling");
    }

    public static void OrdinaryWheelStillConsumed()
    {
        var delivered = new List<SuppressedMouseInput>();
        using var host = CreateHost(delivered.Add, () => true);
        SetVisible(host, true);
        var dataType = typeof(RawMouseInputHost).GetNestedType("LowLevelMouseData", BindingFlags.NonPublic)!;
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf(dataType));
        try
        {
            var data = Activator.CreateInstance(dataType)!;
            dataType.GetField("MouseData")!.SetValue(data, unchecked((uint)-120 << 16));
            Marshal.StructureToPtr(data, buffer, false);
            var hook = typeof(RawMouseInputHost).GetMethod("MouseHookProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var consumed = (IntPtr)hook.Invoke(host, [0, new IntPtr(0x020A), buffer])!;
            Require(consumed == new IntPtr(1) && delivered.Count == 1 && delivered[0].Source == "hook",
                "ordinary wheel must be consumed by the hook before it can become a window message");
            // A separate direct touchpad event with the same delta is valid; no
            // time-based de-duplication should discard it.
            WindowMessage(host, 0x020A, WheelParameter(-120));
            Require(delivered.Count == 2 && delivered[1].Source == "window", "distinct touchpad input was discarded");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static void KeepsFocusAndAxes()
    {
        var delivered = new List<SuppressedMouseInput>();
        using var host = CreateHost(delivered.Add, () => true);
        SetVisible(host, true);
        Require(WindowMessage(host, 0x0021, IntPtr.Zero) == new IntPtr(3), "receiver requested focus activation");
        foreach (var message in new uint[] { 0x020E, 0x024F })
        {
            Require(WindowMessage(host, message, WheelParameter(120)) == IntPtr.Zero,
                "horizontal input escaped the receiver");
        }
        WindowMessage(host, 0x020A, WheelParameter(0));
        Require(delivered.Count == 2 && delivered.All(input => input.WheelDelta == 0 && input.HorizontalWheelDelta == 120),
            "horizontal or zero input became a vertical scroll");
        foreach (var point in new[] { new ScreenPoint(-1920, -1080), new ScreenPoint(0, 0), new ScreenPoint(3839, 2159) })
        {
            var bounds = RawMouseInputHost.ScrollCaptureBounds(point);
            Require(bounds.Left < point.X && bounds.Right > point.X && bounds.Top < point.Y && bounds.Bottom > point.Y,
                "receiver missed the clipped point on a display edge");
            Require(bounds.Width == 32 && bounds.Height == 32, "receiver unnecessarily covers the desktop");
        }
    }

    private static RawMouseInputHost CreateHost(Action<SuppressedMouseInput> deliver, Func<bool> captured) =>
        new(_ => { }, deliver, _ => { }, () => { }, captured);

    private static void SetVisible(RawMouseInputHost host, bool visible) =>
        typeof(RawMouseInputHost).GetField("_scrollCaptureVisible", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(host, visible);

    private static IntPtr WindowMessage(RawMouseInputHost host, uint message, IntPtr wParam) =>
        (IntPtr)typeof(RawMouseInputHost).GetMethod("WindowProc", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(host, [IntPtr.Zero, message, wParam, IntPtr.Zero])!;

    private static int HitTest(RawMouseInputHost host) => WindowMessage(host, 0x0084, IntPtr.Zero).ToInt32();
    private static IntPtr WheelParameter(int delta) => new(unchecked((long)((uint)(ushort)delta << 16) | 0x0004));
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
