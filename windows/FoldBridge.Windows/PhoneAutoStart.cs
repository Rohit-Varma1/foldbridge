namespace FoldBridge.Windows;

/// <summary>
/// Decides when the desktop switches FoldBridge on on the phone over ADB. Same rules as the Mac
/// companion's PhoneAutoStartPolicy:
/// the phone is reachable but FoldBridge is not listening: start it, once per streak.
/// FoldBridge stopped listening while this desktop was connected: the user (or a crash) turned
/// it off on the phone, so leave it off until the phone drops off ADB or a new run starts.
/// </summary>
internal sealed class PhoneAutoStartPolicy
{
    private bool _triedThisStreak;
    private bool _wasConnected;

    public bool LeftOffOnPhone { get; private set; }

    /// <summary>The handshake succeeded.</summary>
    public void PhoneConnected()
    {
        _wasConnected = true;
        _triedThisStreak = false;
    }

    /// <summary>ADB could not find the phone (restart, out of range, cable out).</summary>
    public void PhoneMissing()
    {
        LeftOffOnPhone = false;
        _triedThisStreak = false;
        _wasConnected = false;
    }

    /// <summary>
    /// The phone is on ADB but FoldBridge is not listening. True when the desktop should send
    /// the start command now.
    /// </summary>
    public bool PhoneNotListening()
    {
        if (_wasConnected)
        {
            LeftOffOnPhone = true;
            _wasConnected = false;
        }
        if (LeftOffOnPhone || _triedThisStreak) return false;
        _triedThisStreak = true;
        return true;
    }
}

internal static class PhoneAutoStart
{
    public const string Package = "com.rohitvarma.foldbridge.control";
    public const string Service = "com.rohitvarma.foldbridge.transport.FoldBridgeService";

    /// <summary>
    /// <c>adb -s serial</c> arguments that turn FoldBridge on in the background. Only the ADB
    /// shell may start this service (the phone app guards it with the DUMP permission).
    /// </summary>
    public static string[] StartArguments(string serial) =>
    [
        "-s", serial, "shell", "am", "start-foreground-service",
        "-n", $"{Package}/{Service}",
        "-a", "com.rohitvarma.foldbridge.action.START",
        "--es", "source", "desktop",
    ];

    /// <summary>
    /// <c>am</c> prints "Error: ..." (and may still exit 0) when the phone refuses, for example
    /// an older FoldBridge whose service is not exported.
    /// </summary>
    public static bool Succeeded(int exitCode, string output) =>
        exitCode == 0 &&
        !output.Contains("Error", StringComparison.Ordinal) &&
        !output.Contains("Exception", StringComparison.Ordinal);
}
