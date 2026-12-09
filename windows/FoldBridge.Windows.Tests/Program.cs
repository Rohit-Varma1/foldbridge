using FoldBridge.Windows;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

var tests = new (string Name, Action Run)[]
{
    ("stays on Windows away from the right edge", StaysOnWindowsAwayFromEdge),
    ("enters from the right at mapped screen height", EntersAndroidFromRight),
    ("returns only after continuing left at Android edge", ReturnsAfterContinuingLeft),
    ("returns on a fast movement crossing the Android edge", ReturnsOnFastEdgeCrossing),
    ("supports a configured left-side Fold", SupportsLeftPlacement),
    ("does not treat a right external monitor as the left Fold", KeepsRightExternalMonitorFreeWithFoldLeft),
    ("supports a configured top-side Fold", SupportsTopPlacement),
    ("supports a configured bottom-side Fold", SupportsBottomPlacement),
    ("supports negative target-display coordinates", SupportsNegativeScreenCoordinates),
    ("bridges through the Fold between two Windows displays", BridgesBetweenTwoDisplays),
    ("buffers movement while Android entry is pending", BuffersPendingEntryMovement),
    ("keeps clicks and keys made during a pending entry in order", KeepsPendingEntryInputInOrder),
    ("cancels a pending entry when movement reverses", CancelsPendingEntryOnReverse),
    ("allows edge escape while Android input is unavailable", EscapesUnavailableAndroidInput),
    ("labels the real destinations on Android and Windows edges", LabelsEdgeDestinations),
    ("points Windows phone labels through every supported edge", LabelsAllWindowsPhoneEdges),
    ("positions Windows phone labels inside every display edge", PositionsWindowsPhoneLabels),
    ("bounds configurable Windows label brightness", BoundsWindowsLabelBrightness),
    ("keeps a single-sided Fold as a dead end", KeepsSingleSidedFoldAsDeadEnd),
    ("sends only movement the phone pointer can make at its edges", SendsClampedPhoneMovement),
    ("follows the phone's display when it rotates or folds", FollowsPhoneDisplayChanges),
    ("takes display-size updates out of the reply stream", () => ImeHandoffWorkerTests.ReceivesDisplayGeometryBetweenRepliesAsync().GetAwaiter().GetResult()),
    ("detects the Windows display beyond the Fold", DetectsBridgeNeighbor),
    ("selects a persisted display by number or device name", SelectsConfiguredDisplay),
    ("parses all supported Fold positions", ParsesHandoffEdges),
    ("translates suppressed mouse buttons", TranslatesMouseButtons),
    ("preserves signed wheel delta", PreservesSignedWheelDelta),
    ("routes direct touchpad window messages without losing small deltas", TouchpadScrollTests.DirectWindowDelivery),
    ("releases direct touchpad routing with control and disposal", TouchpadScrollTests.ControlLifecycle),
    ("consumes ordinary mouse wheels before window delivery", TouchpadScrollTests.OrdinaryWheelStillConsumed),
    ("preserves Windows focus and keeps scroll axes separate", TouchpadScrollTests.KeepsFocusAndAxes),
    ("sends one horizontal swipe per touchpad burst", HorizontalSwipeTests.OneSwipePerBurst),
    ("rejects vertical noise and tentative horizontal reversals", HorizontalSwipeTests.RejectsVerticalNoiseAndReversals),
    ("resets horizontal gesture intent between handoffs", HorizontalSwipeTests.ResetsBetweenControlSessions),
    ("keeps horizontal hook and direct window input separate from vertical", HorizontalSwipeTests.HorizontalInputRoutesKeepTheirAxis),
    ("sends horizontal gestures safely through the compatible protocol", () => SendsHorizontalSwipeAsync().GetAwaiter().GetResult()),
    ("scales Android wheel speed without changing direction", ScalesAndroidWheelSpeed),
    ("scales Fold pointer speed smoothly and independently", ScalesFoldPointerSpeed),
    ("updates live input speeds safely", UpdatesLiveInputSpeeds),
    ("translates standard Windows thumb buttons", TranslatesThumbButtons),
    ("translates device-level raw thumb flags", TranslatesRawThumbButtons),
    ("maps dedicated mouse buttons to Android navigation", MapsDedicatedMouseNavigation),
    ("keeps right-click dedicated to Android long-press", KeepsRightClickForLongPress),
    ("backs off USB reconnect checks within a short bound", BoundsReconnectDelay),
    ("retries transport loss but stops on incompatible builds", ClassifiesReconnectFailures),
    ("keeps USB and wireless ADB device selection separate", SelectsRequestedTransport),
    ("prefers a single discovered wireless Fold over a stale saved address", PrefersAutomaticWirelessDiscovery),
    ("validates optional wireless debugging endpoints", ValidatesWirelessEndpoints),
    ("detects ADB delayed-ack support for smooth wireless streams", DetectsAdbDelayedAck),
    ("keeps the wireless link awake only near or on the phone", KeepsLinkWarmNearThePhone),
    ("sends one-way keep-alives the phone ignores", () => ImeHandoffWorkerTests.SendsKeepAliveAsync().GetAwaiter().GetResult()),
    ("maps editing and navigation keys", MapsEditingAndNavigationKeys),
    ("maps control shortcuts", MapsControlShortcuts),
    ("leaves printable keys for Unicode translation", LeavesPrintableKeysForUnicodeTranslation),
    ("maps Android navigation shortcuts", MapsAndroidNavigationShortcuts),
    ("sends App Search over the live FoldBridge protocol", SendsAppSearchOverLiveProtocol),
    ("maps the Fold emergency-stop shortcut", MapsEmergencyStopShortcut),
    ("recognizes the enabled FoldBridge IME", RecognizesEnabledFoldBridgeIme),
    ("reads a one-command keyboard switch and refuses unsafe names", ParsesKeyboardSwitch),
    ("reports the platform-tools version from adb", ReadsAdbVersionLine),
    ("coalesces obsolete keyboard restores on quick re-entry", () => ImeHandoffWorkerTests.SkipsObsoleteRestoreAsync().GetAwaiter().GetResult()),
    ("serializes keyboard restoration before a later activation", () => ImeHandoffWorkerTests.SerializesRunningRestoreAsync().GetAwaiter().GetResult()),
    ("bounds stalled keyboard work and accepts the next owner", () => ImeHandoffWorkerTests.TimesOutAndAcceptsNextOwnerAsync().GetAwaiter().GetResult()),
    ("stops keyboard work before final lease restoration", () => ImeHandoffWorkerTests.StopsBeforeLeaseCleanupAsync().GetAwaiter().GetResult()),
    ("sends entry and movement while keyboard restoration is pending", () => ImeHandoffWorkerTests.PointerSenderBypassesRestoreAsync().GetAwaiter().GetResult()),
    ("sends entry without waiting for an older protocol reply", () => ImeHandoffWorkerTests.SendsEntryWithoutWaitingForAnOlderReplyAsync().GetAwaiter().GetResult()),
    ("fails pending requests and reconnects when the phone disconnects", () => ImeHandoffWorkerTests.FailsPendingRequestsWhenThePhoneDisconnectsAsync().GetAwaiter().GetResult()),
    ("cancels the pointer sender without awaiting stalled keyboard work", () => ImeHandoffWorkerTests.CancelsSenderWhileKeyboardIsPendingAsync().GetAwaiter().GetResult()),
    ("bounds clipboard text without exposing content", BoundsClipboardText),
    ("requires a real owner for Windows clipboard writes", RequiresClipboardOwner),
    ("rejects a mismatched Android build", RejectsMismatchedAndroidBuild),
    ("requires Android pointer readiness before Fold input", RequiresPointerReadiness),
    ("sends edge destinations with pointer entry", SendsEdgeDestinationLabels),
    ("shows the Phone edge hints only while the phone is connected", ShowsPhoneHintsOnlyWhileConnected),
    ("starts FoldBridge on the phone once per not-listening streak", StartsPhoneOncePerStreak),
    ("leaves FoldBridge off after the user stops it on the phone", LeavesPhoneOffAfterUserStopsIt),
    ("builds the ADB command that starts FoldBridge on the phone", BuildsPhoneStartCommand),
    ("keeps a chosen phone and never falls back to another phone", KeepsChosenPhone),
    ("names phones by model for the phone list", NamesPhonesByModel),
    ("blocks Fold input until Android confirms readiness", BlocksInputUntilReadiness),
    ("freezes and resumes Fold input across transient Accessibility loss", RecoversTransientInputHealth),
    ("ignores stale readiness from an ended handoff", IgnoresStaleReadiness),
    ("transfers clipboard text through matched protocol v2", TransfersClipboardText),
    ("fits the desk layout inside the settings canvas", FitsDeskLayoutInsideCanvas),
    ("places the phone beside each display edge", PlacesPhoneBesideEachEdge),
    ("straddles the seam when the phone bridges two displays", StraddlesBridgeSeam),
    ("snaps a dragged phone to the nearest display edge", SnapsDraggedPhone),
};

