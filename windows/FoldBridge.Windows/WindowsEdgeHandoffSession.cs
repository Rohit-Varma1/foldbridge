using System.Diagnostics;
using System.Threading.Channels;

namespace FoldBridge.Windows;

internal sealed class WindowsEdgeHandoffSession : IAsyncDisposable
{
    private readonly FoldBridgeProtocolClient _client;
    private readonly ImeHandoffWorker _imeHandoff;
    private readonly Action _requestStop;
    private readonly Action<FoldBridgeClipboardNotice> _clipboardNotice;
    private readonly DisplayBridgeStateMachine _stateMachine;
    private readonly WindowsCursorGate _cursorGate = new();
    private readonly Channel<ProtocolEvent> _events = Channel.CreateUnbounded<ProtocolEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly object _sync = new();
    private readonly HandoffConfiguration _configuration;
    private readonly IReadOnlyList<EdgeDestinationLabel> _edgeDestinations;
    private readonly LiveInputSettings _inputSettings;
    private readonly MouseNavigationMapper _mouseNavigation = new();
    private readonly HorizontalSwipeGate _horizontalSwipe = new();
    private readonly PointerDeltaScaler _pointerScaler = new();
    private readonly AndroidControlHealthState _controlHealth = new();
    private readonly PendingPointerMovementBuffer _pendingEntryMovement = new();
    private readonly PendingPointerMovementBuffer _unavailableMovement = new();
    private readonly PendingEntryInput _pendingEntryInput = new();
    private readonly LinkWarmth _linkWarmth = new();
    private RawMouseInputHost? _inputHost;
    private Task _imeActivationTask = Task.CompletedTask;
    private bool _disposed;
    private int _stopping;
    private long _androidClipboardSequence;
    private int _clipboardInactivePolls;
    private int _appliedPointerSpeedPercent;
    private int _entryGeneration;
    private long _entryStartedTimestamp;
    private long _healthFreezeStartedTimestamp;

    public WindowsEdgeHandoffSession(
        FoldBridgeProtocolClient client,
        AndroidImeLease imeLease,
        Action requestStop,
        HandoffConfiguration configuration,
        Action<FoldBridgeClipboardNotice>? clipboardNotice = null,
        LiveInputSettings? inputSettings = null)
        : this(
            client,
            new ImeHandoffWorker(imeLease.ActivateAsync, imeLease.RestoreAsync),
            requestStop,
            configuration,
            clipboardNotice,
            inputSettings)
    {
    }

    internal WindowsEdgeHandoffSession(
        FoldBridgeProtocolClient client,
        ImeHandoffWorker imeHandoff,
        Action requestStop,
        HandoffConfiguration configuration,
        Action<FoldBridgeClipboardNotice>? clipboardNotice = null,
        LiveInputSettings? inputSettings = null)
    {
        _client = client;
        _imeHandoff = imeHandoff;
        _requestStop = requestStop;
        _clipboardNotice = clipboardNotice ?? (_ => { });
        _configuration = configuration;
        _edgeDestinations = EdgeDestinationLabels.FromRoutes(configuration.Routes);
        _inputSettings = inputSettings ?? new LiveInputSettings(configuration);
        _appliedPointerSpeedPercent = _inputSettings.PointerSpeedPercent;
        _stateMachine = new DisplayBridgeStateMachine(
            client.DisplayWidth,
            client.DisplayHeight,
            configuration.Routes);
        _client.DisplayGeometryChanged += OnAndroidDisplayChanged;
    }

