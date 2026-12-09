namespace FoldBridge.Windows;

internal sealed record AdbDevice(string Serial, string State, string Description)
{
    public bool IsAuthorized => string.Equals(State, "device", StringComparison.Ordinal);
}
