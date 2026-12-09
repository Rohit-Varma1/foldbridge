namespace FoldBridge.Windows;

internal readonly record struct DisplayBridgeDecision(
    HandoffRoute? EnteredRoute,
    HandoffRoute? ExitedRoute,
    bool SendMovement,
    int Dx,
    int Dy,
    double NormalizedPosition)
{
    public bool EnteredAndroid => EnteredRoute is not null;
    public bool ExitedAndroid => ExitedRoute is not null;
}

internal sealed class DisplayBridgeStateMachine
{
    private int _androidWidth;
    private int _androidHeight;
    private readonly IReadOnlyList<HandoffRoute> _routes;
    private long _androidX;
    private long _androidY;
    private ScreenPoint? _lastWindowsCursor;
    private HandoffRoute? _entryRoute;

    public DisplayBridgeStateMachine(
        int androidWidth,
        int androidHeight,
        IReadOnlyList<HandoffRoute> routes)
    {
        if (routes.Count == 0)
        {
            throw new ArgumentException("At least one Fold handoff route is required", nameof(routes));
        }
        _androidWidth = Math.Max(1, androidWidth);
        _androidHeight = Math.Max(1, androidHeight);
        _routes = routes.ToArray();
    }

    public ControlMode Mode { get; private set; } = ControlMode.Windows;

    public DisplayBridgeDecision Process(
        int dx,
        int dy,
        ScreenPoint windowsCursor)
    {
        if (Mode == ControlMode.Windows)
        {
            var previousCursor = _lastWindowsCursor;
            _lastWindowsCursor = windowsCursor;
            var route = _routes.FirstOrDefault(
                candidate => IsEntering(candidate, dx, dy, windowsCursor, previousCursor));
            if (route is null) return default;

            var normalizedPosition = NormalizedWindowsPosition(route, windowsCursor);
            InitializeAndroidPosition(route.AndroidEdge, normalizedPosition);
            _entryRoute = route;
            Mode = ControlMode.Android;
            var (enteredDx, enteredDy) = ApplyAndroidMovement(dx, dy);
            return new DisplayBridgeDecision(
                EnteredRoute: route,
                ExitedRoute: null,
                SendMovement: enteredDx != 0 || enteredDy != 0,
                Dx: enteredDx,
                Dy: enteredDy,
                NormalizedPosition: normalizedPosition);
        }

        var exitRoute = _routes.FirstOrDefault(
            route => WouldCrossAndroidEdge(route.AndroidEdge, dx, dy));
        if (exitRoute is not null)
        {
            return ExitThrough(exitRoute);
        }

        var (movedDx, movedDy) = ApplyAndroidMovement(dx, dy);
        return new DisplayBridgeDecision(
            EnteredRoute: null,
            ExitedRoute: null,
            SendMovement: movedDx != 0 || movedDy != 0,
            Dx: movedDx,
            Dy: movedDy,
            NormalizedPosition: 0);
    }

    /// <summary>
    /// The phone rotated, folded or unfolded. Android clamps its pointer into the new display,
    /// so the model does the same and both keep agreeing on where the real edges are.
    /// </summary>
    public void UpdateAndroidSize(int androidWidth, int androidHeight)
    {
        _androidWidth = Math.Max(1, androidWidth);
        _androidHeight = Math.Max(1, androidHeight);
        _androidX = Math.Clamp(_androidX, 0, _androidWidth - 1L);
        _androidY = Math.Clamp(_androidY, 0, _androidHeight - 1L);
    }

    public bool ForceWindowsMode()
    {
        if (Mode == ControlMode.Windows) return false;
        Mode = ControlMode.Windows;
        _entryRoute = null;
        return true;
    }

    public DisplayBridgeDecision TryCancelPendingEntry(int dx, int dy)
    {
        if (
            Mode != ControlMode.Android ||
            _entryRoute is not { } entryRoute ||
            !WouldCrossAndroidEdge(entryRoute.AndroidEdge, dx, dy)
        ) return default;

        return ExitThrough(entryRoute);
    }

    public DisplayBridgeDecision TryExitWhileInputUnavailable(int dx, int dy)
    {
        if (Mode != ControlMode.Android) return default;
        var exitRoute = _routes.FirstOrDefault(
            route => WouldCrossAndroidEdge(route.AndroidEdge, dx, dy));
        return exitRoute is null ? default : ExitThrough(exitRoute);
    }

    public void SetWindowsCursorPosition(ScreenPoint cursor) =>
        _lastWindowsCursor = cursor;

    internal static ScreenPoint PointAtEdge(
        ScreenRect display,
        HandoffEdge edge,
        double normalizedPosition,
        int inset = 0)
    {
        var x = display.Left + (int)Math.Round(
            Math.Clamp(normalizedPosition, 0.0, 1.0) * (display.Width - 1L));
        var y = display.Top + (int)Math.Round(
            Math.Clamp(normalizedPosition, 0.0, 1.0) * (display.Height - 1L));
        return edge switch
        {
            HandoffEdge.Left => new ScreenPoint(
                Math.Min(display.Right - 1, display.Left + inset),
                Math.Clamp(y, display.Top, display.Bottom - 1)),
            HandoffEdge.Right => new ScreenPoint(
                Math.Max(display.Left, display.Right - 1 - inset),
                Math.Clamp(y, display.Top, display.Bottom - 1)),
            HandoffEdge.Top => new ScreenPoint(
                Math.Clamp(x, display.Left, display.Right - 1),
                Math.Min(display.Bottom - 1, display.Top + inset)),
            HandoffEdge.Bottom => new ScreenPoint(
                Math.Clamp(x, display.Left, display.Right - 1),
                Math.Max(display.Top, display.Bottom - 1 - inset)),
            _ => throw new ArgumentOutOfRangeException(nameof(edge)),
        };
    }

