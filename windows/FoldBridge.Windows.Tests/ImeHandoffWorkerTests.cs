using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using FoldBridge.Windows;

internal static class ImeHandoffWorkerTests
{
    public static async Task SkipsObsoleteRestoreAsync()
    {
        var activationStarted = Signal();
        var finishActivation = Signal();
        var activations = 0;
        var restores = 0;
        await using var worker = new ImeHandoffWorker(
            async token =>
            {
                Interlocked.Increment(ref activations);
                activationStarted.TrySetResult();
                await finishActivation.Task.WaitAsync(token);
            },
            _ => { Interlocked.Increment(ref restores); return Task.CompletedTask; });

        var firstEntry = worker.SetAndroidControl(true);
        await activationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var obsoleteExit = worker.SetAndroidControl(false);
        var latestEntry = worker.SetAndroidControl(true);
        finishActivation.SetResult();

        Require(await latestEntry.WaitAsync(TimeSpan.FromSeconds(5)), "latest entry was not satisfied");
        Require(!await firstEntry && !await obsoleteExit, "superseded requests should be discarded");
        Require(activations == 1 && restores == 0, "rapid re-entry unnecessarily restored the keyboard");
    }

    public static async Task SerializesRunningRestoreAsync()
    {
        var restoreStarted = Signal();
        var finishRestore = Signal();
        var activations = 0;
        var restoring = false;
        var overlap = false;
        await using var worker = new ImeHandoffWorker(
            _ =>
            {
                overlap |= restoring;
                Interlocked.Increment(ref activations);
                return Task.CompletedTask;
            },
            async token =>
            {
                restoring = true;
                restoreStarted.SetResult();
                await finishRestore.Task.WaitAsync(token);
                restoring = false;
            });

        Require(await worker.SetAndroidControl(true), "first activation failed");
        _ = worker.SetAndroidControl(false);
        await restoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reentry = worker.SetAndroidControl(true);
        Require(!reentry.IsCompleted && activations == 1, "activation overlapped an older restore");
        finishRestore.SetResult();
        Require(await reentry.WaitAsync(TimeSpan.FromSeconds(5)), "re-entry did not activate");
        Require(activations == 2 && !overlap, "older restore could overwrite the new keyboard selection");
    }

    public static async Task TimesOutAndAcceptsNextOwnerAsync()
    {
        var cancelled = false;
        await using var worker = new ImeHandoffWorker(
            async token =>
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { cancelled = token.IsCancellationRequested; }
            },
            _ => Task.CompletedTask,
            operationTimeout: TimeSpan.FromMilliseconds(50));

