namespace FoldBridge.Windows;

internal static class AdbDeviceDiscovery
{
    public static async Task<IReadOnlyList<AdbDevice>> ListAsync(
        AdbCommandRunner adb,
        CancellationToken cancellationToken)
    {
        var result = await adb.RunAsync(new[] { "devices", "-l" }, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"ADB device discovery failed: {UsefulError(result)}");
        }

        return result.StandardOutput
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line =>
                !line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) &&
                !line.StartsWith('*'))
            .Select(ParseLine)
            .Where(device => device is not null)
            .Cast<AdbDevice>()
            .ToArray();
    }

    public static AdbDevice Select(
        IReadOnlyList<AdbDevice> devices,
        string? requestedSerial,
        FoldBridgeConnectionMode mode = FoldBridgeConnectionMode.Usb)
    {
        var matchingTransport = devices
            .Where(device => IsWirelessSerial(device.Serial) ==
                (mode == FoldBridgeConnectionMode.WirelessAdb))
            .ToArray();

        if (!string.IsNullOrWhiteSpace(requestedSerial))
        {
            var requested = matchingTransport.FirstOrDefault(
                device => string.Equals(device.Serial, requestedSerial, StringComparison.Ordinal));
            if (requested is null)
            {
                throw new InvalidOperationException($"ADB device '{requestedSerial}' was not found");
            }

            if (!requested.IsAuthorized)
            {
                throw new InvalidOperationException(
                    $"ADB device '{requested.Serial}' is {requested.State}; approve debugging on Android");
            }

            return requested;
        }

        var authorized = matchingTransport.Where(device => device.IsAuthorized).ToArray();
        return authorized.Length switch
        {
            1 => authorized[0],
            > 1 when mode == FoldBridgeConnectionMode.WirelessAdb =>
                throw new InvalidOperationException(
                    "Multiple authorized wireless Android devices were found. Enter the Fold's current Wireless debugging address in Settings."),
            > 1 => throw new InvalidOperationException(
                "Multiple authorized USB Android devices were found. Disconnect the devices FoldBridge should not control."),
            _ when matchingTransport.Length > 0 => throw new InvalidOperationException(
                $"No authorized ADB device found. Current states: {string.Join(", ", matchingTransport.Select(device => $"{device.Serial}={device.State}"))}"),
            _ when mode == FoldBridgeConnectionMode.WirelessAdb =>
                throw new InvalidOperationException(
                    "No wireless ADB device found. Enable Wireless debugging, keep Windows and Android on the same Wi-Fi, then pair the Fold."),
            _ => throw new InvalidOperationException(
                "No ADB device found. Connect the Fold by USB and enable USB debugging"),
        };
    }

    internal static AdbDevice? TrySelectSingleAuthorizedWireless(
        IReadOnlyList<AdbDevice> devices)
    {
        var authorized = devices
            .Where(device => IsWirelessSerial(device.Serial) && device.IsAuthorized)
            .Take(2)
            .ToArray();
        return authorized.Length == 1 ? authorized[0] : null;
    }

    /// <summary>
    /// True when two wireless serials are the same phone on a new Wireless debugging port
    /// (same host, different port). A chosen phone never falls back to a different phone.
    /// </summary>
    internal static bool IsSameWirelessPhone(string serial, string chosenSerial)
    {
        if (string.Equals(serial, chosenSerial, StringComparison.Ordinal)) return true;
        var host = WirelessHost(serial);
        return host is not null && string.Equals(host, WirelessHost(chosenSerial), StringComparison.OrdinalIgnoreCase);
    }

    private static string? WirelessHost(string serial)
    {
        var colon = serial.LastIndexOf(':');
        return colon > 0 ? serial[..colon] : null;
    }

    /// <summary>The phone model ADB reports, with spaces ("Pixel 11 Pro"), or the serial.</summary>
    internal static string Label(AdbDevice device)
    {
        var model = device.Description
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(part => part.StartsWith("model:", StringComparison.Ordinal))?
            .Substring("model:".Length);
        return string.IsNullOrWhiteSpace(model) ? device.Serial : model.Replace('_', ' ');
    }

    internal static bool IsWirelessSerial(string serial) =>
        serial.Contains(':', StringComparison.Ordinal) ||
        serial.Contains("_adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase);

    private static AdbDevice? ParseLine(string line)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        return new AdbDevice(parts[0], parts[1], string.Join(' ', parts.Skip(2)));
    }

    private static string UsefulError(ProcessResult result) =>
        string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput
            : result.StandardError;
}
