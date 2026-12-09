using FoldBridge.Windows;

internal static class HorizontalSwipeTests
{
    public static void OneSwipePerBurst()
    {
        var gate = new HorizontalSwipeGate();
        Require(gate.Horizontal(20, 0) == 0 && gate.Horizontal(20, 10) == 0, "small movements fired early");
        Require(gate.Horizontal(20, 20) == -1, "rightward viewport input did not swipe content left");
        for (var t = 30; t < 1000; t += 10)
            Require(gate.Horizontal(t % 20 == 0 ? 120 : -120, t) == 0, "inertia or reversal fired another swipe");
        Require(!gate.Vertical(5, 1000), "horizontal gesture tail also scrolled the list vertically");
        Require(gate.Horizontal(-60, 1240) == 1, "fresh opposite gesture did not swipe right");
    }

    public static void RejectsVerticalNoiseAndReversals()
    {
        var gate = new HorizontalSwipeGate();
        Require(gate.Vertical(120, 0), "ordinary vertical scroll was delayed");
        Require(gate.Horizontal(120, 10) == 0, "vertical scroll's horizontal noise dismissed an item");
        Require(gate.Vertical(-120, 20), "vertical gesture changed axes midway");
        gate.Reset();
        Require(gate.Horizontal(40, 0) == 0 && gate.Horizontal(-40, 10) == 0,
            "opposite tentative movement was counted as swipe intent");
        Require(gate.Vertical(40, 20), "vertical motion was dropped before a horizontal decision");
        Require(gate.Horizontal(60, 30) == 0, "ambiguous diagonal movement dismissed an item");
        Require(gate.Horizontal(20, 40) == -1, "dominant horizontal intent never triggered");
    }

    public static void ResetsBetweenControlSessions()
    {
        var gate = new HorizontalSwipeGate();
        Require(gate.Horizontal(40, 0) == 0, "partial motion fired");
        gate.Reset();
        Require(gate.Horizontal(40, 10) == 0, "previous handoff contributed swipe intent");
        Require(gate.Horizontal(20, 20) == -1, "new handoff did not fire");
        gate.Reset();
        Require(gate.Vertical(120, 30), "horizontal lock survived control release");
        Require(gate.Horizontal(-60, 270) == 1, "idle gesture boundary was not reset");
    }

    public static void HorizontalInputRoutesKeepTheirAxis()
    {
        foreach (var delta in new[] { -120, -1, 1, 120 })
        {
            var data = unchecked((uint)(ushort)delta << 16);
            var hook = RawMouseInputHost.TranslateSuppressedInput(0x020E, data);
            Require(hook.WheelDelta == 0 && hook.HorizontalWheelDelta == delta, "hook lost horizontal axis or sign");
            foreach (var message in new uint[] { 0x020E, 0x024F })
            {
                var window = RawMouseInputHost.TranslateWindowWheel(message, new IntPtr(data));
                Require(window.WheelDelta == 0 && window.HorizontalWheelDelta == delta, "window lost horizontal axis or sign");
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