foreach (var (name, run) in tests)
{
    run();
    Console.WriteLine($"PASS: {name}");
}

Console.WriteLine($"FoldBridge edge-handoff tests: {tests.Length} passed");

static void KeepsLinkWarmNearThePhone()
{
    var laptop = new WindowsDisplay("\\\\.\\DISPLAY1", new ScreenRect(0, 0, 1920, 1200), true);
    var monitor = new WindowsDisplay("\\\\.\\DISPLAY2", new ScreenRect(1920, 0, 4480, 1440), false);
    var routes = new[] { new HandoffRoute(laptop, HandoffEdge.Left, HandoffEdge.Right) };
    True(LinkWarmth.IsNearEntryEdge(routes, new ScreenPoint(LinkWarmth.NearEdgeDistance, 500)));
    True(!LinkWarmth.IsNearEntryEdge(routes, new ScreenPoint(LinkWarmth.NearEdgeDistance + 1, 500)));
    True(!LinkWarmth.IsNearEntryEdge(routes, new ScreenPoint(1930, 500)));
    var topRoute = new[] { new HandoffRoute(monitor, HandoffEdge.Top, HandoffEdge.Bottom) };
    True(LinkWarmth.IsNearEntryEdge(topRoute, new ScreenPoint(3000, 40)));
    True(!LinkWarmth.IsNearEntryEdge(topRoute, new ScreenPoint(3000, 1000)));

    var second = System.Diagnostics.Stopwatch.Frequency;
    var warmth = new LinkWarmth();
    True(!warmth.ShouldKeepWarm(phoneHasControl: false, 10 * second));
    True(warmth.ShouldKeepWarm(phoneHasControl: true, 10 * second));
    warmth.CursorMoved(routes, new ScreenPoint(1500, 500), 10 * second);
    True(!warmth.ShouldKeepWarm(phoneHasControl: false, 10 * second + 1));
    warmth.CursorMoved(routes, new ScreenPoint(100, 500), 10 * second);
    True(warmth.ShouldKeepWarm(phoneHasControl: false, 11 * second));
    True(!warmth.ShouldKeepWarm(phoneHasControl: false, 12 * second));
    warmth.ControlReturned(20 * second);
    True(warmth.ShouldKeepWarm(phoneHasControl: false, 22 * second));
    True(!warmth.ShouldKeepWarm(phoneHasControl: false, 23 * second + 1));
}

static void ParsesKeyboardSwitch()
{
    var result = AndroidImeLease.ParseKeyboardSwitch(
        "before=com.google.android.inputmethod.latin/com.android.inputmethod.latin.LatinIME\r\n" +
        $"after={AndroidImeLease.FoldBridgeIme}\n");
    Equal("com.google.android.inputmethod.latin/com.android.inputmethod.latin.LatinIME", result.Before);
    Equal(AndroidImeLease.FoldBridgeIme, result.After);
    var unknown = AndroidImeLease.ParseKeyboardSwitch("before=null\nafter=\n");
    True(unknown.Before is null && unknown.After is null);
    True(AndroidImeLease.ParseKeyboardSwitch("").Before is null);
    True(AndroidImeLease.IsSafeComponent(AndroidImeLease.FoldBridgeIme));
    True(AndroidImeLease.IsSafeComponent("com.example/.Outer$Inner"));
    True(!AndroidImeLease.IsSafeComponent("com.example/.Ime'; reboot; '"));
    True(!AndroidImeLease.IsSafeComponent("com.example/.Ime $(reboot)"));
    True(!AndroidImeLease.IsSafeComponent(""));
}

static void ReadsAdbVersionLine()
{
    Equal("Version 37.0.0-14910828", AdbConnectionTools.VersionLine(
        "Android Debug Bridge version 1.0.41\r\nVersion 37.0.0-14910828\r\nInstalled as C:\\adb.exe\r\n"));
    Equal("unknown", AdbConnectionTools.VersionLine("Android Debug Bridge version 1.0.32\n"));
}

static void KeepsPendingEntryInputInOrder()
{
    var pending = new PendingEntryInput();
    pending.AddMovement(5, 0);
    pending.AddMovement(3, 1);
    True(pending.TryAdd(WindowsEdgeHandoffSession.ProtocolEvent.MouseDown("left")));
    pending.AddMovement(2, 2);
    True(pending.TryAdd(WindowsEdgeHandoffSession.ProtocolEvent.MouseUp("left")));
    True(pending.TryAdd(WindowsEdgeHandoffSession.ProtocolEvent.TextInput("a")));
    pending.AddMovement(1, 0);
    Equal(3, pending.EventCount);
    var held = pending.Take();
    Equal(6, held.Count);
    Equal(WindowsEdgeHandoffSession.ProtocolEvent.Move(8, 1), held[0]);
    Equal(WindowsEdgeHandoffSession.ProtocolEvent.MouseDown("left"), held[1]);
    Equal(WindowsEdgeHandoffSession.ProtocolEvent.Move(2, 2), held[2]);
    Equal(WindowsEdgeHandoffSession.ProtocolEvent.MouseUp("left"), held[3]);
    Equal(WindowsEdgeHandoffSession.ProtocolEvent.TextInput("a"), held[4]);
    Equal(WindowsEdgeHandoffSession.ProtocolEvent.Move(1, 0), held[5]);
    Equal(0, pending.Take().Count);

    for (var index = 0; index < PendingEntryInput.MaximumEvents; index++)
    {
        True(pending.TryAdd(WindowsEdgeHandoffSession.ProtocolEvent.MouseWheel(120)));
    }
    True(!pending.TryAdd(WindowsEdgeHandoffSession.ProtocolEvent.MouseWheel(120)));
    pending.AddMovement(4, 4);
    pending.Clear();
    Equal(0, pending.EventCount);
    Equal(0, pending.Take().Count);
}

static void DetectsAdbDelayedAck()
{
    True(AdbConnectionTools.HasDelayedAck("shell_v2,cmd,delayed_ack,abb_exec\r\n"));
    True(AdbConnectionTools.HasDelayedAck("delayed_ack"));
    True(!AdbConnectionTools.HasDelayedAck("shell_v2,cmd,abb_exec\n"));
    True(!AdbConnectionTools.HasDelayedAck("not_delayed_ack_really,delayed_acks"));
    True(!AdbConnectionTools.HasDelayedAck(""));
}

static void StaysOnWindowsAwayFromEdge()
{
    var machine = new EdgeHandoffStateMachine(1848, 2448);
    var decision = machine.Process(
        dx: 12,
        dy: 0,
        windowsCursor: new ScreenPoint(1910, 500),
        targetDisplay: new ScreenRect(0, 0, 1920, 1080));

    Equal(ControlMode.Windows, machine.Mode);
    Equal(default(HandoffDecision), decision);
}

