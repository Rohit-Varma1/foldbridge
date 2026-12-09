using System.Net;
using System.Net.Sockets;

namespace FoldBridge.Windows;

internal sealed class AdbForwardLease : IAsyncDisposable
{
    private readonly AdbCommandRunner _adb;
    private bool _released;

    private AdbForwardLease(AdbCommandRunner adb, string serial, int hostPort, int androidPort)
    {
        _adb = adb;
        Serial = serial;
        HostPort = hostPort;
        AndroidPort = androidPort;
    }

    public string Serial { get; }
    public int HostPort { get; }
    public int AndroidPort { get; }

    public static async Task<AdbForwardLease> CreateAsync(
        AdbCommandRunner adb,
        string serial,
        int androidPort,
        CancellationToken cancellationToken)
    {
        ProcessResult? lastResult = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var hostPort = FindAvailableLoopbackPort();
            lastResult = await adb.RunAsync(
                new[] { "-s", serial, "forward", $"tcp:{hostPort}", $"tcp:{androidPort}" },
                cancellationToken);
            if (lastResult.ExitCode == 0)
            {
                return new AdbForwardLease(adb, serial, hostPort, androidPort);
            }
        }

        var diagnostic = UsefulDiagnostic(lastResult!);
        throw new InvalidOperationException(
            $"Could not create ADB forward after 3 attempts (exit {lastResult!.ExitCode}): {diagnostic}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_released) return;
        _released = true;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await _adb.RunAsync(
            new[] { "-s", Serial, "forward", "--remove", $"tcp:{HostPort}" },
            timeout.Token);
        if (result.ExitCode != 0)
        {
            Console.Error.WriteLine(
                $"Warning: could not remove owned ADB forward tcp:{HostPort}: {result.StandardError}");
        }
        else
        {
            Console.WriteLine($"Forward removed: tcp:{HostPort}");
        }
    }

    private static int FindAvailableLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string UsefulDiagnostic(ProcessResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.StandardError)) return result.StandardError;
        if (!string.IsNullOrWhiteSpace(result.StandardOutput)) return result.StandardOutput;
        return "ADB returned no diagnostic output";
    }
}
