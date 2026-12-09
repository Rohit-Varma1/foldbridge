using System.Diagnostics;

namespace FoldBridge.Windows;

/// <summary>
/// Serializes keyboard ownership independently of pointer delivery. Pending ownership changes
/// collapse to the newest request; an operation already in progress finishes before its successor.
/// </summary>
internal sealed class ImeHandoffWorker(
    Func<CancellationToken, Task> activate,
    Func<CancellationToken, Task> restore,
    TimeSpan? operationTimeout = null) : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _operationTimeout = operationTimeout ?? TimeSpan.FromSeconds(3);
    private Request? _requested;
    private Task _worker = Task.CompletedTask;
    private bool _running;
    private bool _closed;

    public Task<bool> SetAndroidControl(bool active)
    {
        lock (_sync)
        {
            if (_closed) return Task.FromResult(false);
            if (_requested is { } current && current.Active == active)
            {
                return current.Completion.Task;
            }

            _requested?.Completion.TrySetResult(false);
            _requested = new Request(active);
            if (!_running)
            {
                _running = true;
                // Starting ADB processes must also stay off the input/event sender thread.
                _worker = Task.Run(ReconcileAsync);
            }
            return _requested.Completion.Task;
        }
    }

    private async Task ReconcileAsync()
    {
        while (true)
        {
            Request request;
            lock (_sync)
            {
                if (_closed || _requested is null || _requested.Completion.Task.IsCompleted)
                {
                    _running = false;
                    return;
                }
                request = _requested;
            }

            var started = Stopwatch.GetTimestamp();
            var succeeded = false;
            var finish = "completed";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(_operationTimeout);
            try
            {
                await (request.Active ? activate : restore)(timeout.Token).ConfigureAwait(false);
                succeeded = true;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                finish = "stopped";
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                finish = "timeout";
            }
            catch (Exception error)
            {
                finish = "failed";
                Console.WriteLine($"Keyboard: handoff could not complete ({error.Message})");
            }

            DiagnosticLog.Write(
                "ime",
                $"target={(request.Active ? "android" : "windows")};finish={finish};" +
                $"elapsedMs={(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds}");
            lock (_sync)
            {
                if (_requested is { } latest)
                {
                    // A quick out-and-back may ask for the ownership just established by the
                    // in-flight operation. Do not restore and activate again for obsolete exits.
                    if (ReferenceEquals(latest, request) || (succeeded && latest.Active == request.Active))
                    {
                        latest.Completion.TrySetResult(succeeded);
                    }
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task worker;
        lock (_sync)
        {
            if (_closed) return;
            _closed = true;
            _requested?.Completion.TrySetResult(false);
            worker = _worker;
        }

        _stop.Cancel();
        await worker.ConfigureAwait(false);
        _stop.Dispose();
        // The owning AndroidImeLease is disposed after the handoff session, and performs the
        // final bounded restore after this worker can no longer change the selected keyboard.
    }

    private sealed record Request(bool Active)
    {
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
