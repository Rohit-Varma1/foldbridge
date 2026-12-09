namespace FoldBridge.Windows;

internal enum FoldBridgeConnectionMode
{
    Usb,
    WirelessAdb,
}

internal sealed record FoldBridgeConnectionOptions(
    FoldBridgeConnectionMode Mode,
    string? WirelessEndpoint = null,
    string? DeviceSerial = null)
{
    public static FoldBridgeConnectionOptions Usb { get; } =
        new(FoldBridgeConnectionMode.Usb);

    public string TransportName => Mode == FoldBridgeConnectionMode.WirelessAdb
        ? "Wi-Fi"
        : "USB";

    public static bool TryNormalizeEndpoint(
        string? value,
        out string? normalized,
        out string? error)
    {
        normalized = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value)) return true;

        var candidate = value.Trim();
        if (
            candidate.Any(char.IsWhiteSpace) ||
            candidate.Contains('/') ||
            candidate.Contains('@') ||
            candidate.Contains('?') ||
            candidate.Contains('#')
        )
        {
            error = "Use the Wireless debugging address as host:port, for example 192.168.1.20:37123.";
            return false;
        }

        if (
            !Uri.TryCreate($"tcp://{candidate}", UriKind.Absolute, out var uri) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            uri.Port is <= 0 or > 65_535
        )
        {
            error = "Use the Wireless debugging address as host:port, for example 192.168.1.20:37123.";
            return false;
        }

        normalized = candidate;
        return true;
    }
}