static void EntersAndroidFromRight()
{
    var machine = new EdgeHandoffStateMachine(1848, 2448);
    var decision = machine.Process(
        dx: 7,
        dy: 3,
        windowsCursor: new ScreenPoint(1919, 540),
        targetDisplay: new ScreenRect(0, 0, 1920, 1080));

    Equal(ControlMode.Android, machine.Mode);
    True(decision.EnteredAndroid);
    True(decision.SendMovement);
    Equal(7, decision.Dx);
    Equal(3, decision.Dy);
    Near(540.0 / 1079.0, decision.NormalizedPosition, 0.000001);
}

static void ReturnsAfterContinuingLeft()
{
    var machine = new EdgeHandoffStateMachine(100, 200);
    machine.Process(1, 0, new ScreenPoint(1919, 500), new ScreenRect(0, 0, 1920, 1080));

    var reachesEdge = machine.Process(-1, 0, default, default);
    Equal(ControlMode.Android, machine.Mode);
    True(reachesEdge.SendMovement);
    True(!reachesEdge.ExitedAndroid);

    var crossesEdge = machine.Process(-1, 0, default, default);
    Equal(ControlMode.Windows, machine.Mode);
    True(crossesEdge.ExitedAndroid);
    True(!crossesEdge.SendMovement);
}

static void SupportsNegativeScreenCoordinates()
{
    var machine = new EdgeHandoffStateMachine(100, 100);
    var decision = machine.Process(
        dx: 2,
        dy: 0,
        windowsCursor: new ScreenPoint(1279, 0),
        targetDisplay: new ScreenRect(-1920, -1080, 1280, 1080));

    True(decision.EnteredAndroid);
    Near(1080.0 / 2159.0, decision.NormalizedPosition, 0.000001);
}

