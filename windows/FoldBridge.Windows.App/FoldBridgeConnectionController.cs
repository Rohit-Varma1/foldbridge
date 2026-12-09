namespace FoldBridge.Windows.App;

internal sealed class FoldBridgeConnectionController : IDisposable
{
    private readonly object _sync = new();
    private readonly FoldBridgeConnectionRunner _runner = new();
    private CancellationTokenSource? _cancellation;
    private Task? _runTask;
    private bool _disposed;

    public FoldBridgeConnectionController()
    {
        _runner.StatusChanged += status => StatusChanged?.Invoke(status);
        _runner.ClipboardNotice += notice => ClipboardNotice?.Invoke(notice);
    }

    public event Action<FoldBridgeConnectionStatus>? StatusChanged;
    public event Action<FoldBridgeClipboardNotice>? ClipboardNotice;

    public bool IsRunning
    {
        get
        {
            lock (_sync) return _runTask is { IsCompleted: false };
        }
    }

    public bool Start(
        HandoffConfiguration configuration,
        string? adbPath,
        FoldBridgeConnectionOptions connectionOptions)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_sync)
        {
            if (_runTask is { IsCompleted: false }) return false;
            _runner.UpdateInputSpeeds(
                configuration.EffectivePointerSpeedPercent,
                configuration.EffectiveScrollSpeedPercent);
            _cancellation?.Dispose();
            _cancellation = new CancellationTokenSource();
            var cancellation = _cancellation;
            _runTask = Task.Run(
                async () =>
                {
                    try
                    {
                        await _runner.RunAsync(
                            configuration,
                            adbPath,
                            connectionOptions,
                            deviceSerial: connectionOptions.DeviceSerial,
                            cancellation.Token);
                    }
                    finally
                    {
                        lock (_sync)
                        {
                            if (ReferenceEquals(_cancellation, cancellation))
                            {
                                _cancellation = null;
                            }
                        }
                        cancellation.Dispose();
                    }
                },
                CancellationToken.None);
            return true;
        }
    }

    public async Task<bool> StopAsync()
    {
        Task? running;
        lock (_sync)
        {
            _cancellation?.Cancel();
            running = _runTask;
        }
        // Mark the whole run cancelled before aborting its live transport. Otherwise an
        // abort-induced exception can beat cancellation and be misclassified as a reconnect.
        _runner.ReleaseInputCapture();
        if (running is null) return true;
        try
        {
            await running.WaitAsync(TimeSpan.FromSeconds(3));
            return true;
        }
        catch (TimeoutException)
        {
            _runner.ReleaseInputCapture();
            DiagnosticLog.Write(
                "safety",
                "finish=stop_watchdog;inputReleased=true;action=close_process");
            return false;
        }
    }

    public void UpdateInputSpeeds(int pointerSpeedPercent, int scrollSpeedPercent) =>
        _runner.UpdateInputSpeeds(pointerSpeedPercent, scrollSpeedPercent);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _runner.ReleaseInputCapture();
        lock (_sync) _cancellation?.Cancel();
    }
}
