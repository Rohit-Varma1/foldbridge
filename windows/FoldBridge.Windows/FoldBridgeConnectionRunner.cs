namespace FoldBridge.Windows;

internal enum FoldBridgeConnectionState
{
    Stopped,
    Connecting,
    Reconnecting,
    Active,
    Error,
}

internal sealed record FoldBridgeConnectionStatus(
    FoldBridgeConnectionState State,
    string Summary,
    string Detail);

internal sealed record FoldBridgeClipboardNotice(string Summary, string Detail);

internal sealed class FoldBridgeConnectionRunner
{
    private const int AndroidPort = 19_772;
    private WindowsEdgeHandoffSession? _activeHandoff;
    private readonly LiveInputSettings _inputSettings = new(
        HandoffConfiguration.DefaultPointerSpeedPercent,
        HandoffConfiguration.DefaultScrollSpeedPercent);

    public event Action<FoldBridgeConnectionStatus>? StatusChanged;
    public event Action<FoldBridgeClipboardNotice>? ClipboardNotice;

    public async Task RunAsync(
        HandoffConfiguration configuration,
        string? adbPath,
        FoldBridgeConnectionOptions connectionOptions,
        string? deviceSerial,
        CancellationToken cancellationToken)
    {
        AdbCommandRunner adb;
        try
        {
            Publish(FoldBridgeConnectionState.Connecting, "Connecting", "Locating ADB...");
            adb = await AdbConnectionTools.FindAsync(adbPath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(FoldBridgeConnectionState.Stopped, "Stopped", "FoldBridge is not controlling the Fold.");
            return;
        }
        catch (Exception error)
        {
            PublishTerminalError(error);
            return;
        }

        var wirelessEndpoint = string.IsNullOrWhiteSpace(connectionOptions.WirelessEndpoint)
            ? null
            : connectionOptions.WirelessEndpoint.Trim();
        var preferredSerial = deviceSerial;
        var preferredLabel = deviceSerial;
        var connectedOnce = false;
        var reconnectAttempt = 0;
        var autoStart = new PhoneAutoStartPolicy();
        DiagnosticLog.Write(
            "connection",
            $"transport={connectionOptions.Mode};" +
            $"manualEndpointPresent={wirelessEndpoint is not null}");

        while (!cancellationToken.IsCancellationRequested)
        {
            var sessionStopRequested = 0;
            string? resolvedSerial = null;
            var phoneNotListening = false;
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            try
            {
                var pendingState = connectedOnce
                    ? FoldBridgeConnectionState.Reconnecting
                    : FoldBridgeConnectionState.Connecting;
                Publish(
                    pendingState,
                    connectedOnce ? "Reconnecting" : "Connecting",
                    preferredLabel is null
                        ? $"Finding your Fold over {connectionOptions.TransportName}..."
                        : $"Finding {preferredLabel} over {connectionOptions.TransportName}...");
                AdbDevice device;
                try
                {
                    device = connectionOptions.Mode == FoldBridgeConnectionMode.WirelessAdb
                        ? await ResolveWirelessDeviceAsync(
                            adb,
                            deviceSerial,
                            wirelessEndpoint,
                            sessionCancellation.Token)
                        : AdbDeviceDiscovery.Select(
                            await AdbDeviceDiscovery.ListAsync(adb, sessionCancellation.Token),
                            preferredSerial,
                            FoldBridgeConnectionMode.Usb);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    autoStart.PhoneMissing();
                    throw;
                }
                resolvedSerial = device.Serial;
                if (connectionOptions.Mode == FoldBridgeConnectionMode.Usb)
                {
                    preferredSerial ??= device.Serial;
                }
                preferredLabel = DeviceLabel(device);
                if (
                    connectionOptions.Mode == FoldBridgeConnectionMode.WirelessAdb &&
                    !await AdbConnectionTools.EnsureBurstModeAsync(
                        adb,
                        device.Serial,
                        sessionCancellation.Token)
                )
                {
                    Publish(
                        pendingState,
                        connectedOnce ? "Reconnecting" : "Connecting",
                        "Restarting ADB for smoother wireless movement...");
                    continue;
                }

                Publish(
                    pendingState,
                    connectedOnce ? "Reconnecting" : "Connecting",
                    $"Opening {connectionOptions.TransportName} bridge to {preferredLabel}...");
                await using var forward = await AdbForwardLease.CreateAsync(
                    adb,
                    device.Serial,
                    AndroidPort,
                    sessionCancellation.Token);
                await using var client = new FoldBridgeProtocolClient();
                await client.ConnectAsync(forward.HostPort, sessionCancellation.Token);
                try
                {
                    await client.HandshakeAsync(
                        Guid.NewGuid().ToString("N"),
                        sessionCancellation.Token);
                }
                catch (IOException)
                {
                    // ADB accepts the forward even when nothing listens on the phone, then
                    // closes it before the handshake reply.
                    phoneNotListening = true;
                    throw;
                }

                await using var imeLease = await AndroidImeLease.TryCreateAsync(
                    adb,
                    device.Serial,
                    sessionCancellation.Token);
                await using var handoff = new WindowsEdgeHandoffSession(
                    client,
                    imeLease,
                    () =>
                    {
                        Interlocked.Exchange(ref sessionStopRequested, 1);
                        sessionCancellation.Cancel();
                    },
                    configuration,
                    notice => ClipboardNotice?.Invoke(notice),
                    _inputSettings);
                Volatile.Write(ref _activeHandoff, handoff);
                try
                {
                    connectedOnce = true;
                    autoStart.PhoneConnected();
                    reconnectAttempt = 0;
                    Publish(
                        FoldBridgeConnectionState.Active,
                        "FoldBridge is active",
                        $"{preferredLabel} • {configuration.Display.DeviceName} • " +
                        $"{connectionOptions.TransportName} • " +
                        $"Fold on the {configuration.WindowsEdge.ToWireName()}");
                    await handoff.RunAsync(sessionCancellation.Token);

                    if (Volatile.Read(ref sessionStopRequested) == 0)
                    {
                        throw new InvalidOperationException(
                            "The FoldBridge input session ended unexpectedly");
                    }
                }
                finally
                {
                    handoff.ReleaseInputCapture();
                    Interlocked.CompareExchange(ref _activeHandoff, null, handoff);
                }
            }
            catch (OperationCanceledException) when (
                cancellationToken.IsCancellationRequested ||
                Volatile.Read(ref sessionStopRequested) != 0)
            {
                break;
            }
            catch (Exception) when (
                cancellationToken.IsCancellationRequested ||
                Volatile.Read(ref sessionStopRequested) != 0)
            {
                // A locally aborted socket can surface as a transport exception instead of
                // OperationCanceledException. Explicit Stop must still be terminal.
                break;
            }
            catch (Exception error)
            {
                if (phoneNotListening && resolvedSerial is not null)
                {
                    if (autoStart.PhoneNotListening())
                    {
                        Publish(
                            connectedOnce
                                ? FoldBridgeConnectionState.Reconnecting
                                : FoldBridgeConnectionState.Connecting,
                            connectedOnce ? "Reconnecting" : "Connecting",
                            $"Turning on FoldBridge on {preferredLabel ?? "the phone"}...");
                        if (await StartFoldBridgeOnPhoneAsync(adb, resolvedSerial, cancellationToken))
                        {
                            // Give the phone a moment to open its listener, then connect at once.
                            try
                            {
                                await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken);
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                break;
                            }
                            continue;
                        }
                    }
                    else if (autoStart.LeftOffOnPhone)
                    {
                        DiagnosticLog.Write("connection", "autoStart=skipped;reason=turned_off_on_phone");
                    }
                }

                if (!IsRetryableConnectionFailure(error))
                {
                    PublishTerminalError(error);
                    return;
                }

                reconnectAttempt++;
                var delay = ReconnectDelayForAttempt(reconnectAttempt);
                DiagnosticLog.Write(
                    "connection",
                    $"finish=retrying;attempt={reconnectAttempt};" +
                    $"delayMs={(int)delay.TotalMilliseconds};" +
                    $"errorType={error.GetType().Name};site={ErrorSite(error)};" +
                    $"message={error.Message}");
                var waitingForAndroidInput = error is AndroidInputUnavailableException;
                Publish(
                    FoldBridgeConnectionState.Reconnecting,
                    waitingForAndroidInput
                        ? "Android Accessibility unavailable — reconnecting"
                        : connectedOnce
                        ? $"{connectionOptions.TransportName} disconnected — waiting for Fold"
                        : "Waiting for Fold",
                    waitingForAndroidInput
                        ? $"Windows input was released safely. Retrying in {(int)delay.TotalSeconds}s."
                        : $"Reconnects automatically over {connectionOptions.TransportName} when " +
                            $"{preferredLabel ?? "the Fold"} is available. " +
                            $"Next check in {(int)delay.TotalSeconds}s.");
                try
                {
                    await Task.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        ReleaseInputCapture();
        Publish(FoldBridgeConnectionState.Stopped, "Stopped", "FoldBridge is not controlling the Fold.");
    }

    internal void UpdateInputSpeeds(int pointerSpeedPercent, int scrollSpeedPercent)
    {
        _inputSettings.Update(pointerSpeedPercent, scrollSpeedPercent);
        DiagnosticLog.Write(
            "settings",
            $"finish=live_speed_update;pointerPercent=" +
            $"{HandoffConfiguration.NormalizePointerSpeedPercent(pointerSpeedPercent)};" +
            $"scrollPercent={HandoffConfiguration.NormalizeScrollSpeedPercent(scrollSpeedPercent)}");
    }

    internal void ReleaseInputCapture()
    {
        Volatile.Read(ref _activeHandoff)?.ReleaseInputCapture();
        // Covers the narrow race before/after the active-session reference changes.
        WindowsCursorGate.ForceSystemRelease();
    }

    /// <summary>Asks the phone over ADB to switch FoldBridge on in the background.</summary>
    private static async Task<bool> StartFoldBridgeOnPhoneAsync(
        AdbCommandRunner adb,
        string serial,
        CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var result = await adb.RunAsync(PhoneAutoStart.StartArguments(serial), timeout.Token);
            var output = $"{result.StandardOutput} {result.StandardError}";
            var ok = PhoneAutoStart.Succeeded(result.ExitCode, output);
            var detail = ok
                ? string.Empty
                : $";adb={output.ReplaceLineEndings(" ")[..Math.Min(160, output.ReplaceLineEndings(" ").Length)]}";
            DiagnosticLog.Write(
                "connection",
                $"autoStart={(ok ? "sent" : "refused")};elapsedMs={Environment.TickCount64 - started}{detail}");
            return ok;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            DiagnosticLog.Write("connection", $"autoStart=failed;errorType={error.GetType().Name}");
            return false;
        }
    }

    internal static TimeSpan ReconnectDelayForAttempt(int attempt) =>
        TimeSpan.FromSeconds(Math.Clamp(attempt + 1, 2, 5));

    private static string ErrorSite(Exception error)
    {
        var method = error.TargetSite;
        if (method is null) return "unknown";
        var typeName = method.DeclaringType?.Name;
        return string.IsNullOrWhiteSpace(typeName) ? method.Name : $"{typeName}.{method.Name}";
    }

    private static async Task<AdbDevice> ResolveWirelessDeviceAsync(
        AdbCommandRunner adb,
        string? requestedSerial,
        string? manualEndpoint,
        CancellationToken cancellationToken)
    {
        var discovered = await AdbDeviceDiscovery.ListAsync(adb, cancellationToken);
        if (string.IsNullOrWhiteSpace(requestedSerial))
        {
            var automatic = AdbDeviceDiscovery.TrySelectSingleAuthorizedWireless(discovered);
            if (automatic is not null)
            {
                DiagnosticLog.Write(
                    "connection",
                    "wirelessResolution=automatic_discovery;manualEndpointSkipped=true");
                return automatic;
            }
        }
        else
        {
            // The phone chosen in Settings, or the same phone on a new Wireless debugging port.
            // Never another phone: FoldBridge would take it over and turn FoldBridge on there.
            var chosen = discovered.FirstOrDefault(device =>
                    device.IsAuthorized &&
                    string.Equals(device.Serial, requestedSerial, StringComparison.Ordinal)) ??
                discovered.FirstOrDefault(device =>
                    device.IsAuthorized &&
                    AdbDeviceDiscovery.IsWirelessSerial(device.Serial) &&
                    AdbDeviceDiscovery.IsSameWirelessPhone(device.Serial, requestedSerial));
            if (chosen is not null)
            {
                DiagnosticLog.Write("connection", "wirelessResolution=chosen_phone");
                return chosen;
            }
        }

        if (string.IsNullOrWhiteSpace(manualEndpoint))
        {
            return AdbDeviceDiscovery.Select(
                discovered,
                requestedSerial,
                FoldBridgeConnectionMode.WirelessAdb);
        }

        try
        {
            await AdbConnectionTools.ConnectWirelessAsync(
                adb,
                manualEndpoint,
                cancellationToken);
        }
        catch (Exception connectError) when (connectError is not OperationCanceledException)
        {
            // mDNS discovery can complete while a stale saved address is being tried. Refresh
            // once before surfacing the direct-connect error so a newly advertised endpoint wins.
            discovered = await AdbDeviceDiscovery.ListAsync(adb, cancellationToken);
            if (string.IsNullOrWhiteSpace(requestedSerial))
            {
                var automatic = AdbDeviceDiscovery.TrySelectSingleAuthorizedWireless(discovered);
                if (automatic is not null)
                {
                    DiagnosticLog.Write(
                        "connection",
                        "wirelessResolution=automatic_after_manual_failure");
                    return automatic;
                }
            }

            throw new InvalidOperationException(
                $"Wireless ADB could not use the saved address '{manualEndpoint}'. " +
                "If this network blocks automatic discovery, enter Android's current " +
                "Wireless debugging address in Settings.",
                connectError);
        }

        discovered = await AdbDeviceDiscovery.ListAsync(adb, cancellationToken);
        DiagnosticLog.Write("connection", "wirelessResolution=manual_endpoint");
        return AdbDeviceDiscovery.Select(
            discovered,
            requestedSerial ?? manualEndpoint,
            FoldBridgeConnectionMode.WirelessAdb);
    }

    internal static bool IsRetryableConnectionFailure(Exception error)
    {
        if (error is OperationCanceledException) return false;
        var message = error.Message;
        return !message.StartsWith("Build mismatch:", StringComparison.Ordinal) &&
            !message.Contains("unsupported protocol", StringComparison.OrdinalIgnoreCase) &&
            !message.StartsWith("Multiple authorized", StringComparison.Ordinal);
    }

    private void PublishTerminalError(Exception error)
    {
        DiagnosticLog.Write(
            "connection",
            $"finish=failed;errorType={error.GetType().Name};message={error.Message}");
        Publish(FoldBridgeConnectionState.Error, "Connection failed", error.Message);
    }

    private void Publish(FoldBridgeConnectionState state, string summary, string detail) =>
        StatusChanged?.Invoke(new FoldBridgeConnectionStatus(state, summary, detail));

    private static string DeviceLabel(AdbDevice device) => AdbDeviceDiscovery.Label(device);
}
