namespace FoldBridge.Windows;

internal enum ControlMode
{
    Windows,
    Android,
}

internal enum HandoffEdge
{
    Left,
    Right,
    Top,
    Bottom,
}

internal static class HandoffEdgeExtensions
{
    public static string ToWireName(this HandoffEdge edge) => edge switch
    {
        HandoffEdge.Left => "left",
        HandoffEdge.Right => "right",
        HandoffEdge.Top => "top",
        HandoffEdge.Bottom => "bottom",
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    public static HandoffEdge Opposite(this HandoffEdge edge) => edge switch
    {
        HandoffEdge.Left => HandoffEdge.Right,
        HandoffEdge.Right => HandoffEdge.Left,
        HandoffEdge.Top => HandoffEdge.Bottom,
        HandoffEdge.Bottom => HandoffEdge.Top,
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    public static bool TryParse(string? value, out HandoffEdge edge)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "left":
            case "l":
                edge = HandoffEdge.Left;
                return true;
            case "right":
            case "r":
                edge = HandoffEdge.Right;
                return true;
            case "top":
            case "t":
            case "up":
                edge = HandoffEdge.Top;
                return true;
            case "bottom":
            case "b":
            case "down":
                edge = HandoffEdge.Bottom;
                return true;
            default:
                edge = default;
                return false;
        }
    }
}

internal readonly record struct ScreenPoint(int X, int Y);

internal readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(1, Right - Left);
    public int Height => Math.Max(1, Bottom - Top);

    public bool ContainsX(int x) => x >= Left && x < Right;
    public bool ContainsY(int y) => y >= Top && y < Bottom;
    public bool Contains(ScreenPoint point) => ContainsX(point.X) && ContainsY(point.Y);
}

internal readonly record struct HandoffDecision(
    bool EnteredAndroid,
    bool ExitedAndroid,
    bool SendMovement,
    int Dx,
    int Dy,
    double NormalizedPosition);

internal sealed class EdgeHandoffStateMachine
{
    private readonly int _androidWidth;
    private readonly int _androidHeight;
    private readonly HandoffEdge _windowsEdge;
    private long _androidX;
    private long _androidY;

    public EdgeHandoffStateMachine(
        int androidWidth,
        int androidHeight,
        HandoffEdge windowsEdge = HandoffEdge.Right)
    {
        _androidWidth = Math.Max(1, androidWidth);
        _androidHeight = Math.Max(1, androidHeight);
        _windowsEdge = windowsEdge;
    }

    public ControlMode Mode { get; private set; } = ControlMode.Windows;
    public HandoffEdge WindowsEdge => _windowsEdge;
    public HandoffEdge AndroidEntryEdge => _windowsEdge.Opposite();

    public HandoffDecision Process(
        int dx,
        int dy,
        ScreenPoint windowsCursor,
        ScreenRect targetDisplay)
    {
        if (Mode == ControlMode.Windows)
        {
            if (!IsEntering(dx, dy, windowsCursor, targetDisplay))
            {
                return default;
            }

            var normalizedPosition = NormalizedPosition(windowsCursor, targetDisplay);
            InitializeAndroidPosition(AndroidEntryEdge, normalizedPosition);
            Mode = ControlMode.Android;

            ApplyAndroidMovement(dx, dy);
            return new HandoffDecision(
                EnteredAndroid: true,
                ExitedAndroid: false,
                SendMovement: dx != 0 || dy != 0,
                Dx: dx,
                Dy: dy,
                NormalizedPosition: normalizedPosition);
        }

        if (WouldCrossAndroidEntryEdge(dx, dy))
        {
            Mode = ControlMode.Windows;
            return new HandoffDecision(
                EnteredAndroid: false,
                ExitedAndroid: true,
                SendMovement: false,
                Dx: 0,
                Dy: 0,
                NormalizedPosition: 0);
        }

        ApplyAndroidMovement(dx, dy);
        return new HandoffDecision(
            EnteredAndroid: false,
            ExitedAndroid: false,
            SendMovement: dx != 0 || dy != 0,
            Dx: dx,
            Dy: dy,
            NormalizedPosition: 0);
    }