        Require(!await worker.SetAndroidControl(true).WaitAsync(TimeSpan.FromSeconds(5)), "stalled activation succeeded");
        Require(cancelled, "operation timeout did not cancel keyboard work");
        Require(await worker.SetAndroidControl(false).WaitAsync(TimeSpan.FromSeconds(5)), "worker stranded the following restore");
    }

    public static async Task StopsBeforeLeaseCleanupAsync()
    {
        var started = Signal();
        var finished = Signal();
        var worker = new ImeHandoffWorker(
            async token =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { finished.SetResult(); }
            },
            _ => Task.CompletedTask);
        var entry = worker.SetAndroidControl(true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Require(finished.Task.IsCompleted, "worker returned before the in-flight operation stopped");
        Require(!await entry && !await worker.SetAndroidControl(true), "closed worker accepted new keyboard work");
    }

    public static async Task PointerSenderBypassesRestoreAsync()
    {
        await using var peer = await ProtocolPeer.OpenAsync();
        var restoreStarted = Signal();
        var finishRestore = Signal();
        var restoring = false;
        await using var worker = new ImeHandoffWorker(
            _ => Task.CompletedTask,
            async token =>
            {
                restoring = true;
                restoreStarted.SetResult();
                try { await finishRestore.Task.WaitAsync(token); }
                finally { restoring = false; }
            },
            operationTimeout: TimeSpan.FromSeconds(30));
        Require(await worker.SetAndroidControl(true), "initial keyboard activation failed");

        var configuration = new HandoffConfiguration(
            new WindowsDisplay("test-laptop", new ScreenRect(0, 0, 1920, 1080), true),
            HandoffEdge.Right);
        var session = new WindowsEdgeHandoffSession(peer.Client, worker, () => { }, configuration);
        // Exercise the actual event sender without installing Win32 hooks on the test host.
        Queue(session, "Exit");
        Queue(session, "Enter", HandoffEdge.Left, 0.5, 1, 0, 0);
        Queue(session, "Move", 7, 9);
        CompleteQueue(session);
        var sender = (Task)typeof(WindowsEdgeHandoffSession)
            .GetMethod("SendEventsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, new object[] { CancellationToken.None })!;

        Require((await peer.ReadAsync()).GetProperty("type").GetString() == "control_exit", "missing exit");
        await restoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require((await peer.ReadAsync()).GetProperty("type").GetString() == "control_enter", "entry was blocked by keyboard restoration");
        Require(restoring, "test did not observe entry while restoration was in flight");
        await peer.WriteAsync(new { type = "control_enter_ack", ready = true, diagnostic = "test" });
        var movement = await peer.ReadAsync();
        Require(movement.GetProperty("type").GetString() == "mouse_move" && movement.GetProperty("dx").GetInt32() == 7,
            "pointer movement was blocked by keyboard restoration");
        Require(restoring, "pointer test outlasted the controlled restore");
        await sender.WaitAsync(TimeSpan.FromSeconds(5));
        finishRestore.SetResult();
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task SendsEntryWithoutWaitingForAnOlderReplyAsync()
    {
        await using var peer = await ProtocolPeer.OpenAsync();
        var poll = peer.Client.PollClipboardAsync(0, CancellationToken.None);
        var request = await peer.ReadAsync();
        var entry = peer.Client.SendControlEnterAsync(HandoffEdge.Left, 0.5, CancellationToken.None);
        // The entry reaches the phone while the older poll is still unanswered.
        var nextRequest = await peer.ReadAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Require(nextRequest.GetProperty("type").GetString() == "control_enter", "entry waited behind the poll");
        Require(!poll.IsCompleted && !entry.IsCompleted, "a request completed before its reply");
        await peer.WriteAsync(new
        {
            type = "clipboard_sync", requestId = request.GetProperty("requestId").GetString(),
            active = true, sequence = 0, text = (string?)null, diagnostic = "test",
        });
        await peer.WriteAsync(new { type = "control_enter_ack", ready = true, diagnostic = "phone-test" });
        var syncResult = await poll;
        var result = await entry;
        Require(syncResult.Active && syncResult.Sequence == 0, "poll reply was not matched to the poll");
        Require(result.Ready && result.Diagnostic == "phone-test", "entry reply was not matched to the entry");
        Require(result.RequestLockMilliseconds < 1000, "entry still waited for the older request");
        Require(result.RequestMilliseconds >= 0, "invalid request duration");
    }

    public static async Task ReceivesDisplayGeometryBetweenRepliesAsync()
    {
        await using var peer = await ProtocolPeer.OpenAsync();
        var changed = new TaskCompletionSource<(int Width, int Height)>(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Client.DisplayGeometryChanged += (width, height) => changed.TrySetResult((width, height));
        var poll = peer.Client.PollClipboardAsync(0, CancellationToken.None);
        var request = await peer.ReadAsync();
        await peer.WriteAsync(new { type = "display_geometry", displayWidth = 2410, displayHeight = 1080 });
        await peer.WriteAsync(new
        {
            type = "clipboard_sync", requestId = request.GetProperty("requestId").GetString(),
            active = true, sequence = 3, text = (string?)null, diagnostic = "test",
        });
        var size = await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(size == (2410, 1080), "display size was not reported");
        Require((await poll).Sequence == 3, "the update was taken as the poll's reply");
        Require(peer.Client.DisplayWidth == 2410 && peer.Client.DisplayHeight == 1080, "client kept the old size");
    }

    public static async Task SendsKeepAliveAsync()
    {
        await using var peer = await ProtocolPeer.OpenAsync();
        var before = peer.Client.LastSentTimestamp;
        await peer.Client.SendKeepAliveAsync(CancellationToken.None);
        var message = await peer.ReadAsync();
        Require(message.GetProperty("type").GetString() == "keepalive", "keep-alive has the wrong type");
        Require(message.EnumerateObject().Count() == 1, "keep-alive must carry no other fields");
        Require(peer.Client.LastSentTimestamp > before, "keep-alive did not record its send time");
    }

    public static async Task FailsPendingRequestsWhenThePhoneDisconnectsAsync()
    {
        var peer = await ProtocolPeer.OpenAsync();
        var poll = peer.Client.PollClipboardAsync(0, CancellationToken.None);
        await peer.ReadAsync();
        await peer.DisconnectPhoneAsync();
        try
        {
            await poll.WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("request survived a closed connection");
        }
        catch (IOException) { }
        Require(
            FoldBridgeConnectionRunner.IsRetryableConnectionFailure(
                new ReplyTimeoutException("pong", TimeSpan.FromSeconds(5))),
            "a missed reply must reconnect rather than stop FoldBridge");
        await peer.DisposeAsync();
    }

    public static async Task CancelsSenderWhileKeyboardIsPendingAsync()
    {
        await using var peer = await ProtocolPeer.OpenAsync();
        await using var worker = new ImeHandoffWorker(_ => Task.CompletedTask, _ => Task.CompletedTask);
        var session = new WindowsEdgeHandoffSession(
            peer.Client, worker, () => { },
            new HandoffConfiguration(new WindowsDisplay("test", new ScreenRect(0, 0, 1920, 1080), true), HandoffEdge.Right));
        var pendingKeyboard = Signal();
        typeof(WindowsEdgeHandoffSession).GetField("_imeActivationTask", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, pendingKeyboard.Task);
        Queue(session, "TextInput", "test");
        CompleteQueue(session);
        using var cancellation = new CancellationTokenSource();
        var sender = (Task)typeof(WindowsEdgeHandoffSession)
            .GetMethod("SendEventsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, new object[] { cancellation.Token })!;
        cancellation.Cancel();
        try
        {
            await sender.WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("cancelled sender completed without cancellation");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        Require(!pendingKeyboard.Task.IsCompleted, "test did not stop independently of keyboard completion");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static object Writer(WindowsEdgeHandoffSession session)
    {
        var channel = typeof(WindowsEdgeHandoffSession).GetField("_events", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(session)!;
        return channel.GetType().GetProperty("Writer")!.GetValue(channel)!;
    }

    private static void Queue(WindowsEdgeHandoffSession session, string factory, params object[] arguments)
    {
        var eventType = typeof(WindowsEdgeHandoffSession).GetNestedType("ProtocolEvent", BindingFlags.NonPublic)!;
        var message = eventType.GetMethod(factory, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, arguments)!;
        var writer = Writer(session);
        Require((bool)writer.GetType().GetMethod("TryWrite")!.Invoke(writer, new[] { message })!, "queue rejected input");
    }

    private static void CompleteQueue(WindowsEdgeHandoffSession session) =>
        Writer(session).GetType().GetMethod("TryComplete")!.Invoke(Writer(session), new object?[] { null });

    private sealed class ProtocolPeer : IAsyncDisposable
    {
        public FoldBridgeProtocolClient Client { get; } = new();
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private TcpClient _socket = null!;
        private StreamReader _reader = null!;
        private StreamWriter _writer = null!;

        public static async Task<ProtocolPeer> OpenAsync()
        {
            var peer = new ProtocolPeer();
            peer._listener.Start();
            var accept = peer._listener.AcceptTcpClientAsync();
            await peer.Client.ConnectAsync(((IPEndPoint)peer._listener.LocalEndpoint).Port, CancellationToken.None);
            peer._socket = await accept;
            peer._socket.NoDelay = true;
            peer._reader = new StreamReader(peer._socket.GetStream(), Encoding.UTF8, leaveOpen: true);
            peer._writer = new StreamWriter(peer._socket.GetStream(), new UTF8Encoding(false), leaveOpen: true)
                { AutoFlush = true, NewLine = "\n" };
            return peer;
        }

        public async Task<JsonElement> ReadAsync()
        {
            var line = await _reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var document = JsonDocument.Parse(line ?? throw new IOException("unexpected EOF"));
            return document.RootElement.Clone();
        }

        public Task WriteAsync(object message) => _writer.WriteLineAsync(JsonSerializer.Serialize(message));

        public Task DisconnectPhoneAsync()
        {
            _socket.Close();
            return Task.CompletedTask;
        }
        public async ValueTask DisposeAsync()
        {
            _socket.Dispose();
            _listener.Stop();
            await Client.DisposeAsync();
            _reader.Dispose();
            _writer.Dispose();
        }
    }
}