static void BridgesBetweenTwoDisplays()
{
    var laptop = new WindowsDisplay(
        "laptop",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var external = new WindowsDisplay(
        "external",
        new ScreenRect(1920, 0, 3840, 1080),
        false);
    var configuration = new HandoffConfiguration(
        laptop,
        HandoffEdge.Right,
        external);
    var machine = new DisplayBridgeStateMachine(100, 200, configuration.Routes);

    machine.Process(1, 0, new ScreenPoint(1900, 540));
    var enteredFromLaptop = machine.Process(30, 0, new ScreenPoint(1930, 540));
    Equal(laptop, enteredFromLaptop.EnteredRoute?.Display);
    Equal(HandoffEdge.Left, enteredFromLaptop.EnteredRoute?.AndroidEdge);

    var exitedToExternal = machine.Process(80, 0, default);
    Equal(external, exitedToExternal.ExitedRoute?.Display);
    Equal(HandoffEdge.Left, exitedToExternal.ExitedRoute?.WindowsEdge);

    var externalReturn = DisplayBridgeStateMachine.PointAtEdge(
        external.Bounds,
        HandoffEdge.Left,
        exitedToExternal.NormalizedPosition,
        inset: 3);
    machine.SetWindowsCursorPosition(externalReturn);
    var movesAwayOnExternal = machine.Process(10, 0, new ScreenPoint(1933, 540));
    True(!movesAwayOnExternal.EnteredAndroid);

    var enteredFromExternal = machine.Process(-20, 0, new ScreenPoint(1913, 540));
    Equal(external, enteredFromExternal.EnteredRoute?.Display);
    Equal(HandoffEdge.Right, enteredFromExternal.EnteredRoute?.AndroidEdge);

    var exitedToLaptop = machine.Process(-80, 0, default);
    Equal(laptop, exitedToLaptop.ExitedRoute?.Display);
    Equal(HandoffEdge.Right, exitedToLaptop.ExitedRoute?.WindowsEdge);
}

static void BuffersPendingEntryMovement()
{
    var buffer = new PendingPointerMovementBuffer();
    buffer.Begin(7);
    buffer.Add(7, 12, -4);
    buffer.Add(6, 500, 500);
    buffer.Add(7, 8, 5);

    var expected = new PointerMovementBatch(20, 1, 2);
    Equal(expected, buffer.Snapshot(7));
    Equal(default(PointerMovementBatch), buffer.Snapshot(6));
    Equal(expected, buffer.Take(7));
    Equal(default(PointerMovementBatch), buffer.Snapshot(7));
}

static void CancelsPendingEntryOnReverse()
{
    var laptop = new WindowsDisplay(
        "laptop",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var external = new WindowsDisplay(
        "external",
        new ScreenRect(1920, 0, 3840, 1080),
        false);
    var configuration = new HandoffConfiguration(
        laptop,
        HandoffEdge.Right,
        external);
    var machine = new DisplayBridgeStateMachine(100, 200, configuration.Routes);

    machine.Process(1, 0, new ScreenPoint(1900, 540));
    var entered = machine.Process(4, 0, new ScreenPoint(1919, 540));
    True(entered.EnteredAndroid);

    var reachesEdge = machine.TryCancelPendingEntry(-4, 0);
    True(!reachesEdge.ExitedAndroid);
    Equal(ControlMode.Android, machine.Mode);

    var crossesEntryEdge = machine.TryCancelPendingEntry(-5, 0);
    Equal(laptop, crossesEntryEdge.ExitedRoute?.Display);
    Equal(ControlMode.Windows, machine.Mode);
}

static void EscapesUnavailableAndroidInput()
{
    var laptop = new WindowsDisplay(
        "laptop",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var external = new WindowsDisplay(
        "external",
        new ScreenRect(1920, 0, 3840, 1080),
        false);
    var configuration = new HandoffConfiguration(
        laptop,
        HandoffEdge.Right,
        external);
    var machine = new DisplayBridgeStateMachine(100, 200, configuration.Routes);

    machine.Process(1, 0, new ScreenPoint(1900, 540));
    machine.Process(4, 0, new ScreenPoint(1919, 540));
    var exitsFarEdge = machine.TryExitWhileInputUnavailable(96, 0);

    Equal(external, exitsFarEdge.ExitedRoute?.Display);
    Equal(ControlMode.Windows, machine.Mode);
}

static void LabelsEdgeDestinations()
{
    var laptop = new WindowsDisplay(
        "\\\\.\\DISPLAY1",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var monitor = new WindowsDisplay(
        "\\\\.\\DISPLAY2",
        new ScreenRect(2160, 0, 4080, 1080),
        false);
    var configuration = new HandoffConfiguration(
        laptop,
        HandoffEdge.Right,
        monitor);
    var destinations = EdgeDestinationLabels.FromRoutes(configuration.Routes);

    Equal(new EdgeDestinationLabel(HandoffEdge.Left, "Laptop"), destinations[0]);
    Equal(new EdgeDestinationLabel(HandoffEdge.Right, "Monitor"), destinations[1]);

    var windowsDestinations = EdgeDestinationLabels.ForWindowsRoutes(configuration.Routes);
    Equal(
        new WindowsEdgeDestinationLabel(laptop, HandoffEdge.Right, "Phone  →"),
        windowsDestinations[0]);
    Equal(
        new WindowsEdgeDestinationLabel(monitor, HandoffEdge.Left, "←  Phone"),
        windowsDestinations[1]);
}

static void LabelsAllWindowsPhoneEdges()
{
    var display = new WindowsDisplay(
        "\\\\.\\DISPLAY1",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var destinations = EdgeDestinationLabels.ForWindowsRoutes(
    [
        new HandoffRoute(display, HandoffEdge.Left, HandoffEdge.Right),
        new HandoffRoute(display, HandoffEdge.Right, HandoffEdge.Left),
        new HandoffRoute(display, HandoffEdge.Top, HandoffEdge.Bottom),
        new HandoffRoute(display, HandoffEdge.Bottom, HandoffEdge.Top),
    ]);

    Equal("←  Phone", destinations[0].Label);
    Equal("Phone  →", destinations[1].Label);
    Equal("↑  Phone", destinations[2].Label);
    Equal("Phone  ↓", destinations[3].Label);
}

static void PositionsWindowsPhoneLabels()
{
    var display = new ScreenRect(-1920, -120, 0, 960);

    Equal(
        new ScreenPoint(-1908, 400),
        WindowsEdgeDestinationPlacement.AtEdge(display, HandoffEdge.Left, 100, 40));
    Equal(
        new ScreenPoint(-112, 400),
        WindowsEdgeDestinationPlacement.AtEdge(display, HandoffEdge.Right, 100, 40));
    Equal(
        new ScreenPoint(-1010, -108),
        WindowsEdgeDestinationPlacement.AtEdge(display, HandoffEdge.Top, 100, 40));
    Equal(
        new ScreenPoint(-1010, 908),
        WindowsEdgeDestinationPlacement.AtEdge(display, HandoffEdge.Bottom, 100, 40));
}

static void BoundsWindowsLabelBrightness()
{
    Equal(20, HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(0));
    Equal(67, HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(67));
    Equal(100, HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(120));
    Equal(44, new HandoffConfiguration(
        new WindowsDisplay("display", new ScreenRect(0, 0, 100, 100), true),
        HandoffEdge.Right).EffectiveWindowsLabelBrightnessPercent);
}

static void FollowsPhoneDisplayChanges()
{
    var laptop = new WindowsDisplay("laptop", new ScreenRect(0, 0, 1920, 1080), true);
    var configuration = new HandoffConfiguration(laptop, HandoffEdge.Right);
    var machine = new DisplayBridgeStateMachine(100, 200, configuration.Routes);
    machine.Process(1, 0, new ScreenPoint(1900, 540));
    True(machine.Process(30, 0, new ScreenPoint(1930, 540)).EnteredAndroid);
    machine.Process(0, 90, default); // y = 190 in portrait

    // Rotated to landscape: Android clamps its pointer to y = 99, and so does the model.
    machine.UpdateAndroidSize(200, 100);
    Equal(-10, machine.Process(0, -10, default).Dy); // y = 89
    Equal(10, machine.Process(0, 50, default).Dy); // stops at the new bottom, y = 99
    // The wider display now lets the pointer travel further before the dead-end right edge.
    Equal(169, machine.Process(500, 0, default).Dx);
}

static void SendsClampedPhoneMovement()
{
    var laptop = new WindowsDisplay("laptop", new ScreenRect(0, 0, 1920, 1080), true);
    var configuration = new HandoffConfiguration(laptop, HandoffEdge.Right);
    var machine = new DisplayBridgeStateMachine(100, 200, configuration.Routes);
    machine.Process(1, 0, new ScreenPoint(1900, 540));
    var entry = machine.Process(30, 0, new ScreenPoint(1930, 540));
    True(entry.EnteredAndroid);
    Equal(30, entry.Dx);

    // The September review case: at the bottom edge, +30 then -30 must leave the phone
    // 30 px above the edge, not at it. Only the movement the phone can make is sent.
    var down = machine.Process(0, 150, default);
    Equal(99, down.Dy);
    var pushedIntoEdge = machine.Process(0, 30, default);
    True(!pushedIntoEdge.SendMovement);
    var back = machine.Process(0, -30, default);
    Equal(-30, back.Dy);

    // A dead-end edge sends nothing once the pointer is against it.
    Equal(69, machine.Process(200, 0, default).Dx);
    True(!machine.Process(50, 0, default).SendMovement);
}

static void KeepsSingleSidedFoldAsDeadEnd()
{
    var laptop = new WindowsDisplay(
        "laptop",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var configuration = new HandoffConfiguration(laptop, HandoffEdge.Right);
    var machine = new DisplayBridgeStateMachine(100, 200, configuration.Routes);

    machine.Process(1, 0, new ScreenPoint(1900, 540));
    True(machine.Process(30, 0, new ScreenPoint(1930, 540)).EnteredAndroid);
    var farEdge = machine.Process(200, 0, default);
    True(!farEdge.ExitedAndroid);
    True(machine.Process(-200, 0, default).ExitedAndroid);
}

static void DetectsBridgeNeighbor()
{
    var laptop = new WindowsDisplay(
        "laptop",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var external = new WindowsDisplay(
        "external",
        new ScreenRect(1920, 0, 4480, 1440),
        false);
    var unrelated = new WindowsDisplay(
        "above",
        new ScreenRect(0, -1200, 1920, 0),
        false);
    var displays = new[] { laptop, external, unrelated };

    Equal(
        external,
        HandoffConfigurationStore.FindBridgeNeighbor(displays, laptop, HandoffEdge.Right));
    Equal(
        laptop,
        HandoffConfigurationStore.FindBridgeNeighbor(displays, external, HandoffEdge.Left));
    Equal(
        unrelated,
        HandoffConfigurationStore.FindBridgeNeighbor(displays, laptop, HandoffEdge.Top));
}

static void SupportsLeftPlacement()
{
    var machine = new EdgeHandoffStateMachine(100, 200, HandoffEdge.Left);
    var display = new ScreenRect(-1920, 0, 0, 1080);
    var entered = machine.Process(-2, 1, new ScreenPoint(-1920, 270), display);

    True(entered.EnteredAndroid);
    Equal(HandoffEdge.Right, machine.AndroidEntryEdge);
    Near(270.0 / 1079.0, entered.NormalizedPosition, 0.000001);

    var reachesEdge = machine.Process(2, 0, default, default);
    True(!reachesEdge.ExitedAndroid);
    var exits = machine.Process(1, 0, default, default);
    True(exits.ExitedAndroid);
}

static void KeepsRightExternalMonitorFreeWithFoldLeft()
{
    var laptop = new WindowsDisplay(
        "laptop",
        new ScreenRect(0, 0, 1920, 1080),
        true);
    var external = new WindowsDisplay(
        "external",
        new ScreenRect(1920, 0, 3840, 1080),
        false);
    var displays = new[] { laptop, external };

    Equal(null, HandoffConfigurationStore.FindBridgeNeighbor(displays, laptop, HandoffEdge.Left));

    var configuration = new HandoffConfiguration(laptop, HandoffEdge.Left);
    var machine = new DisplayBridgeStateMachine(1848, 2448, configuration.Routes);
    True(!machine.Process(50, 0, new ScreenPoint(3000, 540)).EnteredAndroid);
    True(!machine.Process(100, 0, new ScreenPoint(3839, 540)).EnteredAndroid);
    Equal(ControlMode.Windows, machine.Mode);
}

static void SupportsTopPlacement()
{
    var machine = new EdgeHandoffStateMachine(100, 200, HandoffEdge.Top);
    var display = new ScreenRect(100, -1080, 2020, 0);
    var entered = machine.Process(2, -3, new ScreenPoint(1060, -1080), display);

    True(entered.EnteredAndroid);
    Equal(HandoffEdge.Bottom, machine.AndroidEntryEdge);
    Near(960.0 / 1919.0, entered.NormalizedPosition, 0.000001);

    True(!machine.Process(0, 3, default, default).ExitedAndroid);
    True(machine.Process(0, 1, default, default).ExitedAndroid);
}

static void SupportsBottomPlacement()
{
    var machine = new EdgeHandoffStateMachine(100, 200, HandoffEdge.Bottom);
    var display = new ScreenRect(0, 0, 1920, 1080);
    var entered = machine.Process(-1, 3, new ScreenPoint(480, 1079), display);

    True(entered.EnteredAndroid);
    Equal(HandoffEdge.Top, machine.AndroidEntryEdge);
    Near(480.0 / 1919.0, entered.NormalizedPosition, 0.000001);

    True(!machine.Process(0, -3, default, default).ExitedAndroid);
    True(machine.Process(0, -1, default, default).ExitedAndroid);
}

static void SelectsConfiguredDisplay()
{
    var displays = new[]
    {
        new WindowsDisplay("\\\\.\\DISPLAY1", new ScreenRect(0, 0, 1920, 1080), true),
        new WindowsDisplay("\\\\.\\DISPLAY2", new ScreenRect(1920, 0, 3840, 1080), false),
    };

    Equal(displays[1], HandoffConfigurationStore.SelectDisplay(displays, "2"));
    Equal(displays[0], HandoffConfigurationStore.SelectDisplay(displays, "\\\\.\\display1"));
    Equal(displays[1], HandoffConfigurationStore.DefaultDisplay(displays));
}

static void ParsesHandoffEdges()
{
    True(HandoffEdgeExtensions.TryParse("left", out var left));
    Equal(HandoffEdge.Left, left);
    True(HandoffEdgeExtensions.TryParse("R", out var right));
    Equal(HandoffEdge.Right, right);
    True(HandoffEdgeExtensions.TryParse("up", out var top));
    Equal(HandoffEdge.Top, top);
    True(HandoffEdgeExtensions.TryParse("bottom", out var bottom));
    Equal(HandoffEdge.Bottom, bottom);
    True(!HandoffEdgeExtensions.TryParse("diagonal", out _));
}

static void ReturnsOnFastEdgeCrossing()
{
    var machine = new EdgeHandoffStateMachine(100, 200);
    machine.Process(4, 0, new ScreenPoint(1919, 500), new ScreenRect(0, 0, 1920, 1080));

    var decision = machine.Process(-20, 0, default, default);

    Equal(ControlMode.Windows, machine.Mode);
    True(decision.ExitedAndroid);
}

static void TranslatesMouseButtons()
{
    Equal(
        new SuppressedMouseInput("mouse_down", "left", 0),
        RawMouseInputHost.TranslateSuppressedInput(0x0201, 0));
    Equal(
        new SuppressedMouseInput("mouse_up", "right", 0),
        RawMouseInputHost.TranslateSuppressedInput(0x0205, 0));
}

static void TranslatesThumbButtons()
{
    const uint xButton1 = 1u << 16;
    const uint xButton2 = 2u << 16;
    const uint unknownXButton = 3u << 16;

    Equal(
        new SuppressedMouseInput("mouse_down", "thumb_back", 0),
        RawMouseInputHost.TranslateSuppressedInput(0x020B, xButton1));
    Equal(
        new SuppressedMouseInput("mouse_up", "thumb_back", 0),
        RawMouseInputHost.TranslateSuppressedInput(0x020C, xButton1));
    Equal(
        new SuppressedMouseInput("mouse_down", "thumb_forward", 0),
        RawMouseInputHost.TranslateSuppressedInput(0x020B, xButton2));
    Equal(
        new SuppressedMouseInput("mouse_up", "thumb_forward", 0),
        RawMouseInputHost.TranslateSuppressedInput(0x020C, xButton2));
    Equal(
        new SuppressedMouseInput("mouse_down", null, 0),
        RawMouseInputHost.TranslateSuppressedInput(0x020B, unknownXButton));
}

static void TranslatesRawThumbButtons()
{
    Equal(
        RawThumbButtonFlags.BackDown | RawThumbButtonFlags.ForwardUp,
        RawMouseInputHost.TranslateRawThumbButtons(0x0040u | 0x0200u));
    Equal(
        RawThumbButtonFlags.BackUp | RawThumbButtonFlags.ForwardDown,
        RawMouseInputHost.TranslateRawThumbButtons(0x0080u | 0x0100u));
    Equal(RawThumbButtonFlags.None, RawMouseInputHost.TranslateRawThumbButtons(0x0400u));
}

static void PreservesSignedWheelDelta()
{
    var negativeWheelData = unchecked((uint)(ushort)(short)-120) << 16;
    var translated = RawMouseInputHost.TranslateSuppressedInput(0x020A, negativeWheelData);

    Equal(-120, translated.WheelDelta);
}

static void ScalesAndroidWheelSpeed()
{
    Equal(-72, WindowsEdgeHandoffSession.ScaleWheelDelta(-120, 60));
    Equal(48, WindowsEdgeHandoffSession.ScaleWheelDelta(120, 40));
    Equal(120, WindowsEdgeHandoffSession.ScaleWheelDelta(120, 100));
    Equal(48, WindowsEdgeHandoffSession.ScaleWheelDelta(120, 1));
    Equal(-120, WindowsEdgeHandoffSession.ScaleWheelDelta(-120, 999));
    Equal(0, WindowsEdgeHandoffSession.ScaleWheelDelta(0, 60));
}

static void ScalesFoldPointerSpeed()
{
    Equal(100, HandoffConfiguration.NormalizePointerSpeedPercent(1));
    Equal(150, HandoffConfiguration.NormalizePointerSpeedPercent(150));
    Equal(200, HandoffConfiguration.NormalizePointerSpeedPercent(999));

    var scaler = new PointerDeltaScaler();
    Equal((1, -1), scaler.Scale(1, -1, 150));
    Equal((2, -2), scaler.Scale(1, -1, 150));
    Equal((3, -3), scaler.Scale(3, -3, 100));
    scaler.Reset();
    Equal((4, -6), scaler.Scale(2, -3, 200));
}

static void UpdatesLiveInputSpeeds()
{
    var settings = new LiveInputSettings(pointerSpeedPercent: 100, scrollSpeedPercent: 60);
    Equal(100, settings.PointerSpeedPercent);
    Equal(60, settings.ScrollSpeedPercent);

    settings.Update(pointerSpeedPercent: 200, scrollSpeedPercent: 40);
    Equal(200, settings.PointerSpeedPercent);
    Equal(40, settings.ScrollSpeedPercent);

    settings.Update(pointerSpeedPercent: 999, scrollSpeedPercent: 1);
    Equal(200, settings.PointerSpeedPercent);
    Equal(40, settings.ScrollSpeedPercent);
}

static void MapsDedicatedMouseNavigation()
{
    long tickCount = 1_000;
    var mapper = new MouseNavigationMapper(() => tickCount);

    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "middle", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_down", "middle", 0)));
    Equal("home", mapper.Process(new SuppressedMouseInput("mouse_up", "middle", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "middle", 0)));

    Equal("back", mapper.Process(new SuppressedMouseInput("mouse_down", "thumb_back", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_down", "thumb_back", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_back", 0)));
    tickCount += 100;
    // A missing release cannot suppress the next physical press.
    Equal("back", mapper.Process(new SuppressedMouseInput("mouse_down", "thumb_back", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_back", 0)));

    mapper.Reset();
    // If every down source disappears, the orphan release still performs the action.
    Equal("back", mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_back", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_back", 0)));
    tickCount += 100;
    Equal("back", mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_back", 0)));

    mapper.Reset();
    Equal("recents", mapper.Process(new SuppressedMouseInput("mouse_down", "thumb_forward", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_down", "thumb_forward", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_forward", 0)));
    tickCount += 100;
    Equal("recents", mapper.Process(new SuppressedMouseInput("mouse_down", "thumb_forward", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "thumb_forward", 0)));
    Equal(null, mapper.Process(new SuppressedMouseInput("mouse_up", "middle", 0)));
}

static void KeepsRightClickForLongPress()
{
    var down = RawMouseInputHost.TranslateSuppressedInput(0x0204, 0);
    var up = RawMouseInputHost.TranslateSuppressedInput(0x0205, 0);
    var mapper = new MouseNavigationMapper();

    Equal(new SuppressedMouseInput("mouse_down", "right", 0), down);
    Equal(new SuppressedMouseInput("mouse_up", "right", 0), up);
    Equal(null, mapper.Process(down));
    Equal(null, mapper.Process(up));
}

static void BoundsReconnectDelay()
{
    Equal(TimeSpan.FromSeconds(2), FoldBridgeConnectionRunner.ReconnectDelayForAttempt(1));
    Equal(TimeSpan.FromSeconds(3), FoldBridgeConnectionRunner.ReconnectDelayForAttempt(2));
    Equal(TimeSpan.FromSeconds(5), FoldBridgeConnectionRunner.ReconnectDelayForAttempt(99));
}

static void ClassifiesReconnectFailures()
{
    True(FoldBridgeConnectionRunner.IsRetryableConnectionFailure(
        new IOException("USB transport disappeared")));
    True(FoldBridgeConnectionRunner.IsRetryableConnectionFailure(
        new InvalidOperationException("ADB device 'fold' was not found")));
    True(!FoldBridgeConnectionRunner.IsRetryableConnectionFailure(
        new InvalidOperationException("Build mismatch: Windows 0.10.17 cannot run with Android 0.10.16")));
    True(!FoldBridgeConnectionRunner.IsRetryableConnectionFailure(
        new InvalidOperationException("Android negotiated unsupported protocol v1")));
    True(!FoldBridgeConnectionRunner.IsRetryableConnectionFailure(
        new InvalidOperationException("Multiple authorized wireless Android devices were found")));
}

static void SelectsRequestedTransport()
{
    var usb = new AdbDevice("R5GL74T017N", "device", "model:SM_F971U1");
    var wireless = new AdbDevice(
        "adb-R5GL74T017N-example._adb-tls-connect._tcp",
        "device",
        "model:SM_F971U1");
    var devices = new[] { usb, wireless };

    Equal(usb, AdbDeviceDiscovery.Select(devices, null, FoldBridgeConnectionMode.Usb));
    Equal(
        wireless,
        AdbDeviceDiscovery.Select(devices, null, FoldBridgeConnectionMode.WirelessAdb));
    True(!AdbDeviceDiscovery.IsWirelessSerial(usb.Serial));
    True(AdbDeviceDiscovery.IsWirelessSerial(wireless.Serial));
    True(AdbDeviceDiscovery.IsWirelessSerial("192.168.1.20:37123"));
}

static void PrefersAutomaticWirelessDiscovery()
{
    var stale = new AdbDevice("10.88.66.224:33863", "offline", "model:SM_F971U1");
    var current = new AdbDevice(
        "adb-R5GL74T017N-current._adb-tls-connect._tcp",
        "device",
        "model:SM_F971U1");

    Equal(
        current,
        AdbDeviceDiscovery.TrySelectSingleAuthorizedWireless(new[] { stale, current }));
    Equal<AdbDevice?>(
        null,
        AdbDeviceDiscovery.TrySelectSingleAuthorizedWireless(new[]
        {
            current,
            new AdbDevice("192.168.1.30:42001", "device", "model:Pixel_9_Pro"),
        }));
}

static void ValidatesWirelessEndpoints()
{
    True(FoldBridgeConnectionOptions.TryNormalizeEndpoint(null, out var blank, out _));
    Equal<string?>(null, blank);
    True(FoldBridgeConnectionOptions.TryNormalizeEndpoint(
        " 192.168.1.20:37123 ",
        out var ipv4,
        out _));
    Equal("192.168.1.20:37123", ipv4);
    True(FoldBridgeConnectionOptions.TryNormalizeEndpoint(
        "[fe80::1]:37123",
        out var ipv6,
        out _));
    Equal("[fe80::1]:37123", ipv6);
    True(!FoldBridgeConnectionOptions.TryNormalizeEndpoint("192.168.1.20", out _, out _));
    True(!FoldBridgeConnectionOptions.TryNormalizeEndpoint("192.168.1.20:0", out _, out _));
    True(!FoldBridgeConnectionOptions.TryNormalizeEndpoint(
        "192.168.1.20:70000",
        out _,
        out _));
    True(!FoldBridgeConnectionOptions.TryNormalizeEndpoint(
        "192.168.1.20:37123/path",
        out _,
        out _));
}

static void MapsEditingAndNavigationKeys()
{
    Equal("backspace", KeyboardInputTranslator.CommandFor(0x08, false, false, false));
    Equal("enter", KeyboardInputTranslator.CommandFor(0x0D, false, false, false));
    Equal("newline", KeyboardInputTranslator.CommandFor(0x0D, false, false, true));
    Equal("escape", KeyboardInputTranslator.CommandFor(0x1B, false, false, false));
    Equal("arrow_left", KeyboardInputTranslator.CommandFor(0x25, false, false, false));
    Equal("delete", KeyboardInputTranslator.CommandFor(0x2E, false, false, false));
}

static void MapsControlShortcuts()
{
    Equal("select_all", KeyboardInputTranslator.CommandFor(0x41, true, false, false));
    Equal("copy", KeyboardInputTranslator.CommandFor(0x43, true, false, false));
    Equal("paste", KeyboardInputTranslator.CommandFor(0x56, true, false, false));
    Equal("cut", KeyboardInputTranslator.CommandFor(0x58, true, false, false));
    Equal(null, KeyboardInputTranslator.CommandFor(0x43, true, true, false));
}

static void LeavesPrintableKeysForUnicodeTranslation()
{
    Equal(null, KeyboardInputTranslator.CommandFor(0x41, false, false, false));
    Equal(null, KeyboardInputTranslator.CommandFor(0x31, false, false, false));
}

static void MapsAndroidNavigationShortcuts()
{
    Equal("back", KeyboardInputTranslator.AndroidActionFor(0x1B, false, false));
    Equal("app_search", KeyboardInputTranslator.AndroidActionFor(0x41, true, true));
    Equal("back", KeyboardInputTranslator.AndroidActionFor(0x42, true, true));
    Equal("home", KeyboardInputTranslator.AndroidActionFor(0x48, true, true));
    Equal("recents", KeyboardInputTranslator.AndroidActionFor(0x52, true, true));
    Equal(null, KeyboardInputTranslator.AndroidActionFor(0x48, true, false));
    Equal("thumb_back", KeyboardInputTranslator.DedicatedNavigationButtonFor(0xA6, false, false));
    Equal("thumb_forward", KeyboardInputTranslator.DedicatedNavigationButtonFor(0xA7, false, false));
    Equal(null, KeyboardInputTranslator.DedicatedNavigationButtonFor(0xA6, true, false));
}

static void SendsAppSearchOverLiveProtocol() =>
    SendsAppSearchOverLiveProtocolAsync().GetAwaiter().GetResult();

static async Task SendsAppSearchOverLiveProtocolAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var server = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        _ = await reader.ReadLineAsync(timeout.Token);
        await writer.WriteLineAsync(
            """{"type":"hello_ack","version":2,"appVersion":"0.10.25-dev","displayWidth":1848,"displayHeight":2448}""");
        using var action = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!);
        Equal("android_action", action.RootElement.GetProperty("type").GetString());
        Equal("app_search", action.RootElement.GetProperty("action").GetString());
    }, timeout.Token);

    await using var client = new FoldBridgeProtocolClient();
    await client.ConnectAsync(port, timeout.Token);
    await client.HandshakeAsync("app-search-test", timeout.Token);
    await client.SendAndroidActionAsync("app_search", timeout.Token);
    await server;
}

static async Task SendsHorizontalSwipeAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var server = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        using var reader = new StreamReader(socket.GetStream(), Encoding.UTF8, leaveOpen: true);
        foreach (var direction in new[] { -1, 1 })
        {
            using var message = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!);
            Equal("mouse_wheel", message.RootElement.GetProperty("type").GetString());
            Equal(0, message.RootElement.GetProperty("delta").GetInt32());
            Equal(direction, message.RootElement.GetProperty("horizontalSwipe").GetInt32());
        }
    }, timeout.Token);
    await using var client = new FoldBridgeProtocolClient();
    await client.ConnectAsync(((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
    await client.SendHorizontalSwipeAsync(-1, timeout.Token);
    await client.SendHorizontalSwipeAsync(1, timeout.Token);
    await server;
}

static void RecognizesEnabledFoldBridgeIme()
{
    var output = $"com.samsung.android.honeyboard/.service.HoneyBoardService\r\n{AndroidImeLease.FoldBridgeIme}\r\n";
    True(AndroidImeLease.ContainsIme(output, AndroidImeLease.FoldBridgeIme));
    True(!AndroidImeLease.ContainsIme(output, "com.example/.MissingIme"));
}

static void MapsEmergencyStopShortcut()
{
    Equal("quit", KeyboardInputTranslator.SystemCommandFor(0x51, true, true));
    Equal(null, KeyboardInputTranslator.SystemCommandFor(0x51, true, false));
    Equal(null, KeyboardInputTranslator.SystemCommandFor(0x52, true, true));
}

static void BoundsClipboardText()
{
    Equal("Fold", WindowsClipboard.NormalizeText("Fold\0ignored"));
    Equal(null, WindowsClipboard.NormalizeText(""));
    var oversized = new string('x', WindowsClipboard.MaximumTextCharacters + 100);
    Equal(WindowsClipboard.MaximumTextCharacters, WindowsClipboard.NormalizeText(oversized)?.Length);
    var splitEmoji = new string('x', WindowsClipboard.MaximumTextCharacters - 1) + "😀tail";
    Equal(WindowsClipboard.MaximumTextCharacters - 1, WindowsClipboard.NormalizeText(splitEmoji)?.Length);
}

static void RequiresClipboardOwner()
{
    True(!WindowsClipboard.WriteText("Fold", IntPtr.Zero));
}

static void TransfersClipboardText() => TransfersClipboardTextAsync().GetAwaiter().GetResult();

static void RequiresPointerReadiness() => RequiresPointerReadinessAsync().GetAwaiter().GetResult();

static void KeepsChosenPhone()
{
    Equal(true, AdbDeviceDiscovery.IsSameWirelessPhone("100.64.0.10:5555", "100.64.0.10:5555"));
    // Same phone, new Wireless debugging port.
    Equal(true, AdbDeviceDiscovery.IsSameWirelessPhone("192.168.1.20:41731", "192.168.1.20:37123"));
    // A different phone is never taken for the chosen one.
    Equal(false, AdbDeviceDiscovery.IsSameWirelessPhone("100.64.0.12:5555", "100.64.0.10:5555"));
    Equal(false, AdbDeviceDiscovery.IsSameWirelessPhone(
        "adb-R5CX10ABCDE-abc123._adb-tls-connect._tcp",
        "adb-1A2B3C-def456._adb-tls-connect._tcp"));
    Equal(false, AdbDeviceDiscovery.IsSameWirelessPhone("emulator-5556", "R5CX10ABCDE"));
}

static void NamesPhonesByModel()
{
    Equal("Pixel 11 Pro", AdbDeviceDiscovery.Label(
        new AdbDevice("100.64.0.10:5555", "device", "product:grizzly model:Pixel_11_Pro device:grizzly")));
    Equal("R5CX10ABCDE", AdbDeviceDiscovery.Label(new AdbDevice("R5CX10ABCDE", "unauthorized", "transport_id:3")));
}

static void StartsPhoneOncePerStreak()
{
    var policy = new PhoneAutoStartPolicy();
    Equal(true, policy.PhoneNotListening());
    Equal(false, policy.PhoneNotListening());
    policy.PhoneMissing();
    Equal(true, policy.PhoneNotListening());
}

static void LeavesPhoneOffAfterUserStopsIt()
{
    var policy = new PhoneAutoStartPolicy();
    Equal(true, policy.PhoneNotListening());
    policy.PhoneConnected();
    Equal(false, policy.PhoneNotListening());
    Equal(true, policy.LeftOffOnPhone);
    Equal(false, policy.PhoneNotListening());
    policy.PhoneConnected();
    Equal(false, policy.PhoneNotListening());
    policy.PhoneMissing();
    Equal(false, policy.LeftOffOnPhone);
    Equal(true, policy.PhoneNotListening());
}

static void BuildsPhoneStartCommand()
{
    Equal(
        "-s|100.64.0.10:5555|shell|am|start-foreground-service|-n|" +
        "com.rohitvarma.foldbridge.control/com.rohitvarma.foldbridge.transport.FoldBridgeService|" +
        "-a|com.rohitvarma.foldbridge.action.START|--es|source|desktop",
        string.Join("|", PhoneAutoStart.StartArguments("100.64.0.10:5555")));
    Equal(true, PhoneAutoStart.Succeeded(0, "Starting service: Intent { act=com.rohitvarma.foldbridge.action.START }"));
    Equal(false, PhoneAutoStart.Succeeded(0, "Error: Requires permission not exported from uid 10234"));
    Equal(false, PhoneAutoStart.Succeeded(255, ""));
}

static void ShowsPhoneHintsOnlyWhileConnected()
{
    Equal(true, EdgeDestinationLabels.ShowsPhoneHints(FoldBridgeConnectionState.Active));
    foreach (var state in new[]
    {
        FoldBridgeConnectionState.Stopped,
        FoldBridgeConnectionState.Connecting,
        FoldBridgeConnectionState.Reconnecting,
        FoldBridgeConnectionState.Error,
    })
    {
        Equal(false, EdgeDestinationLabels.ShowsPhoneHints(state));
    }
}

static void SendsEdgeDestinationLabels() =>
    SendsEdgeDestinationLabelsAsync().GetAwaiter().GetResult();

static void RejectsMismatchedAndroidBuild() =>
    RejectsMismatchedAndroidBuildAsync().GetAwaiter().GetResult();

static async Task RejectsMismatchedAndroidBuildAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var server = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        _ = await reader.ReadLineAsync(timeout.Token);
        await writer.WriteLineAsync(
            """{"type":"hello_ack","version":2,"appVersion":"0.10.5","displayWidth":1848,"displayHeight":2448}""");
    }, timeout.Token);

    await using var client = new FoldBridgeProtocolClient();
    await client.ConnectAsync(port, timeout.Token);
    var rejected = false;
    try
    {
        await client.HandshakeAsync("mismatch-test", timeout.Token);
    }
    catch (InvalidOperationException error)
    {
        rejected = error.Message.Contains("Build mismatch", StringComparison.Ordinal);
    }
    True(rejected);
    await server;
}

static async Task RequiresPointerReadinessAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var server = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        _ = await reader.ReadLineAsync(timeout.Token);
        await writer.WriteLineAsync(
            """{"type":"hello_ack","version":2,"appVersion":"0.10.25-dev","displayWidth":1848,"displayHeight":2448}""");
        using var enter = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!);
        Equal("control_enter", enter.RootElement.GetProperty("type").GetString());
        await writer.WriteLineAsync(
            """{"type":"control_enter_ack","ready":false,"diagnostic":"source=router;finish=no_pointer_service"}""");
    }, timeout.Token);

    await using var client = new FoldBridgeProtocolClient();
    await client.ConnectAsync(port, timeout.Token);
    await client.HandshakeAsync("pointer-readiness-test", timeout.Token);
    var readiness = await client.SendControlEnterAsync(HandoffEdge.Left, 0.5, timeout.Token);
    True(!readiness.Ready);
    Equal("source=router;finish=no_pointer_service", readiness.Diagnostic);
    await server;
}

static async Task SendsEdgeDestinationLabelsAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var server = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        _ = await reader.ReadLineAsync(timeout.Token);
        await writer.WriteLineAsync(
            """{"type":"hello_ack","version":2,"appVersion":"0.10.25-dev","displayWidth":1848,"displayHeight":2448}""");
        using var enter = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!);
        Equal("control_enter", enter.RootElement.GetProperty("type").GetString());
        var destinations = enter.RootElement.GetProperty("destinations");
        Equal(2, destinations.GetArrayLength());
        Equal("left", destinations[0].GetProperty("edge").GetString());
        Equal("Laptop", destinations[0].GetProperty("label").GetString());
        Equal("right", destinations[1].GetProperty("edge").GetString());
        Equal("Monitor", destinations[1].GetProperty("label").GetString());
        await writer.WriteLineAsync(
            """{"type":"control_enter_ack","ready":true,"diagnostic":"source=test;finish=attached"}""");
    }, timeout.Token);

    await using var client = new FoldBridgeProtocolClient();
    await client.ConnectAsync(port, timeout.Token);
    await client.HandshakeAsync("edge-destination-test", timeout.Token);
    var readiness = await client.SendControlEnterAsync(
        HandoffEdge.Left,
        0.5,
        [
            new EdgeDestinationLabel(HandoffEdge.Left, "Laptop"),
            new EdgeDestinationLabel(HandoffEdge.Right, "Monitor"),
        ],
        timeout.Token);
    True(readiness.Ready);
    await server;
}