    public bool ForceWindowsMode()
    {
        if (Mode == ControlMode.Windows) return false;
        Mode = ControlMode.Windows;
        return true;
    }

    internal static ScreenPoint EdgePoint(
        ScreenRect display,
        HandoffEdge edge,
        ScreenPoint cursor) => edge switch
    {
        HandoffEdge.Left => new ScreenPoint(display.Left, ClampY(display, cursor.Y)),
        HandoffEdge.Right => new ScreenPoint(display.Right - 1, ClampY(display, cursor.Y)),
        HandoffEdge.Top => new ScreenPoint(ClampX(display, cursor.X), display.Top),
        HandoffEdge.Bottom => new ScreenPoint(ClampX(display, cursor.X), display.Bottom - 1),
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    internal static ScreenPoint ReturnPoint(
        ScreenRect display,
        HandoffEdge edge,
        ScreenPoint cursor)
    {
        const int inset = 3;
        return edge switch
        {
            HandoffEdge.Left => new ScreenPoint(
                Math.Min(display.Right - 1, display.Left + inset),
                ClampY(display, cursor.Y)),
            HandoffEdge.Right => new ScreenPoint(
                Math.Max(display.Left, display.Right - 1 - inset),
                ClampY(display, cursor.Y)),
            HandoffEdge.Top => new ScreenPoint(
                ClampX(display, cursor.X),
                Math.Min(display.Bottom - 1, display.Top + inset)),
            HandoffEdge.Bottom => new ScreenPoint(
                ClampX(display, cursor.X),
                Math.Max(display.Top, display.Bottom - 1 - inset)),
            _ => throw new ArgumentOutOfRangeException(nameof(edge)),
        };
    }

    private bool IsEntering(
        int dx,
        int dy,
        ScreenPoint cursor,
        ScreenRect display) => _windowsEdge switch
    {
        HandoffEdge.Left =>
            cursor.X <= display.Left && display.ContainsY(cursor.Y) && dx < 0,
        HandoffEdge.Right =>
            cursor.X >= display.Right - 1 && display.ContainsY(cursor.Y) && dx > 0,
        HandoffEdge.Top =>
            cursor.Y <= display.Top && display.ContainsX(cursor.X) && dy < 0,
        HandoffEdge.Bottom =>
            cursor.Y >= display.Bottom - 1 && display.ContainsX(cursor.X) && dy > 0,
        _ => false,
    };

    private double NormalizedPosition(ScreenPoint cursor, ScreenRect display) =>
        _windowsEdge is HandoffEdge.Left or HandoffEdge.Right
            ? Math.Clamp(
                (cursor.Y - display.Top) / (double)Math.Max(1, display.Height - 1),
                0.0,
                1.0)
            : Math.Clamp(
                (cursor.X - display.Left) / (double)Math.Max(1, display.Width - 1),
                0.0,
                1.0);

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

    private bool WouldCrossAndroidEntryEdge(int dx, int dy) => AndroidEntryEdge switch
    {
        HandoffEdge.Left => dx < 0 && _androidX + dx < 0,
        HandoffEdge.Right => dx > 0 && _androidX + dx >= _androidWidth,
        HandoffEdge.Top => dy < 0 && _androidY + dy < 0,
        HandoffEdge.Bottom => dy > 0 && _androidY + dy >= _androidHeight,
        _ => false,
    };

    private void ApplyAndroidMovement(int dx, int dy)
    {
        _androidX = Math.Clamp(_androidX + dx, 0, _androidWidth - 1L);
        _androidY = Math.Clamp(_androidY + dy, 0, _androidHeight - 1L);
    }

    private static int Scale(double normalizedPosition, int size) =>
        (int)Math.Round(Math.Clamp(normalizedPosition, 0.0, 1.0) * (size - 1L));

    private static int ClampX(ScreenRect display, int x) =>
        Math.Clamp(x, display.Left, display.Right - 1);

    private static int ClampY(ScreenRect display, int y) =>
        Math.Clamp(y, display.Top, display.Bottom - 1);
}
