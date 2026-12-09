namespace FoldBridge.Windows;

internal static class AdbConnectionTools
{
    private static int _burstModeRestartAttempted;

    /// <summary>
    /// Returns false after restarting the ADB server so it comes back with burst mode. A
    /// running server keeps the environment it started with, so one left by an earlier
    /// FoldBridge or another tool never negotiates delayed acks. The server is restarted only
    /// when it lacks burst mode itself, at most once per run; an ADB too old to support burst
    /// mode, or a phone without delayed acks, is logged and left alone.
    /// </summary>
    public static async Task<bool> EnsureBurstModeAsync(
        AdbCommandRunner adb,
        string serial,
        CancellationToken cancellationToken)
    {
        var device = await adb.RunAsync(new[] { "-s", serial, "features" }, cancellationToken);
        if (device.ExitCode == 0 && HasDelayedAck(device.StandardOutput))
        {
            DiagnosticLog.Write("connection", "adbDelayedAck=True");
            return true;
        }

        var host = await adb.RunAsync(new[] { "host-features" }, cancellationToken);
        var hostBurstMode = host.ExitCode == 0 && HasDelayedAck(host.StandardOutput);
        DiagnosticLog.Write("connection", $"adbDelayedAck=False;hostBurstMode={hostBurstMode}");
        if (hostBurstMode) return true; // The phone itself does not offer delayed acks.
        if (Interlocked.Exchange(ref _burstModeRestartAttempted, 1) == 1)
        {
            DiagnosticLog.Write(
                "connection",
                "finish=burst_mode_unavailable;reason=adb_too_old;fix=update_android_platform_tools");
            return true;
        }

        await adb.RunAsync(new[] { "kill-server" }, cancellationToken);
        DiagnosticLog.Write("connection", "finish=adb_server_restarted;reason=enable_burst_mode");
        return false;
    }

    /// <summary>The platform-tools release line, such as "Version 37.0.0-14910828".</summary>
    internal static string VersionLine(string versionOutput) =>
        versionOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => line.StartsWith("Version ", StringComparison.Ordinal))
            ?? "unknown";

    internal static bool HasDelayedAck(string featuresOutput) =>
        featuresOutput
            .Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains("delayed_ack", StringComparer.Ordinal);

    public static async Task<AdbCommandRunner> FindAsync(
        string? explicitPath,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (var candidate in AdbLocator.Candidates(explicitPath).Distinct())
        {
            try
            {
                var runner = new AdbCommandRunner(candidate);
                var result = await runner.RunAsync(new[] { "version" }, cancellationToken);
                if (result.ExitCode == 0)
                {
                    DiagnosticLog.Write("connection", $"adbPath={candidate};adbVersion={VersionLine(result.StandardOutput)}");
                    return runner;
                }
                failures.Add($"{candidate}: exit code {result.ExitCode}");
            }
            catch (InvalidOperationException error)
            {
                failures.Add(error.Message);
            }
        }

        throw new InvalidOperationException(
            "ADB was not found. Choose adb.exe in FoldBridge Settings. " +
            $"Tried: {string.Join("; ", failures)}");
    }

    public static async Task ConnectWirelessAsync(
        AdbCommandRunner adb,
        string endpoint,
        CancellationToken cancellationToken)
    {
        var result = await adb.RunAsync(
            new[] { "connect", endpoint },
            cancellationToken);
        var response = UsefulResponse(result);
        if (
            result.ExitCode == 0 &&
            (response.Contains("connected to", StringComparison.OrdinalIgnoreCase) ||
             response.Contains("already connected", StringComparison.OrdinalIgnoreCase))
        ) return;

        throw new InvalidOperationException(
            "Wireless ADB could not reach the Fold. Confirm Wireless debugging is on, " +
            "both devices are on the same Wi-Fi, and the connection address is current. " +
            $"ADB: {response}");
    }

    public static async Task PairWirelessAsync(
        AdbCommandRunner adb,
        string pairingEndpoint,
        string pairingCode,
        CancellationToken cancellationToken)
    {
        var result = await adb.RunAsync(
            new[] { "pair", pairingEndpoint },
            cancellationToken,
            standardInput: pairingCode);
        var response = UsefulResponse(result);
        if (
            result.ExitCode == 0 &&
            response.Contains("successfully paired", StringComparison.OrdinalIgnoreCase)
        ) return;

        throw new InvalidOperationException(
            "Wireless pairing failed. Reopen 'Pair device with pairing code' on Android " +
            $"and use its current address and six-digit code. ADB: {response}");
    }

    private static string UsefulResponse(ProcessResult result)
    {
        var response = string.Join(
            " ",
            new[] { result.StandardOutput, result.StandardError }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(response) ? $"exit code {result.ExitCode}" : response;
    }
}
