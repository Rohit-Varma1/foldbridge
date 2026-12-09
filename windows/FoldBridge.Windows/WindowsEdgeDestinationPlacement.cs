namespace FoldBridge.Windows;

internal static class WindowsEdgeDestinationPlacement
{
    public static ScreenPoint AtEdge(
        ScreenRect display,
        HandoffEdge edge,
        int width,
        int height,
        int inset = 12)
    {
        var safeWidth = Math.Max(1, width);
        var safeHeight = Math.Max(1, height);
        var safeInset = Math.Max(0, inset);
        return edge switch
        {
            HandoffEdge.Left => new ScreenPoint(
                display.Left + safeInset,
                display.Top + (display.Height - safeHeight) / 2),
            HandoffEdge.Right => new ScreenPoint(
                display.Right - safeWidth - safeInset,
                display.Top + (display.Height - safeHeight) / 2),
            HandoffEdge.Top => new ScreenPoint(
                display.Left + (display.Width - safeWidth) / 2,
                display.Top + safeInset),
            HandoffEdge.Bottom => new ScreenPoint(
                display.Left + (display.Width - safeWidth) / 2,
                display.Bottom - safeHeight - safeInset),
            _ => throw new ArgumentOutOfRangeException(nameof(edge)),
        };
    }
}