    private void OnAndroidDisplayChanged(int width, int height)
    {
        lock (_sync)
        {
            _stateMachine.UpdateAndroidSize(width, height);
        }
        DiagnosticLog.Write("pointer", $"android_display={width}x{height}");
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _inputHost = new RawMouseInputHost(
            OnRawMouseInput,
            OnSuppressedMouseInput,
            OnSuppressedKeyboardInput,
            ReleaseCursorFromInputThread,
            IsAndroidControlActive);
        await _inputHost.StartAsync(cancellationToken);

        if (_configuration.BridgeDisplay is { } bridgeDisplay)
        {
            Console.WriteLine(
                $"Fold bridge: {_configuration.Display.DeviceName} <-> Fold <-> " +
                bridgeDisplay.DeviceName);
        }
        else
        {
            Console.WriteLine(
                $"Windows display: {_configuration.Display.Description}");
            Console.WriteLine(
                $"Fold placement: {_configuration.WindowsEdge.ToWireName()} of selected display");
        }
        foreach (var route in _configuration.Routes)
        {
            Console.WriteLine(
                $"Route: {route.Display.DeviceName} {route.WindowsEdge.ToWireName()} edge " +
                $"<-> Fold {route.AndroidEdge.ToWireName()} edge");
        }
        Console.WriteLine("Change layout next time: FoldBridge-Windows.exe --configure");
        Console.WriteLine(
            "Fold input: left-click tap/drag | right-click long-press | wheel scroll | " +
            "rear thumb Back | front thumb Recents | middle-click Home");
        Console.WriteLine("Notifications: left-click Android's top status bar");
        Console.WriteLine($"Android pointer speed: {_inputSettings.PointerSpeedPercent}% (live)");
        Console.WriteLine($"Android scroll speed: {_inputSettings.ScrollSpeedPercent}% (live)");
        Console.WriteLine("Keyboard: captured only in Fold mode");
        Console.WriteLine(
            "Clipboard: fresh Fold copies auto-sync while Fold control is active | " +
            "Ctrl+V Windows -> Fold");
        Console.WriteLine(
            "Navigation: Esc Back | Ctrl+Alt+H Home | Ctrl+Alt+R Recents | " +
            "Ctrl+Alt+A App Search");
        Console.WriteLine("Emergency stop: Ctrl+Alt+Q");
        Console.WriteLine("Press Ctrl+C to stop safely");

        using var senderCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sender = SendEventsAsync(senderCancellation.Token);
        var linkWarmer = KeepLinkWarmAsync(senderCancellation.Token);
        try
        {
            var nextHeartbeat = DateTimeOffset.UtcNow;
            while (true)
            {
                if (DateTimeOffset.UtcNow >= nextHeartbeat)
                {
                    await _client.HeartbeatAsync(cancellationToken);
                    nextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(2);
                }
                if (IsAndroidEntryConfirmed())
                {
                    await SynchronizeAndroidClipboardAsync(cancellationToken);
                }

                var delay = Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
                var completed = await Task.WhenAny(delay, sender, _inputHost.Completion);
                if (completed == sender)
                {
                    await sender;
                    throw new InvalidOperationException("Mouse-event sender stopped unexpectedly");
                }
                if (completed == _inputHost.Completion)
                {
                    await _inputHost.Completion;
                    throw new InvalidOperationException("Windows raw-input listener stopped unexpectedly");
                }
                await delay;
            }
        }
        finally
        {
            ReleaseInputCapture();
            senderCancellation.Cancel();
            _events.Writer.TryComplete();
            try
            {
                await sender;
            }
            catch (OperationCanceledException) when (senderCancellation.IsCancellationRequested)
            {
                // Normal Ctrl+C shutdown.
            }
            catch (Exception error) when (Volatile.Read(ref _stopping) == 1)
            {
                DiagnosticLog.Write(
                    "safety",
                    $"finish=sender_stopped;errorType={error.GetType().Name};message={error.Message}");
            }
            await linkWarmer;
            await _imeHandoff.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _client.DisplayGeometryChanged -= OnAndroidDisplayChanged;
        ReleaseInputCapture();
        _cursorGate.Dispose();
        _events.Writer.TryComplete();
        await _imeHandoff.DisposeAsync();
    }

    private void OnRawMouseInput(RawMouseInput input)
    {
        if (Volatile.Read(ref _stopping) == 1) return;
        if (IsAndroidControlActive())
        {
            ForwardRawThumbButtons(input.ThumbButtons);
        }
        if (input.Dx == 0 && input.Dy == 0) return;

        lock (_sync)
        {
            if (Volatile.Read(ref _stopping) == 1) return;
            var pointerSpeedPercent = _inputSettings.PointerSpeedPercent;
            if (_appliedPointerSpeedPercent != pointerSpeedPercent)
            {
                _pointerScaler.Reset();
                _appliedPointerSpeedPercent = pointerSpeedPercent;
            }
            if (_stateMachine.Mode == ControlMode.Windows)
            {
                _linkWarmth.CursorMoved(_configuration.Routes, input.Cursor, Stopwatch.GetTimestamp());
            }
            var (pointerDx, pointerDy) = _stateMachine.Mode == ControlMode.Android
                ? _pointerScaler.Scale(input.Dx, input.Dy, pointerSpeedPercent)
                : (input.Dx, input.Dy);
            var health = _controlHealth.Snapshot;
            if (
                _stateMachine.Mode == ControlMode.Android &&
                !health.CanProcessInput
            )
            {
                HandleUnavailablePointerMovement(health, pointerDx, pointerDy);
                return;
            }
            var decision = _stateMachine.Process(
                pointerDx,
                pointerDy,
                input.Cursor);

            if (decision.EnteredRoute is { } enteredRoute)
            {
                var edgePoint = EdgeHandoffStateMachine.EdgePoint(
                    enteredRoute.Display.Bounds,
                    enteredRoute.WindowsEdge,
                    input.Cursor);
                _cursorGate.CaptureAt(edgePoint);
                _horizontalSwipe.Reset();
                _pointerScaler.Reset();
                Interlocked.Exchange(ref _androidClipboardSequence, 0);
                Interlocked.Exchange(ref _clipboardInactivePolls, 0);
                var controlGeneration = _controlHealth.BeginEntry();
                _entryGeneration = controlGeneration;
                _entryStartedTimestamp = Stopwatch.GetTimestamp();
                _pendingEntryMovement.Begin(controlGeneration);
                _pendingEntryInput.Clear();
                _unavailableMovement.Clear();
                Interlocked.Exchange(ref _healthFreezeStartedTimestamp, 0);
                if (Volatile.Read(ref _stopping) == 1)
                {
                    _controlHealth.EndControl();
                    _cursorGate.FailOpen();
                    return;
                }
                _inputHost?.CaptureScrollAt(edgePoint);
                DiagnosticLog.Write(
                    "handoff",
                    $"phase=windows_captured;generation={controlGeneration};" +
                    $"androidEdge={enteredRoute.AndroidEdge.ToWireName()}");
                _events.Writer.TryWrite(
                    ProtocolEvent.Enter(
                        enteredRoute.AndroidEdge,
                        decision.NormalizedPosition,
                        controlGeneration,
                        decision.Dx,
                        decision.Dy));
                Console.WriteLine(
                    $"Control: {enteredRoute.Display.DeviceName} -> ANDROID " +
                    $"({enteredRoute.AndroidEdge.ToWireName()} edge)");
            }

            if (decision.ExitedAndroid)
            {
                CompleteExit(decision, "active_movement", default);
            }

            if (decision.SendMovement && _controlHealth.CanProcessInput)
            {
                _events.Writer.TryWrite(ProtocolEvent.Move(decision.Dx, decision.Dy));
            }
        }
    }

    private void HandleUnavailablePointerMovement(
        AndroidControlHealthSnapshot health,
        int dx,
        int dy)
    {
        if (!health.IsCaptured || (dx == 0 && dy == 0)) return;

        var buffer = health.IsEntryConfirmed
            ? _unavailableMovement
            : _pendingEntryMovement;
        if (buffer.Generation != health.Generation) buffer.Begin(health.Generation);
        buffer.Add(health.Generation, dx, dy);
        if (!health.IsEntryConfirmed) _pendingEntryInput.AddMovement(dx, dy);
        var pending = buffer.Snapshot(health.Generation);
        var decision = health.IsEntryConfirmed
            ? _stateMachine.TryExitWhileInputUnavailable(pending.Dx, pending.Dy)
            : _stateMachine.TryCancelPendingEntry(pending.Dx, pending.Dy);
        if (!decision.ExitedAndroid) return;

        CompleteExit(
            decision,
            health.IsEntryConfirmed ? "health_escape" : "pending_entry_cancel",
            pending);
    }

    private void CompleteExit(
        DisplayBridgeDecision decision,
        string reason,
        PointerMovementBatch bufferedMovement)
    {
        if (decision.ExitedRoute is not { } exitedRoute) return;
        var generation = _controlHealth.Generation;
        var returnPoint = DisplayBridgeStateMachine.PointAtEdge(
            exitedRoute.Display.Bounds,
            exitedRoute.WindowsEdge,
            decision.NormalizedPosition,
            inset: 3);
        _controlHealth.EndControl();
        _linkWarmth.ControlReturned(Stopwatch.GetTimestamp());
        _inputHost?.ReleaseScrollCapture();
        _horizontalSwipe.Reset();
        _pendingEntryMovement.Clear();
        _pendingEntryInput.Clear();
        _unavailableMovement.Clear();
        _entryGeneration = 0;
        _entryStartedTimestamp = 0;
        Interlocked.Exchange(ref _healthFreezeStartedTimestamp, 0);
        _pointerScaler.Reset();
        Interlocked.Exchange(ref _androidClipboardSequence, 0);
        Interlocked.Exchange(ref _clipboardInactivePolls, 0);
        _mouseNavigation.Reset();
        _stateMachine.SetWindowsCursorPosition(returnPoint);
        _cursorGate.Release(returnPoint);
        _events.Writer.TryWrite(ProtocolEvent.Exit());
        DiagnosticLog.Write(
            "handoff",
            $"phase=windows_released;reason={reason};generation={generation};" +
            $"windowsEdge={exitedRoute.WindowsEdge.ToWireName()};" +
            $"bufferedEvents={bufferedMovement.EventCount};" +
            $"bufferedDx={bufferedMovement.Dx};bufferedDy={bufferedMovement.Dy}");
        Console.WriteLine(
            $"Control: ANDROID -> {exitedRoute.Display.DeviceName} " +
            $"({exitedRoute.WindowsEdge.ToWireName()} edge)");
    }

    private void ForwardRawThumbButtons(RawThumbButtonFlags buttons)
    {
        if ((buttons & RawThumbButtonFlags.BackDown) != 0)
        {
            OnSuppressedMouseInput(new SuppressedMouseInput("mouse_down", "thumb_back", 0, "raw"));
        }
        if ((buttons & RawThumbButtonFlags.BackUp) != 0)
        {
            OnSuppressedMouseInput(new SuppressedMouseInput("mouse_up", "thumb_back", 0, "raw"));
        }
        if ((buttons & RawThumbButtonFlags.ForwardDown) != 0)
        {
            OnSuppressedMouseInput(new SuppressedMouseInput("mouse_down", "thumb_forward", 0, "raw"));
        }
        if ((buttons & RawThumbButtonFlags.ForwardUp) != 0)
        {
            OnSuppressedMouseInput(new SuppressedMouseInput("mouse_up", "thumb_forward", 0, "raw"));
        }
    }

    private bool IsAndroidControlActive() =>
        Volatile.Read(ref _stopping) == 0 &&
        _controlHealth.IsCaptured;

    private bool IsAndroidEntryConfirmed() =>
        Volatile.Read(ref _stopping) == 0 &&
        _controlHealth.IsEntryConfirmed;

    private bool CanProcessAndroidInput() =>
        Volatile.Read(ref _stopping) == 0 &&
        _controlHealth.CanProcessInput;

    private void OnSuppressedMouseInput(SuppressedMouseInput input)
    {
        if (input.Button is "middle" or "thumb_back" or "thumb_forward")
        {
            var canProcess = CanProcessAndroidInput();
            if (input.Button is "thumb_back" or "thumb_forward")
            {
                DiagnosticLog.Write(
                    "navigation",
                    $"source={input.Source};button={input.Button};event={input.Action};" +
                    $"gate={(canProcess ? "ready" : IsAndroidControlActive() ? "pending" : "not_ready")}");
            }
            if (!IsAndroidControlActive()) return;

            var action = _mouseNavigation.Process(input);
            if (action is not null)
            {
                DiagnosticLog.Write(
                    "navigation",
                    $"source={input.Source};button={input.Button};action={action};finish=queued");
                EmitAndroidInput(ProtocolEvent.SystemAction(action));
            }
            return;
        }

        if (!IsAndroidControlActive()) return;

        if (input.Action == "mouse_down" && input.Button is not null)
        {
            EmitAndroidInput(ProtocolEvent.MouseDown(input.Button));
        }
        else if (input.Action == "mouse_up" && input.Button is not null)
        {
            EmitAndroidInput(ProtocolEvent.MouseUp(input.Button));
        }
        else if (input.WheelDelta != 0)
        {
            if (_horizontalSwipe.Vertical(input.WheelDelta, Environment.TickCount64))
                EmitAndroidInput(ProtocolEvent.MouseWheel(input.WheelDelta));
        }
        else if (input.HorizontalWheelDelta != 0)
        {
            var direction = _horizontalSwipe.Horizontal(input.HorizontalWheelDelta, Environment.TickCount64);
            if (direction != 0) EmitAndroidInput(ProtocolEvent.HorizontalSwipe(direction));
        }
    }

    /// <summary>
    /// Sends phone input now, or, while the phone is still confirming a new entry, holds it in
    /// order so a quick cross-and-click still lands. Input during an Accessibility outage is
    /// dropped as before, because Android cannot safely accept it then.
    /// </summary>
    private void EmitAndroidInput(ProtocolEvent protocolEvent)
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _stopping) == 1) return;
            var health = _controlHealth.Snapshot;
            if (health.CanProcessInput)
            {
                _events.Writer.TryWrite(protocolEvent);
            }
            else if (health.IsCaptured && !health.IsEntryConfirmed &&
                !_pendingEntryInput.TryAdd(protocolEvent))
            {
                DiagnosticLog.Write("pointer", "finish=pending_input_full;action=dropped");
            }
        }
    }

    private void OnSuppressedKeyboardInput(SuppressedKeyboardInput input)
    {
        if (Volatile.Read(ref _stopping) == 1) return;

        if (input.SystemCommand == "quit")
        {
            // This path must never depend on a responsive phone, socket, or event sender.
            ReleaseInputCapture();
            _requestStop();
            return;
        }

        if (!IsAndroidControlActive()) return;

        if (input.NavigationButton is not null)
        {
            var action = _mouseNavigation.Process(
                new SuppressedMouseInput("mouse_down", input.NavigationButton, 0));
            DiagnosticLog.Write(
                "navigation",
                $"source=browser_key;button={input.NavigationButton};" +
                $"finish={(action is null ? "duplicate" : "queued")}");
            if (action is not null)
            {
                EmitAndroidInput(ProtocolEvent.SystemAction(action));
            }
            return;
        }

        if (input.Command is "copy" or "cut" or "paste")
        {
            DiagnosticLog.Write(
                "clipboard",
                $"hook command={input.Command} androidControl={IsAndroidControlActive()}");
        }

        if (input.Text is not null)
        {
            EmitAndroidInput(ProtocolEvent.TextInput(input.Text));
        }
        else if (input.Command is not null)
        {
            EmitAndroidInput(ProtocolEvent.KeyCommand(input.Command));
        }
        else if (input.AndroidAction is not null)
        {
            EmitAndroidInput(ProtocolEvent.SystemAction(input.AndroidAction));
        }
    }

    private async Task SendEventsAsync(CancellationToken cancellationToken)
    {
        ProtocolEvent? deferred = null;
        while (deferred is not null || await _events.Reader.WaitToReadAsync(cancellationToken))
        {
            ProtocolEvent protocolEvent;
            if (deferred is { } deferredEvent)
            {
                protocolEvent = deferredEvent;
                deferred = null;
            }
            else if (!_events.Reader.TryRead(out protocolEvent))
            {
                continue;
            }

            if (protocolEvent.Kind == ProtocolEventKind.Move)
            {
                long totalDx = protocolEvent.Dx;
                long totalDy = protocolEvent.Dy;
                while (_events.Reader.TryRead(out var nextEvent))
                {
                    if (nextEvent.Kind == ProtocolEventKind.Move)
                    {
                        totalDx += nextEvent.Dx;
                        totalDy += nextEvent.Dy;
                        continue;
                    }
                    if (nextEvent.Kind == ProtocolEventKind.Exit)
                    {
                        protocolEvent = nextEvent;
                        totalDx = 0;
                        totalDy = 0;
                        break;
                    }

                    deferred = nextEvent;
                    break;
                }
                if (protocolEvent.Kind == ProtocolEventKind.Move)
                {
                    protocolEvent = ProtocolEvent.Move(
                        (int)Math.Clamp(totalDx, int.MinValue, int.MaxValue),
                        (int)Math.Clamp(totalDy, int.MinValue, int.MaxValue));
                }
            }

            await SendEventAsync(protocolEvent, cancellationToken);
        }
    }

    private async Task SendEventAsync(
        ProtocolEvent protocolEvent,
        CancellationToken cancellationToken)
    {
        switch (protocolEvent.Kind)
        {
            case ProtocolEventKind.Enter:
                var senderQueueMs = EntryElapsedMilliseconds(protocolEvent.ControlGeneration);
                var readiness = await _client.SendControlEnterAsync(
                    protocolEvent.Edge!.Value,
                    protocolEvent.NormalizedPosition,
                    _edgeDestinations,
                    cancellationToken);
                if (!readiness.Ready)
                {
                    DiagnosticLog.Write(
                        "pointer",
                        $"finish=rejected;generation={protocolEvent.ControlGeneration};" +
                        $"elapsedMs={EntryElapsedMilliseconds(protocolEvent.ControlGeneration)};" +
                        $"senderQueueMs={senderQueueMs};requestLockMs={readiness.RequestLockMilliseconds};" +
                        $"requestMs={readiness.RequestMilliseconds};" +
                        $"android={readiness.Diagnostic}");
                    _controlHealth.EndControl();
                    throw new InvalidOperationException(
                        "Android pointer control is not ready. Open the FoldBridge app and " +
                        "re-enable 'FoldBridge pointer control' in Android Accessibility settings. " +
                        $"Android: {readiness.Diagnostic}");
                }
                var confirmation = ConfirmEntryAndApplyBufferedMovement(
                    protocolEvent.ControlGeneration);
                DiagnosticLog.Write(
                    "pointer",
                    $"finish={(confirmation.Confirmed ? "ready" : "stale_ready")};" +
                    $"generation={protocolEvent.ControlGeneration};" +
                    $"elapsedMs={confirmation.ElapsedMilliseconds};" +
                    $"senderQueueMs={senderQueueMs};requestLockMs={readiness.RequestLockMilliseconds};" +
                    $"requestMs={readiness.RequestMilliseconds};" +
                    $"bufferedEvents={confirmation.BufferedMovement.EventCount};" +
                    $"bufferedDx={confirmation.BufferedMovement.Dx};" +
                    $"bufferedDy={confirmation.BufferedMovement.Dy};" +
                    $"bufferedInput={confirmation.BufferedInput};" +
                    $"android={readiness.Diagnostic}");
                if (!confirmation.Confirmed)
                {
                    break;
                }
                if (protocolEvent.Dx != 0 || protocolEvent.Dy != 0)
                {
                    await _client.SendMouseMoveAsync(
                        protocolEvent.Dx,
                        protocolEvent.Dy,
                        cancellationToken);
                }
                if (confirmation.StillInControl)
                {
                    _imeActivationTask = _imeHandoff.SetAndroidControl(true);
                }
                break;
            case ProtocolEventKind.Exit:
                await _client.SendControlExitAsync(cancellationToken);
                _ = _imeHandoff.SetAndroidControl(false);
                break;
            case ProtocolEventKind.Move:
                await _client.SendMouseMoveAsync(protocolEvent.Dx, protocolEvent.Dy, cancellationToken);
                break;
            case ProtocolEventKind.MouseDown:
                await _client.SendMouseButtonAsync(
                    "mouse_down",
                    protocolEvent.Button!,
                    cancellationToken);
                break;
            case ProtocolEventKind.MouseUp:
                await _client.SendMouseButtonAsync(
                    "mouse_up",
                    protocolEvent.Button!,
                    cancellationToken);
                break;
            case ProtocolEventKind.MouseWheel:
                await _client.SendMouseWheelAsync(
                    ScaleWheelDelta(
                        protocolEvent.WheelDelta,
                        _inputSettings.ScrollSpeedPercent),
                    cancellationToken);
                break;
            case ProtocolEventKind.TextInput:
                await _imeActivationTask.WaitAsync(cancellationToken);
                await _client.SendTextInputAsync(protocolEvent.Text!, cancellationToken);
                break;
            case ProtocolEventKind.HorizontalSwipe:
                await _client.SendHorizontalSwipeAsync(protocolEvent.WheelDelta, cancellationToken);
                break;
            case ProtocolEventKind.KeyCommand:
                await _imeActivationTask.WaitAsync(cancellationToken);
                await SendKeyCommandAsync(protocolEvent.Command!, cancellationToken);
                break;
            case ProtocolEventKind.AndroidAction:
                await _client.SendAndroidActionAsync(
                    protocolEvent.AndroidAction!,
                    cancellationToken);
                break;
        }
    }

    private async Task KeepLinkWarmAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(LinkWarmth.KeepAliveInterval, cancellationToken);
                if (!_linkWarmth.ShouldKeepWarm(IsAndroidControlActive(), Stopwatch.GetTimestamp())) continue;
                if (Stopwatch.GetElapsedTime(_client.LastSentTimestamp) < LinkWarmth.KeepAliveInterval) continue;
                await _client.SendKeepAliveAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Session shutdown.
        }
        catch (Exception error)
        {
            // Keep-alives only reduce latency; the heartbeat reports a broken connection.
            DiagnosticLog.Write("connection", $"finish=keepalive_stopped;errorType={error.GetType().Name}");
        }
    }

    private EntryConfirmation ConfirmEntryAndApplyBufferedMovement(int generation)
    {
        lock (_sync)
        {
            var elapsedMilliseconds = EntryElapsedMilliseconds(generation);
            if (!_controlHealth.ConfirmEntry(generation))
            {
                return new EntryConfirmation(false, false, default, 0, elapsedMilliseconds);
            }

            var bufferedMovement = _pendingEntryMovement.Take(generation);
            var bufferedInput = _pendingEntryInput.EventCount;
            var held = _pendingEntryInput.Take();
            _entryGeneration = 0;
            _entryStartedTimestamp = 0;
            // Replay in order: each movement segment, then the click or key made after it.
            foreach (var item in held)
            {
                if (item.Kind != ProtocolEventKind.Move)
                {
                    _events.Writer.TryWrite(item);
                    continue;
                }
                var decision = _stateMachine.Process(item.Dx, item.Dy, default);
                if (decision.ExitedAndroid)
                {
                    CompleteExit(decision, "buffered_entry_exit", bufferedMovement);
                    return new EntryConfirmation(
                        true,
                        false,
                        bufferedMovement,
                        bufferedInput,
                        elapsedMilliseconds);
                }
                if (decision.SendMovement)
                {
                    _events.Writer.TryWrite(ProtocolEvent.Move(item.Dx, item.Dy));
                }
            }

            return new EntryConfirmation(
                true,
                _controlHealth.CanProcessInput,
                bufferedMovement,
                bufferedInput,
                elapsedMilliseconds);
        }
    }

    private long EntryElapsedMilliseconds(int generation)
    {
        lock (_sync)
        {
            var started = _entryGeneration == generation ? _entryStartedTimestamp : 0;
            return ElapsedMilliseconds(started);
        }
    }

    private async Task SendKeyCommandAsync(
        string command,
        CancellationToken cancellationToken)
    {
        if (command == "paste")
        {
            var text = WindowsClipboard.ReadText();
            if (text is null)
            {
                Console.WriteLine("Clipboard: Windows clipboard has no text; using Android clipboard");
                await _client.SendKeyCommandAsync(command, cancellationToken);
                return;
            }

            var result = await _client.SendClipboardPasteAsync(text, cancellationToken);
            var requestId = result.RequestId[..Math.Min(8, result.RequestId.Length)];
            DiagnosticLog.Write(
                "clipboard",
                $"request={requestId} direction=windows_to_android;android={result.Diagnostic}" +
                $";inputLength={text.Length};accepted={result.Accepted}");
            Console.WriteLine(
                result.Accepted
                    ? $"Clipboard: Windows -> Fold ({text.Length} characters; commit accepted)"
                    : "Clipboard: Fold editor rejected the paste; nothing was inserted");
            return;
        }

        if (command is "copy" or "cut")
        {
            var result = await _client.RequestClipboardTextAsync(
                cut: command == "cut",
                cancellationToken);
            var requestId = result.RequestId[..Math.Min(8, result.RequestId.Length)];
            var text = result.Text;
            DiagnosticLog.Write(
                "clipboard",
                $"request={requestId} android={result.Diagnostic};responseLength={text?.Length ?? 0}");
            if (text is null)
            {
                DiagnosticLog.Write(
                    "clipboard",
                    $"request={requestId} finish=no_android_text");
                Console.WriteLine("Clipboard: no Fold text selection was available");
                ReportClipboardFailure(
                    "Fold copy did not sync",
                    "Android did not expose fresh selected text. The Windows clipboard was left unchanged.");
                return;
            }

            var clipboardOwner = _inputHost?.WindowHandle ?? IntPtr.Zero;
            var writeSucceeded = WindowsClipboard.WriteText(text, clipboardOwner);
            var readback = WindowsClipboard.ReadText();
            DiagnosticLog.Write(
                "clipboard",
                $"request={requestId} ownerPresent={clipboardOwner != IntPtr.Zero}" +
                $";writeSuccess={writeSucceeded};readbackLength={readback?.Length ?? 0}" +
                $";matchesResponse={string.Equals(text, readback, StringComparison.Ordinal)}");
            Console.WriteLine(
                writeSucceeded
                    ? $"Clipboard: Fold -> Windows ({text.Length} characters; write verified)"
                    : "Clipboard: Windows rejected the new value; copy did not sync");
            if (!writeSucceeded)
            {
                ReportClipboardFailure(
                    "Fold copy did not sync",
                    "Windows rejected the fresh Android clipboard value. The old Windows clipboard remains unchanged.");
            }
            return;
        }

        await _client.SendKeyCommandAsync(command, cancellationToken);
    }

    private async Task SynchronizeAndroidClipboardAsync(CancellationToken cancellationToken)
    {
        var generation = _controlHealth.Generation;
        var afterSequence = Interlocked.Read(ref _androidClipboardSequence);
        var result = await _client.PollClipboardAsync(afterSequence, cancellationToken);
        if (!result.Active)
        {
            _controlHealth.ReportInputUnavailable(generation);
            var inactivePolls = Interlocked.Increment(ref _clipboardInactivePolls);
            if (inactivePolls == 1)
            {
                Interlocked.Exchange(
                    ref _healthFreezeStartedTimestamp,
                    Stopwatch.GetTimestamp());
                DiagnosticLog.Write(
                    "pointer",
                    $"health=unavailable;action=freeze_input;android={result.Diagnostic}");
            }
            if (
                inactivePolls == ClipboardInactiveWarningPolls &&
                IsAndroidEntryConfirmed() &&
                _controlHealth.Generation == generation
            )
            {
                DiagnosticLog.Write(
                    "clipboard",
                    $"direction=android_to_windows;android={result.Diagnostic};finish=inactive");
                ReportClipboardFailure(
                    "Android Accessibility is unavailable",
                    "FoldBridge released Windows input safely and will reconnect automatically.");
                throw new AndroidInputUnavailableException(
                    $"Android Accessibility stayed unavailable; Android: {result.Diagnostic}");
            }
            return;
        }
        _controlHealth.ReportInputAvailable(generation);
        var recoveredAfterPolls = Interlocked.Exchange(ref _clipboardInactivePolls, 0);
        PointerMovementBatch unavailableMovement;
        lock (_sync)
        {
            unavailableMovement = _unavailableMovement.Take(generation);
        }
        if (recoveredAfterPolls > 0)
        {
            var freezeStarted = Interlocked.Exchange(ref _healthFreezeStartedTimestamp, 0);
            DiagnosticLog.Write(
                "pointer",
                $"health=ready;action=resume_input;inactivePolls={recoveredAfterPolls};" +
                $"freezeMs={ElapsedMilliseconds(freezeStarted)};" +
                $"ignoredEvents={unavailableMovement.EventCount};" +
                $"ignoredDx={unavailableMovement.Dx};ignoredDy={unavailableMovement.Dy}");
        }
        if (
            !IsAndroidEntryConfirmed() ||
            _controlHealth.Generation != generation ||
            result.Sequence <= afterSequence
        ) return;

        Interlocked.Exchange(ref _androidClipboardSequence, result.Sequence);
        var requestId = result.RequestId[..Math.Min(8, result.RequestId.Length)];
        if (result.Text is null)
        {
            DiagnosticLog.Write(
                "clipboard",
                $"request={requestId} direction=android_to_windows;sequence={result.Sequence};" +
                $"android={result.Diagnostic};finish=no_android_text");
            ReportClipboardFailure(
                "Fold copy did not sync",
                "Android reported a new clipboard action but did not expose text. The Windows clipboard was left unchanged.");
            return;
        }

        var current = WindowsClipboard.ReadText();
        if (string.Equals(current, result.Text, StringComparison.Ordinal))
        {
            DiagnosticLog.Write(
                "clipboard",
                $"request={requestId} direction=android_to_windows;sequence={result.Sequence};" +
                $"android={result.Diagnostic};finish=already_current;resultLength={result.Text.Length}");
            return;
        }

        var clipboardOwner = _inputHost?.WindowHandle ?? IntPtr.Zero;
        var writeSucceeded = WindowsClipboard.WriteText(result.Text, clipboardOwner);
        var readback = WindowsClipboard.ReadText();
        DiagnosticLog.Write(
            "clipboard",
            $"request={requestId} direction=android_to_windows;sequence={result.Sequence};" +
            $"android={result.Diagnostic};ownerPresent={clipboardOwner != IntPtr.Zero};" +
            $"writeSuccess={writeSucceeded};readbackLength={readback?.Length ?? 0};" +
            $"matchesResponse={string.Equals(result.Text, readback, StringComparison.Ordinal)}");
        Console.WriteLine(
            writeSucceeded
                ? $"Clipboard: Fold -> Windows ({result.Text.Length} characters; auto-synced)"
                : "Clipboard: Windows rejected the fresh Fold value; old clipboard retained");
        if (!writeSucceeded)
        {
            ReportClipboardFailure(
                "Fold copy did not sync",
                "Windows rejected the fresh Android clipboard value. The old Windows clipboard remains unchanged.");
        }
    }

    private void ReportClipboardFailure(string summary, string detail) =>
        _clipboardNotice(new FoldBridgeClipboardNotice(summary, detail));

    internal void ReleaseInputCapture()
    {
        Interlocked.Exchange(ref _stopping, 1);
        _horizontalSwipe.Reset();
        _controlHealth.EndControl();
        Interlocked.Exchange(ref _androidClipboardSequence, 0);
        Interlocked.Exchange(ref _clipboardInactivePolls, 0);
        _mouseNavigation.Reset();
        _pointerScaler.Reset();
        Interlocked.Exchange(ref _healthFreezeStartedTimestamp, 0);

        // Fail open first. Cleanup below may involve another thread or a dead transport.
        _cursorGate.FailOpen();
        Interlocked.Exchange(ref _inputHost, null)?.Dispose();
        _client.AbortTransport();

        var lockTaken = false;
        try
        {
            Monitor.TryEnter(_sync, TimeSpan.FromMilliseconds(250), ref lockTaken);
            if (lockTaken)
            {
                _pendingEntryMovement.Clear();
                _pendingEntryInput.Clear();
                _unavailableMovement.Clear();
                _entryGeneration = 0;
                _entryStartedTimestamp = 0;
                if (_stateMachine.ForceWindowsMode())
                {
                    _events.Writer.TryWrite(ProtocolEvent.Exit());
                }
            }
        }
        finally
        {
            if (lockTaken) Monitor.Exit(_sync);
        }
    }

    private void ReleaseCursorFromInputThread()
    {
        Interlocked.Exchange(ref _stopping, 1);
        _horizontalSwipe.Reset();
        _controlHealth.EndControl();
        _mouseNavigation.Reset();
        _pointerScaler.Reset();
        lock (_sync)
        {
            _pendingEntryMovement.Clear();
            _pendingEntryInput.Clear();
            _unavailableMovement.Clear();
            _entryGeneration = 0;
            _entryStartedTimestamp = 0;
        }
        Interlocked.Exchange(ref _healthFreezeStartedTimestamp, 0);
        _cursorGate.FailOpen();
    }

    internal static int ScaleWheelDelta(int delta, int speedPercent)
    {
        if (delta == 0) return 0;
        var normalizedPercent = HandoffConfiguration.NormalizeScrollSpeedPercent(speedPercent);
        var scaled = Math.Round(
            delta * (double)normalizedPercent / 100,
            MidpointRounding.AwayFromZero);
        if (scaled == 0) return Math.Sign(delta);
        return (int)Math.Clamp(scaled, int.MinValue, int.MaxValue);
    }

    private static long ElapsedMilliseconds(long startedTimestamp) =>
        startedTimestamp == 0
            ? 0
            : (long)Math.Round(Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds);

    private readonly record struct EntryConfirmation(
        bool Confirmed,
        bool StillInControl,
        PointerMovementBatch BufferedMovement,
        int BufferedInput,
        long ElapsedMilliseconds);

    internal enum ProtocolEventKind
    {
        Enter,
        Exit,
        Move,
        MouseDown,
        MouseUp,
        MouseWheel,
        HorizontalSwipe,
        TextInput,
        KeyCommand,
        AndroidAction,
    }

    internal readonly record struct ProtocolEvent(
        ProtocolEventKind Kind,
        int Dx,
        int Dy,
        double NormalizedPosition,
        HandoffEdge? Edge,
        string? Button,
        int WheelDelta,
        string? Text,
        string? Command,
        string? AndroidAction,
        int ControlGeneration)
    {
        public static ProtocolEvent Enter(
            HandoffEdge edge,
            double normalizedPosition,
            int controlGeneration,
            int initialDx,
            int initialDy) =>
            new(
                ProtocolEventKind.Enter,
                initialDx,
                initialDy,
                normalizedPosition,
                edge,
                null,
                0,
                null,
                null,
                null,
                controlGeneration);

        public static ProtocolEvent Exit() =>
            new(ProtocolEventKind.Exit, 0, 0, 0, null, null, 0, null, null, null, 0);

        public static ProtocolEvent Move(int dx, int dy) =>
            new(ProtocolEventKind.Move, dx, dy, 0, null, null, 0, null, null, null, 0);

        public static ProtocolEvent MouseDown(string button) =>
            new(ProtocolEventKind.MouseDown, 0, 0, 0, null, button, 0, null, null, null, 0);

        public static ProtocolEvent MouseUp(string button) =>
            new(ProtocolEventKind.MouseUp, 0, 0, 0, null, button, 0, null, null, null, 0);

        public static ProtocolEvent MouseWheel(int delta) =>
            new(ProtocolEventKind.MouseWheel, 0, 0, 0, null, null, delta, null, null, null, 0);

        public static ProtocolEvent HorizontalSwipe(int direction) =>
            new(ProtocolEventKind.HorizontalSwipe, 0, 0, 0, null, null, direction, null, null, null, 0);

        public static ProtocolEvent TextInput(string text) =>
            new(ProtocolEventKind.TextInput, 0, 0, 0, null, null, 0, text, null, null, 0);

        public static ProtocolEvent KeyCommand(string command) =>
            new(ProtocolEventKind.KeyCommand, 0, 0, 0, null, null, 0, null, command, null, 0);

        public static ProtocolEvent SystemAction(string action) =>
            new(ProtocolEventKind.AndroidAction, 0, 0, 0, null, null, 0, null, null, action, 0);
    }

    private const int ClipboardInactiveWarningPolls = 20;
}