    private static bool IsEntering(
        HandoffRoute route,
        int dx,
        int dy,
        ScreenPoint cursor,
        ScreenPoint? previousCursor)
    {
        var startedOnDisplay = previousCursor is { } previous
            ? route.Display.Bounds.Contains(previous)
            : route.Display.Bounds.Contains(cursor);
        if (!startedOnDisplay) return false;

        return route.WindowsEdge switch
        {
            HandoffEdge.Left =>
                cursor.X <= route.Display.Bounds.Left && route.Display.Bounds.ContainsY(cursor.Y) && dx < 0,
            HandoffEdge.Right =>
                cursor.X >= route.Display.Bounds.Right - 1 && route.Display.Bounds.ContainsY(cursor.Y) && dx > 0,
            HandoffEdge.Top =>
                cursor.Y <= route.Display.Bounds.Top && route.Display.Bounds.ContainsX(cursor.X) && dy < 0,
            HandoffEdge.Bottom =>
                cursor.Y >= route.Display.Bounds.Bottom - 1 && route.Display.Bounds.ContainsX(cursor.X) && dy > 0,
            _ => false,
        };
    }

    private static double NormalizedWindowsPosition(
        HandoffRoute route,
        ScreenPoint cursor) => route.WindowsEdge is HandoffEdge.Left or HandoffEdge.Right
        ? Math.Clamp(
            (cursor.Y - route.Display.Bounds.Top) /
                (double)Math.Max(1, route.Display.Bounds.Height - 1),
            0.0,
            1.0)
        : Math.Clamp(
            (cursor.X - route.Display.Bounds.Left) /
                (double)Math.Max(1, route.Display.Bounds.Width - 1),
            0.0,
            1.0);

    private double NormalizedAndroidPosition(HandoffEdge edge) =>
        edge is HandoffEdge.Left or HandoffEdge.Right
            ? _androidY / (double)Math.Max(1, _androidHeight - 1)
            : _androidX / (double)Math.Max(1, _androidWidth - 1);

    private void InitializeAndroidPosition(HandoffEdge edge, double normalizedPosition)
    {
        switch (edge)
        {
            case HandoffEdge.Left:
                _androidX = 0;
                _androidY = Scale(normalizedPosition, _androidHeight);
                break;
            case HandoffEdge.Right:
                _androidX = _androidWidth - 1L;
                _androidY = Scale(normalizedPosition, _androidHeight);
                break;
            case HandoffEdge.Top:
                _androidX = Scale(normalizedPosition, _androidWidth);
                _androidY = 0;
                break;
            case HandoffEdge.Bottom:
                _androidX = Scale(normalizedPosition, _androidWidth);
                _androidY = _androidHeight - 1L;
                break;
        }
    }

    private bool WouldCrossAndroidEdge(HandoffEdge edge, int dx, int dy) => edge switch
    {
        HandoffEdge.Left => dx < 0 && _androidX + dx < 0,
        HandoffEdge.Right => dx > 0 && _androidX + dx >= _androidWidth,
        HandoffEdge.Top => dy < 0 && _androidY + dy < 0,
        HandoffEdge.Bottom => dy > 0 && _androidY + dy >= _androidHeight,
        _ => false,
    };

    /// <summary>
    /// Moves the phone pointer model and returns the displacement that actually happened.
    /// Sending this clamped displacement keeps the phone's own sum of deltas equal to this
    /// model, even when queued moves are merged: summing raw deltas and clamping once on the
    /// phone let the two positions drift apart at an edge.
    /// </summary>
    private (int Dx, int Dy) ApplyAndroidMovement(int dx, int dy)
    {
        var previousX = _androidX;
        var previousY = _androidY;
        _androidX = Math.Clamp(_androidX + dx, 0, _androidWidth - 1L);
        _androidY = Math.Clamp(_androidY + dy, 0, _androidHeight - 1L);
        return ((int)(_androidX - previousX), (int)(_androidY - previousY));
    }

    private static int Scale(double normalizedPosition, int size) =>
        (int)Math.Round(Math.Clamp(normalizedPosition, 0.0, 1.0) * (size - 1L));

    private DisplayBridgeDecision ExitThrough(HandoffRoute route)
    {
        var normalizedPosition = NormalizedAndroidPosition(route.AndroidEdge);
        Mode = ControlMode.Windows;
        _entryRoute = null;
        return new DisplayBridgeDecision(
            EnteredRoute: null,
            ExitedRoute: route,
            SendMovement: false,
            Dx: 0,
            Dy: 0,
            NormalizedPosition: normalizedPosition);
    }
}