static void BlocksInputUntilReadiness()
{
    var health = new AndroidControlHealthState();

    var generation = health.BeginEntry();

    True(health.IsCaptured);
    True(!health.IsEntryConfirmed);
    True(!health.CanProcessInput);
    True(health.ConfirmEntry(generation));
    True(health.IsEntryConfirmed);
    True(health.CanProcessInput);
}

static void RecoversTransientInputHealth()
{
    var health = new AndroidControlHealthState();
    var generation = health.BeginEntry();
    True(health.ConfirmEntry(generation));

    health.ReportInputUnavailable(generation);
    True(health.IsCaptured);
    True(health.IsEntryConfirmed);
    True(!health.CanProcessInput);

    health.ReportInputAvailable(generation);
    True(health.CanProcessInput);
}

static void IgnoresStaleReadiness()
{
    var health = new AndroidControlHealthState();
    var staleGeneration = health.BeginEntry();
    health.EndControl();
    var currentGeneration = health.BeginEntry();

    True(!health.ConfirmEntry(staleGeneration));
    True(!health.CanProcessInput);
    True(health.ConfirmEntry(currentGeneration));
    True(health.CanProcessInput);
}

static async Task TransfersClipboardTextAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var server = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        using (var hello = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!))
        {
            Equal("hello", hello.RootElement.GetProperty("type").GetString());
            Equal(2, hello.RootElement.GetProperty("version").GetInt32());
            Equal("0.10.25-dev", hello.RootElement.GetProperty("appVersion").GetString());
        }
        await writer.WriteLineAsync(
            """{"type":"hello_ack","version":2,"appVersion":"0.10.25-dev","displayWidth":1848,"displayHeight":2448}""");

        using (var enter = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!))
        {
            Equal("control_enter", enter.RootElement.GetProperty("type").GetString());
            Equal("bottom", enter.RootElement.GetProperty("edge").GetString());
            Near(
                0.625,
                enter.RootElement.GetProperty("normalizedPosition").GetDouble(),
                0.000001);
        }
        await writer.WriteLineAsync(
            """{"type":"control_enter_ack","ready":true,"diagnostic":"source=test;finish=attached"}""");

        using (var paste = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!))
        {
            Equal("clipboard_paste", paste.RootElement.GetProperty("type").GetString());
            Equal("Windows text", paste.RootElement.GetProperty("text").GetString());
            await writer.WriteLineAsync(
                JsonSerializer.Serialize(new
                {
                    type = "clipboard_paste_ack",
                    requestId = paste.RootElement.GetProperty("requestId").GetString(),
                    accepted = true,
                    diagnostic = "source=test;finish=commit_accepted;inputLength=12",
                }));
        }

        using (var copy = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!))
        {
            Equal("clipboard_read", copy.RootElement.GetProperty("type").GetString());
            var requestId = copy.RootElement.GetProperty("requestId").GetString();
            await writer.WriteLineAsync(
                JsonSerializer.Serialize(new
                {
                    type = "clipboard_text",
                    requestId,
                    text = "Fold selection",
                    diagnostic = "source=test;finish=success;resultLength=14",
                }));
        }

        using var poll = JsonDocument.Parse((await reader.ReadLineAsync(timeout.Token))!);
        Equal("clipboard_poll", poll.RootElement.GetProperty("type").GetString());
        Equal(0L, poll.RootElement.GetProperty("afterSequence").GetInt64());
        await writer.WriteLineAsync(
            JsonSerializer.Serialize(new
            {
                type = "clipboard_sync",
                requestId = poll.RootElement.GetProperty("requestId").GetString(),
                active = true,
                sequence = 1,
                text = "Toolbar copy",
                diagnostic = "source=test;finish=stable;resultLength=12",
            }));
    }, timeout.Token);

    await using var client = new FoldBridgeProtocolClient();
    await client.ConnectAsync(port, timeout.Token);
    await client.HandshakeAsync("clipboard-test", timeout.Token);
    await client.SendControlEnterAsync(HandoffEdge.Bottom, 0.625, timeout.Token);
    var pasteResult = await client.SendClipboardPasteAsync("Windows text", timeout.Token);
    True(pasteResult.Accepted);
    Equal("source=test;finish=commit_accepted;inputLength=12", pasteResult.Diagnostic);
    var copyResult = await client.RequestClipboardTextAsync(cut: false, timeout.Token);
    Equal("Fold selection", copyResult.Text);
    Equal("source=test;finish=success;resultLength=14", copyResult.Diagnostic);
    var syncResult = await client.PollClipboardAsync(0, timeout.Token);
    True(syncResult.Active);
    Equal(1L, syncResult.Sequence);
    Equal("Toolbar copy", syncResult.Text);
    await server;
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected {expected}, received {actual}");
    }
}

