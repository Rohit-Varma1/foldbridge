namespace FoldBridge.Windows;

internal sealed class MouseNavigationMapper
{
    private readonly Func<long> _tickCount;
    private int _middleDown;
    private int _thumbBackDownObserved;
    private int _thumbForwardDownObserved;
    private long _lastThumbBackDown = long.MinValue;
    private long _lastThumbBackUp = long.MinValue;
    private long _lastThumbForwardDown = long.MinValue;
    private long _lastThumbForwardUp = long.MinValue;

    public MouseNavigationMapper(Func<long>? tickCount = null)
    {
        _tickCount = tickCount ?? (() => Environment.TickCount64);
    }

    public string? Process(SuppressedMouseInput input) =>
        (input.Action, input.Button) switch
        {
            ("mouse_down", "thumb_back") =>
                OnThumbDown(ref _thumbBackDownObserved, ref _lastThumbBackDown, "back"),
            ("mouse_up", "thumb_back") =>
                OnThumbUp(ref _thumbBackDownObserved, ref _lastThumbBackUp, "back"),
            ("mouse_down", "thumb_forward") =>
                OnThumbDown(ref _thumbForwardDownObserved, ref _lastThumbForwardDown, "recents"),
            ("mouse_up", "thumb_forward") =>
                OnThumbUp(ref _thumbForwardDownObserved, ref _lastThumbForwardUp, "recents"),
            ("mouse_down", "middle") => RememberMiddleDown(),
            ("mouse_up", "middle") =>
                Interlocked.Exchange(ref _middleDown, 0) == 1 ? "home" : null,
            _ => null,
        };

    public void Reset()
    {
        Interlocked.Exchange(ref _middleDown, 0);
        Interlocked.Exchange(ref _thumbBackDownObserved, 0);
        Interlocked.Exchange(ref _thumbForwardDownObserved, 0);
        Interlocked.Exchange(ref _lastThumbBackDown, long.MinValue);
        Interlocked.Exchange(ref _lastThumbBackUp, long.MinValue);
        Interlocked.Exchange(ref _lastThumbForwardDown, long.MinValue);
        Interlocked.Exchange(ref _lastThumbForwardUp, long.MinValue);
    }

    private string? RememberMiddleDown()
    {
        Interlocked.Exchange(ref _middleDown, 1);
        return null;
    }

    private string? OnThumbDown(ref int downObserved, ref long lastDown, string action)
    {
        var now = _tickCount();
        if (!AcceptEdge(ref lastDown, now)) return null;
        Interlocked.Exchange(ref downObserved, 1);
        return action;
    }

    private string? OnThumbUp(ref int downObserved, ref long lastUp, string action)
    {
        var now = _tickCount();
        if (!AcceptEdge(ref lastUp, now)) return null;
        return Interlocked.Exchange(ref downObserved, 0) == 1 ? null : action;
    }

    private static bool AcceptEdge(ref long lastEdge, long now)
    {
        var previous = Interlocked.Read(ref lastEdge);
        if (previous != long.MinValue && now - previous < ThumbEdgeDebounceMilliseconds)
        {
            return false;
        }
        Interlocked.Exchange(ref lastEdge, now);
        return true;
    }

    private const long ThumbEdgeDebounceMilliseconds = 75;
}
