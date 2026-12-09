namespace FoldBridge.Windows;

internal static class Program
{
    private const int AndroidPort = 19_772;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            var options = CommandLineOptions.Parse(args);
            if (options.ShowHelp)
            {
                CommandLineOptions.PrintHelp();
                return 0;
            }

            if (options.ListDisplays)
            {
                HandoffConfigurationStore.PrintDisplays(WindowsNative.GetDisplays());
                return 0;
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            var adb = await FindAdbAsync(options.AdbPath, cancellation.Token);
            Console.WriteLine($"ADB: {adb.AdbPath}");

            var devices = await AdbDeviceDiscovery.ListAsync(adb, cancellation.Token);
            var device = AdbDeviceDiscovery.Select(devices, options.DeviceSerial);
            Console.WriteLine($"Device: {device.Serial} ({DeviceLabel(device)})");
            Console.WriteLine("ADB: authorized");

            await using var forward = await AdbForwardLease.CreateAsync(
                adb,
                device.Serial,
                AndroidPort,
                cancellation.Token);
            Console.WriteLine(
                $"Forward: 127.0.0.1:{forward.HostPort} -> Android:127.0.0.1:{forward.AndroidPort}");

            await using var client = new FoldBridgeProtocolClient();
            Console.WriteLine("Socket: connecting");
            await client.ConnectAsync(forward.HostPort, cancellation.Token);
            Console.WriteLine("Socket: connected");

            var sessionId = Guid.NewGuid().ToString("N");
            await client.HandshakeAsync(sessionId, cancellation.Token);
            Console.WriteLine(
                $"Handshake: OK (protocol v{FoldBridgeProtocolClient.ProtocolVersion}, " +
                $"build {FoldBridgeProtocolClient.ProductVersion})");
            Console.WriteLine($"Android display: {client.DisplayWidth}x{client.DisplayHeight}");

            if (options.PointerDemo)
            {
                await RunPointerDemoAsync(client, cancellation.Token);
                await client.HeartbeatAsync(cancellation.Token);
                Console.WriteLine("Ping/Pong: OK");
                Console.WriteLine("Pointer demo: complete");
                return 0;
            }

            if (options.EdgeHandoff)
            {
                var configuration = HandoffConfigurationStore.Resolve(
                    WindowsNative.GetDisplays(),
                    options);
                await using var imeLease = await AndroidImeLease.TryCreateAsync(
                    adb,
                    device.Serial,
                    cancellation.Token);
                await using var handoff = new WindowsEdgeHandoffSession(
                    client,
                    imeLease,
                    cancellation.Cancel,
                    configuration);
                await handoff.RunAsync(cancellation.Token);
                return 0;
            }

            do
            {
                await client.HeartbeatAsync(cancellation.Token);
                Console.WriteLine($"Ping/Pong: OK ({DateTimeOffset.Now:T})");
                if (!options.Once)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellation.Token);
                }
            }
            while (!options.Once);

            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Stopping FoldBridge...");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FoldBridge error: {error.Message}");
            return 1;
        }
    }

    private static async Task<AdbCommandRunner> FindAdbAsync(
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
                if (result.ExitCode == 0) return runner;
                failures.Add($"{candidate}: exit code {result.ExitCode}");
            }
            catch (InvalidOperationException error)
            {
                failures.Add(error.Message);
            }
        }

        throw new InvalidOperationException(
            $"Could not locate ADB. Use --adb <path-to-adb.exe>. Tried: {string.Join("; ", failures)}");
    }

    private static string DeviceLabel(AdbDevice device)
    {
        var model = device.Description
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(part => part.StartsWith("model:", StringComparison.Ordinal))?
            .Substring("model:".Length);
        return string.IsNullOrWhiteSpace(model) ? "Android device" : model;
    }

    private static async Task RunPointerDemoAsync(
        FoldBridgeProtocolClient client,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("Pointer demo: running on Android");
        Console.WriteLine("If no blue pointer appears, enable 'FoldBridge pointer control' in Android Accessibility settings.");

        await client.SendMouseMoveAsync(
            -client.DisplayWidth * 2,
            -client.DisplayHeight * 2,
            cancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);

        var insetX = Math.Max(80, client.DisplayWidth / 5);
        var insetY = Math.Max(80, client.DisplayHeight / 5);
        var boxWidth = Math.Max(160, client.DisplayWidth * 3 / 5);
        var boxHeight = Math.Max(160, client.DisplayHeight * 3 / 5);

        await SendSmoothMovementAsync(client, insetX, insetY, 40, cancellationToken);
        await SendSmoothMovementAsync(client, boxWidth, 0, 45, cancellationToken);
        await SendSmoothMovementAsync(client, 0, boxHeight, 45, cancellationToken);
        await SendSmoothMovementAsync(client, -boxWidth, 0, 45, cancellationToken);
        await SendSmoothMovementAsync(client, 0, -boxHeight, 45, cancellationToken);
    }

    private static async Task SendSmoothMovementAsync(
        FoldBridgeProtocolClient client,
        int totalDx,
        int totalDy,
        int steps,
        CancellationToken cancellationToken)
    {
        var sentX = 0;
        var sentY = 0;
        for (var step = 1; step <= steps; step++)
        {
            var targetX = totalDx * step / steps;
            var targetY = totalDy * step / steps;
            await client.SendMouseMoveAsync(
                targetX - sentX,
                targetY - sentY,
                cancellationToken);
            sentX = targetX;
            sentY = targetY;
            await Task.Delay(TimeSpan.FromMilliseconds(16), cancellationToken);
        }
    }
}
