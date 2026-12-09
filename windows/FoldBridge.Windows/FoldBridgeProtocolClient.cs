using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FoldBridge.Windows;

internal sealed record ClipboardReadResult(
    string RequestId,
    string? Text,
    string Diagnostic);

internal sealed record ClipboardPasteResult(
    string RequestId,
    bool Accepted,
    string Diagnostic);

internal sealed record ClipboardSyncResult(
    string RequestId,
    bool Active,
    long Sequence,
    string? Text,
    string Diagnostic);

internal sealed record PointerReadyResult(
    bool Ready,
    string Diagnostic,
    long RequestLockMilliseconds = 0,
    long RequestMilliseconds = 0);

/// <summary>Android did not answer a request in time; the connection is treated as lost.</summary>
internal sealed class ReplyTimeoutException(string replyType, TimeSpan timeout) :
    IOException($"Android did not answer with {replyType} within {timeout.TotalSeconds:0.#} seconds");

internal sealed class FoldBridgeProtocolClient : IAsyncDisposable
{
    public const int ProtocolVersion = 2;
    public const string ProductVersion = "0.10.25-dev";

    private readonly TcpClient _client = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _pendingSync = new();
    private readonly Queue<PendingReply> _pendingReplies = new();
    private IOException? _receiveFailure;
    private long _lastSentTimestamp;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    /// <summary>When the last line was written, so keep-alives fill only real gaps.</summary>
    public long LastSentTimestamp => Interlocked.Read(ref _lastSentTimestamp);

    public int DisplayWidth { get; private set; }
    public int DisplayHeight { get; private set; }

    /// <summary>
    /// Android's display changed size mid-session (rotation, fold or unfold). Raised on the
    /// reply-reader thread; only phones this client announced the feature to send it.
    /// </summary>
    public event Action<int, int>? DisplayGeometryChanged;

    internal const string DisplayGeometryFeature = "display_geometry";

    public async Task ConnectAsync(int hostPort, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await _client.ConnectAsync(IPAddress.Loopback, hostPort, timeout.Token);
        _client.NoDelay = true;

        var stream = _client.GetStream();
        _reader = new StreamReader(stream, new UTF8Encoding(false), leaveOpen: true);
        _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        _ = Task.Run(ReceiveRepliesAsync);
    }

    public async Task HandshakeAsync(string sessionId, CancellationToken cancellationToken)
    {
        var (response, _) = await RequestAsync(
            new
            {
                type = "hello",
                version = ProtocolVersion,
                appVersion = ProductVersion,
                sessionId,
                features = new[] { DisplayGeometryFeature },
            },
            "hello_ack",
            TimeSpan.FromSeconds(10),
            cancellationToken);
        using var hello = response;
        var root = hello.RootElement;

        EnsureMessageType(root, "hello_ack");
        var version = RequiredInt32(root, "version");
        if (version != ProtocolVersion)
        {
            throw new InvalidOperationException($"Android negotiated unsupported protocol v{version}");
        }
        var appVersion = RequiredString(root, "appVersion");
        if (!string.Equals(appVersion, ProductVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Build mismatch: Windows {ProductVersion} cannot run with Android {appVersion}. " +
                "Install the APK from the same FoldBridge ZIP.");
        }

        DisplayWidth = RequiredInt32(root, "displayWidth");
        DisplayHeight = RequiredInt32(root, "displayHeight");
    }

    public async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var (response, _) = await RequestAsync(
            new { type = "ping", timestampMs = timestamp },
            "pong",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        using (response)
        {
            var root = response.RootElement;
            EnsureMessageType(root, "pong");
            var echoedTimestamp = RequiredInt64(root, "timestampMs");
            if (echoedTimestamp != timestamp)
            {
                throw new InvalidOperationException("Pong timestamp did not match the ping");
            }
        }
    }

    public Task SendMouseMoveAsync(int dx, int dy, CancellationToken cancellationToken) =>
        SendAsync(new { type = "mouse_move", dx, dy }, cancellationToken);

    public async Task<PointerReadyResult> SendControlEnterAsync(
        HandoffEdge androidEdge,
        double normalizedPosition,
        CancellationToken cancellationToken)
    {
        return await SendControlEnterAsync(
            androidEdge,
            normalizedPosition,
            Array.Empty<EdgeDestinationLabel>(),
            cancellationToken);
    }

