namespace FoldBridge.Windows;

// Wheel messages contain no finger-up boundary. Treat a quiet interval as the
// end of a gesture and emit at most one horizontal swipe per continuous burst.
internal sealed class HorizontalSwipeGate
{
    private const int IntentThreshold = 60;
    private const long QuietMilliseconds = 240;
    private readonly object _sync = new();
    private long? _lastEvent;
    private long _horizontal;
    private long _vertical;
    private bool _swiped;
    private bool _verticalGesture;

    public int Horizontal(int delta, long now)
    {
        lock (_sync)
        {
            BeginEvent(now);
            if (_swiped || _verticalGesture) return 0;
            _horizontal = Math.Clamp(_horizontal + delta, -1_000_000, 1_000_000);
            if (Math.Abs(_horizontal) < IntentThreshold || Math.Abs(_horizontal) < 2 * _vertical) return 0;
            _swiped = true;
            // Positive horizontal wheel means viewport-right, i.e. content-left.
            return -Math.Sign(_horizontal);
        }
    }

    public bool Vertical(int delta, long now)
    {
        lock (_sync)
        {
            BeginEvent(now);
            _vertical = Math.Min(1_000_000, _vertical + Math.Abs((long)delta));
            if (_vertical >= IntentThreshold && _vertical >= Math.Abs(_horizontal)) _verticalGesture = true;
            return !_swiped;
        }
    }

    public void Reset()
    {
        lock (_sync) Clear();
    }

    private void BeginEvent(long now)
    {
        if (_lastEvent is { } last && (now < last || now - last >= QuietMilliseconds)) Clear();
        _lastEvent = now;
    }

    private void Clear()
    {
        _lastEvent = null;
        _horizontal = 0;
        _vertical = 0;
        _swiped = false;
        _verticalGesture = false;
    }
}
