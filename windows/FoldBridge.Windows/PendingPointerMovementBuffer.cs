namespace FoldBridge.Windows;

internal readonly record struct PointerMovementBatch(int Dx, int Dy, int EventCount)
{
    public bool HasMovement => EventCount > 0 && (Dx != 0 || Dy != 0);
}

internal sealed class PendingPointerMovementBuffer
{
    private int _generation;
    private long _dx;
    private long _dy;
    private int _eventCount;
    private bool _active;

    public int Generation => _active ? _generation : 0;

    public void Begin(int generation)
    {
        _generation = generation;
        _dx = 0;
        _dy = 0;
        _eventCount = 0;
        _active = true;
    }

    public void Add(int generation, int dx, int dy)
    {
        if (!_active || generation != _generation || (dx == 0 && dy == 0)) return;
        _dx += dx;
        _dy += dy;
        _eventCount++;
    }

    public PointerMovementBatch Snapshot(int generation) =>
        !_active || generation != _generation
            ? default
            : new PointerMovementBatch(
                (int)Math.Clamp(_dx, int.MinValue, int.MaxValue),
                (int)Math.Clamp(_dy, int.MinValue, int.MaxValue),
                _eventCount);

    public PointerMovementBatch Take(int generation)
    {
        var result = Snapshot(generation);
        if (_active && generation == _generation) Clear();
        return result;
    }

    public void Clear()
    {
        _generation = 0;
        _dx = 0;
        _dy = 0;
        _eventCount = 0;
        _active = false;
    }
}
