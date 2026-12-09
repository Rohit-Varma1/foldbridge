using System.Diagnostics;

namespace FoldBridge.Windows;

/// <summary>
/// Decides when to keep the wireless link to the phone awake. A phone's Wi-Fi radio naps when
/// traffic pauses, and the next message waits for it to wake: over a relayed path, round trips
/// measured 150-400 ms with traffic every 250 ms or more, but about 50 ms with traffic every
/// 100 ms or less. Keep-alives are sent only while the phone has control, shortly after it
/// returns control, and while the Windows cursor is near a phone edge, so an idle desktop never
/// keeps the phone awake.
/// </summary>
internal sealed class LinkWarmth
{
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromMilliseconds(60);
    internal const int NearEdgeDistance = 600;
    private static readonly TimeSpan NearEdgeHold = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan AfterExitHold = TimeSpan.FromSeconds(3);

    private long _warmUntilTimestamp;

    public void CursorMoved(IReadOnlyList<HandoffRoute> routes, ScreenPoint cursor, long nowTimestamp)
    {
        if (IsNearEntryEdge(routes, cursor)) Extend(nowTimestamp, NearEdgeHold);
    }

    public void ControlReturned(long nowTimestamp) => Extend(nowTimestamp, AfterExitHold);

    public bool ShouldKeepWarm(bool phoneHasControl, long nowTimestamp) =>
        phoneHasControl || nowTimestamp < Interlocked.Read(ref _warmUntilTimestamp);

    internal static bool IsNearEntryEdge(IReadOnlyList<HandoffRoute> routes, ScreenPoint cursor)
    {
        foreach (var route in routes)
        {
            var bounds = route.Display.Bounds;
            if (!bounds.Contains(cursor)) continue;
            var distance = route.WindowsEdge switch
            {
                HandoffEdge.Left => cursor.X - bounds.Left,
                HandoffEdge.Right => bounds.Right - 1 - cursor.X,
                HandoffEdge.Top => cursor.Y - bounds.Top,
                HandoffEdge.Bottom => bounds.Bottom - 1 - cursor.Y,
                _ => int.MaxValue,
            };
            if (distance <= NearEdgeDistance) return true;
        }
        return false;
    }

    private void Extend(long nowTimestamp, TimeSpan hold)
    {
        var until = nowTimestamp + (long)(hold.TotalSeconds * Stopwatch.Frequency);
        var current = Interlocked.Read(ref _warmUntilTimestamp);
        while (until > current)
        {
            var observed = Interlocked.CompareExchange(ref _warmUntilTimestamp, until, current);
            if (observed == current) return;
            current = observed;
        }
    }
}
