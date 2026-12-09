namespace FoldBridge.Windows;

internal sealed record EdgeDestinationLabel(HandoffEdge Edge, string Label);

internal sealed record WindowsEdgeDestinationLabel(
    WindowsDisplay Display,
    HandoffEdge Edge,
    string Label);

internal static class EdgeDestinationLabels
{
    /// <summary>
    /// The "Phone" edge hints show only once the phone has answered the handshake. While
    /// FoldBridge is still looking for the phone, or after it drops, there is no phone past
    /// that edge, so the hints stay hidden.
    /// </summary>
    public static bool ShowsPhoneHints(FoldBridgeConnectionState state) =>
        state == FoldBridgeConnectionState.Active;

    public static IReadOnlyList<EdgeDestinationLabel> FromRoutes(
        IReadOnlyList<HandoffRoute> routes) =>
        routes
            .GroupBy(route => route.AndroidEdge)
            .Select(group => group.First())
            .Select(route => new EdgeDestinationLabel(route.AndroidEdge, LabelFor(route.Display)))
            .ToArray();

    public static IReadOnlyList<WindowsEdgeDestinationLabel> ForWindowsRoutes(
        IReadOnlyList<HandoffRoute> routes) =>
        routes
            .GroupBy(route => new { route.Display.DeviceName, route.WindowsEdge })
            .Select(group => group.First())
            .Select(route => new WindowsEdgeDestinationLabel(
                route.Display,
                route.WindowsEdge,
                PhoneLabel(route.WindowsEdge)))
            .ToArray();

    private static string LabelFor(WindowsDisplay display) =>
        display.IsPrimary ? "Laptop" : "Monitor";

    private static string PhoneLabel(HandoffEdge edge) => edge switch
    {
        HandoffEdge.Left => "←  Phone",
        HandoffEdge.Right => "Phone  →",
        HandoffEdge.Top => "↑  Phone",
        HandoffEdge.Bottom => "Phone  ↓",
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };
}