static void True(bool condition)
{
    if (!condition) throw new InvalidOperationException("Expected condition to be true");
}

static void Near(double expected, double actual, double tolerance)
{
    if (Math.Abs(expected - actual) > tolerance)
    {
        throw new InvalidOperationException($"Expected {expected}, received {actual}");
    }
}

static WindowsDisplay LayoutLaptop() => new("\\\\.\\DISPLAY1", new ScreenRect(0, 0, 1920, 1080), true);
static WindowsDisplay LayoutMonitor() => new("\\\\.\\DISPLAY2", new ScreenRect(1920, 0, 3840, 1080), false);

static void FitsDeskLayoutInsideCanvas()
{
    var geometry = new DeskLayoutGeometry([LayoutLaptop(), LayoutMonitor()], 720, 340);
    var laptop = geometry.DisplayRect(LayoutLaptop());
    var monitor = geometry.DisplayRect(LayoutMonitor());
    Near(laptop.Right, monitor.Left, 0.001);
    Near(1920.0 / 1080.0, laptop.Width / laptop.Height, 0.001);
    foreach (var display in new[] { LayoutLaptop(), LayoutMonitor() })
    {
        foreach (var edge in Enum.GetValues<HandoffEdge>())
        {
            var phone = geometry.PhoneRect(new DeskPlacement(display.DeviceName, edge))!.Value;
            True(phone.Left >= 0 && phone.Top >= 0 && phone.Right <= 720 && phone.Bottom <= 340);
        }
    }
}