    public async Task<PointerReadyResult> SendControlEnterAsync(
        HandoffEdge androidEdge,
        double normalizedPosition,
        IReadOnlyList<EdgeDestinationLabel> destinations,
        CancellationToken cancellationToken)
    {
        var requestedAt = Stopwatch.GetTimestamp();
        try
        {
            var (response, sentAt) = await RequestAsync(
                new
                {
                    type = "control_enter",
                    edge = androidEdge.ToWireName(),
                    normalizedPosition,
                    normalizedY = normalizedPosition,
                    destinations = destinations.Select(destination => new
                    {
                        edge = destination.Edge.ToWireName(),
                        label = destination.Label,
                    }),
                },
                "control_enter_ack",
                TimeSpan.FromSeconds(2),
                cancellationToken);
            using (response)
            {
                var root = response.RootElement;
                EnsureMessageType(root, "control_enter_ack");
                var ready = root.TryGetProperty("ready", out var readyValue) &&
                    readyValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? readyValue.GetBoolean()
                    : throw new InvalidOperationException(
                        "control_enter_ack is missing boolean 'ready'");
                var diagnostic = root.TryGetProperty("diagnostic", out var diagnosticValue) &&
                    diagnosticValue.ValueKind == JsonValueKind.String
                    ? diagnosticValue.GetString()
                    : null;
                return new PointerReadyResult(
                    ready,
                    diagnostic ?? "source=android;finish=diagnostic_missing",
                    (long)Stopwatch.GetElapsedTime(requestedAt, sentAt).TotalMilliseconds,
                    (long)Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
            }
        }
        catch (ReplyTimeoutException)
        {
            DiagnosticLog.Write("pointer", "finish=timeout;stage=request_reply");
            throw new InvalidOperationException(
                "Android did not confirm that its pointer was ready within two seconds " +
                "(waiting for request_reply)");
        }
    }

    public Task SendControlExitAsync(CancellationToken cancellationToken) =>
        SendAsync(new { type = "control_exit" }, cancellationToken);

    public Task SendMouseButtonAsync(
        string action,
        string button,
        CancellationToken cancellationToken)
    {
        if (action is not ("mouse_down" or "mouse_up"))
        {
            throw new ArgumentException("Mouse button action must be mouse_down or mouse_up", nameof(action));
        }
        return SendAsync(new { type = action, button }, cancellationToken);
    }

    public Task SendMouseWheelAsync(int delta, CancellationToken cancellationToken) =>
        SendAsync(new { type = "mouse_wheel", delta }, cancellationToken);

    public Task SendHorizontalSwipeAsync(int direction, CancellationToken cancellationToken)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        // Older companions ignore the extension and see a harmless zero wheel.
        return SendAsync(new { type = "mouse_wheel", delta = 0, horizontalSwipe = direction }, cancellationToken);
    }

    public Task SendTextInputAsync(string text, CancellationToken cancellationToken) =>
        SendAsync(new { type = "text_input", text }, cancellationToken);

    public Task SendKeyCommandAsync(string command, CancellationToken cancellationToken) =>
        SendAsync(new { type = "key_command", command }, cancellationToken);

    public async Task<ClipboardPasteResult> SendClipboardPasteAsync(
        string text,
        CancellationToken cancellationToken)
    {
        var bounded = WindowsClipboard.NormalizeText(text)
            ?? throw new ArgumentException("Clipboard text cannot be empty", nameof(text));
        var requestId = Guid.NewGuid().ToString("N");
        var (response, _) = await RequestAsync(
            new { type = "clipboard_paste", requestId, text = bounded },
            "clipboard_paste_ack",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        using (response)
        {
            var root = response.RootElement;
            EnsureMessageType(root, "clipboard_paste_ack");
            var echoedRequestId = RequiredString(root, "requestId");
            if (!string.Equals(echoedRequestId, requestId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Clipboard paste response did not match its request");
            }

            var accepted = root.TryGetProperty("accepted", out var acceptedValue) &&
                acceptedValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? acceptedValue.GetBoolean()
                : throw new InvalidOperationException(
                    "clipboard_paste_ack is missing boolean 'accepted'");
            var diagnostic = root.TryGetProperty("diagnostic", out var diagnosticValue) &&
                diagnosticValue.ValueKind == JsonValueKind.String
                ? diagnosticValue.GetString()
                : null;
            return new ClipboardPasteResult(
                requestId,
                accepted,
                diagnostic ?? "source=android;finish=diagnostic_missing;inputLength=0");
        }
    }

    public async Task<ClipboardReadResult> RequestClipboardTextAsync(
        bool cut,
        CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var (response, _) = await RequestAsync(
            new
            {
                type = "clipboard_read",
                requestId,
                operation = cut ? "cut" : "copy",
            },
            "clipboard_text",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        using (response)
        {
            var root = response.RootElement;
            EnsureMessageType(root, "clipboard_text");
            var echoedRequestId = RequiredString(root, "requestId");
            if (!string.Equals(echoedRequestId, requestId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Clipboard response did not match its request");
            }

            var text = root.TryGetProperty("text", out var value) &&
                value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
            var diagnostic = root.TryGetProperty("diagnostic", out var diagnosticValue) &&
                diagnosticValue.ValueKind == JsonValueKind.String
                ? diagnosticValue.GetString()
                : null;
            return new ClipboardReadResult(
                requestId,
                WindowsClipboard.NormalizeText(text),
                diagnostic ?? "source=android;finish=diagnostic_missing;resultLength=0");
        }
    }

    public async Task<ClipboardSyncResult> PollClipboardAsync(
        long afterSequence,
        CancellationToken cancellationToken)
    {
        if (afterSequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(afterSequence));
        }

        var requestId = Guid.NewGuid().ToString("N");
        var (response, _) = await RequestAsync(
            new { type = "clipboard_poll", requestId, afterSequence },
            "clipboard_sync",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        using (response)
        {
            var root = response.RootElement;
            EnsureMessageType(root, "clipboard_sync");
            var echoedRequestId = RequiredString(root, "requestId");
            if (!string.Equals(echoedRequestId, requestId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Clipboard sync response did not match its request");
            }

            var active = root.TryGetProperty("active", out var activeValue) &&
                activeValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? activeValue.GetBoolean()
                : throw new InvalidOperationException(
                    "clipboard_sync is missing boolean 'active'");
            var sequence = RequiredInt64(root, "sequence");
            if (sequence < 0)
            {
                throw new InvalidOperationException(
                    "clipboard_sync returned a negative sequence");
            }
            var text = root.TryGetProperty("text", out var textValue) &&
                textValue.ValueKind == JsonValueKind.String
                ? textValue.GetString()
                : null;
            var diagnostic = root.TryGetProperty("diagnostic", out var diagnosticValue) &&
                diagnosticValue.ValueKind == JsonValueKind.String
                ? diagnosticValue.GetString()
                : null;
            return new ClipboardSyncResult(
                requestId,
                active,
                sequence,
                WindowsClipboard.NormalizeText(text),
                diagnostic ?? "source=android;finish=diagnostic_missing;resultLength=0");
        }
    }

    public Task SendAndroidActionAsync(string action, CancellationToken cancellationToken) =>
        SendAsync(new { type = "android_action", action }, cancellationToken);

    /// <summary>A one-way message every Android build ignores; it only keeps the link awake.</summary>
    public Task SendKeepAliveAsync(CancellationToken cancellationToken) =>
        SendAsync(new { type = "keepalive" }, cancellationToken);

    internal void AbortTransport()
    {
        try
        {
            _client.Dispose();
        }
        catch (Exception)
        {
            // Input release must continue even if socket teardown itself misbehaves.
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Abort the transport first so a dead phone/socket cannot hold shutdown open.
        AbortTransport();
        try
        {
            if (_writer is not null)
            {
                await _writer.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(500));
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Write(
                "connection",
                $"finish=dispose_ignored;errorType={error.GetType().Name};message={error.Message}");
        }
        _reader?.Dispose();
        _writeLock.Dispose();
    }

    /// <summary>
    /// Sends a request and waits for its reply. Android answers every request in order on this
    /// one connection, so replies are matched first-in, first-out and a request never waits
    /// for an earlier one to be answered before it is sent. Over a slow wireless link this keeps
    /// a pointer entry from queueing behind a heartbeat or clipboard check.
    /// </summary>
    private async Task<(JsonDocument Response, long SentTimestamp)> RequestAsync(
        object message,
        string replyType,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var pending = new PendingReply();
        await SendAsync(message, cancellationToken, pending);
        var sentAt = Stopwatch.GetTimestamp();
        try
        {
            return (await pending.Completion.Task.WaitAsync(timeout, cancellationToken), sentAt);
        }
        catch (TimeoutException)
        {
            // The slot stays queued, so the late reply cannot be taken for a newer request's.
            pending.Abandon();
            throw new ReplyTimeoutException(replyType, timeout);
        }
        catch (OperationCanceledException)
        {
            pending.Abandon();
            throw;
        }
    }

    private async Task SendAsync(
        object message,
        CancellationToken cancellationToken,
        PendingReply? reply = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var writer = _writer ?? throw new InvalidOperationException("Client is not connected");
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            if (reply is not null)
            {
                // Queued under the write lock so reply order always matches write order.
                lock (_pendingSync)
                {
                    if (_receiveFailure is { } failure)
                    {
                        throw new IOException(failure.Message, failure);
                    }
                    _pendingReplies.Enqueue(reply);
                }
            }
            await writer.WriteLineAsync(
                JsonSerializer.Serialize(message).AsMemory(),
                cancellationToken);
            Interlocked.Exchange(ref _lastSentTimestamp, Stopwatch.GetTimestamp());
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReceiveRepliesAsync()
    {
        var reader = _reader ?? throw new InvalidOperationException("Client is not connected");
        IOException failure;
        try
        {
            while (true)
            {
                var line = await reader.ReadLineAsync();
                if (line is null)
                {
                    failure = new IOException("Android closed the FoldBridge connection");
                    break;
                }
                var document = JsonDocument.Parse(line);
                if (TryHandleEvent(document)) continue;
                PendingReply? pending;
                lock (_pendingSync)
                {
                    _pendingReplies.TryDequeue(out pending);
                }
                if (pending is null || !pending.Complete(document)) document.Dispose();
            }
        }
        catch (Exception error)
        {
            failure = error as IOException ??
                new IOException($"The FoldBridge connection failed: {error.Message}", error);
        }

        PendingReply[] abandoned;
        lock (_pendingSync)
        {
            _receiveFailure = failure;
            abandoned = _pendingReplies.ToArray();
            _pendingReplies.Clear();
        }
        foreach (var pending in abandoned) pending.Completion.TrySetException(failure);
    }

    /// <summary>Handles messages Android sends on its own; they are never replies.</summary>
    private bool TryHandleEvent(JsonDocument document)
    {
        var root = document.RootElement;
        if (!root.TryGetProperty("type", out var type) || type.GetString() != "display_geometry")
        {
            return false;
        }
        using (document)
        {
            if (
                root.TryGetProperty("displayWidth", out var widthValue) && widthValue.TryGetInt32(out var width) &&
                root.TryGetProperty("displayHeight", out var heightValue) && heightValue.TryGetInt32(out var height) &&
                width > 0 && height > 0
            )
            {
                DisplayWidth = width;
                DisplayHeight = height;
                DisplayGeometryChanged?.Invoke(width, height);
            }
        }
        return true;
    }

    private sealed class PendingReply
    {
        private int _abandoned;

        public TaskCompletionSource<JsonDocument> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Complete(JsonDocument response) =>
            Volatile.Read(ref _abandoned) == 0 && Completion.TrySetResult(response);

        public void Abandon()
        {
            Interlocked.Exchange(ref _abandoned, 1);
            if (Completion.Task.IsCompletedSuccessfully) Completion.Task.Result.Dispose();
        }
    }

    private static void EnsureMessageType(JsonElement message, string expected)
    {
        var actual = message.TryGetProperty("type", out var type) ? type.GetString() : null;
        if (actual == "error")
        {
            var detail = message.TryGetProperty("message", out var error) ? error.GetString() : null;
            throw new InvalidOperationException($"Android protocol error: {detail ?? "unknown error"}");
        }
        if (actual != expected)
        {
            throw new InvalidOperationException($"Expected '{expected}', received '{actual ?? "missing type"}'");
        }
    }

    private static int RequiredInt32(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.TryGetInt32(out var result)
            ? result
            : throw new InvalidOperationException($"Response is missing integer '{name}'");

    private static long RequiredInt64(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.TryGetInt64(out var result)
            ? result
            : throw new InvalidOperationException($"Response is missing integer '{name}'");

    private static string RequiredString(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidOperationException($"Response is missing string '{name}'");
}