static void PlacesPhoneBesideEachEdge()
{
    var geometry = new DeskLayoutGeometry([LayoutLaptop()], 720, 340, 2410.0 / 1080.0);
    var host = geometry.DisplayRect(LayoutLaptop());
    var right = geometry.PhoneRect(new DeskPlacement(LayoutLaptop().DeviceName, HandoffEdge.Right))!.Value;
    Near(host.Right + DeskLayoutGeometry.Gap, right.Left, 0.001);
    Near(host.CenterY, right.CenterY, 0.001);
    var top = geometry.PhoneRect(new DeskPlacement(LayoutLaptop().DeviceName, HandoffEdge.Top))!.Value;
    Near(host.Top - DeskLayoutGeometry.Gap, top.Bottom, 0.001);
    // Above or below a display the phone lies sideways.
    True(top.Width > top.Height && right.Height > right.Width);
}

static void StraddlesBridgeSeam()
{
    var geometry = new DeskLayoutGeometry([LayoutLaptop(), LayoutMonitor()], 720, 340);
    var seam = geometry.DisplayRect(LayoutLaptop()).Right;
    var bridge = geometry.PhoneRect(new DeskPlacement(LayoutLaptop().DeviceName, HandoffEdge.Right))!.Value;
    Near(seam, bridge.CenterX, 0.001);
}

static void SnapsDraggedPhone()
{
    var geometry = new DeskLayoutGeometry([LayoutLaptop()], 720, 340);
    var host = geometry.DisplayRect(LayoutLaptop());
    Equal(HandoffEdge.Left, geometry.NearestPlacement(host.Left - 30, host.CenterY + 20)!.Value.Edge);
    Equal(HandoffEdge.Bottom, geometry.NearestPlacement(host.CenterX + 10, host.Bottom + 40)!.Value.Edge);
    Equal(HandoffEdge.Right, geometry.NearestPlacement(host.Right + 5, host.Top + 10)!.Value.Edge);
}
