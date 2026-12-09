namespace FoldBridge.Windows;

/// <summary>
/// Clicks, wheel turns and keys made after Windows captured the cursor but before the phone
/// confirmed its pointer. They used to be dropped, so a quick cross-and-click did nothing. They
/// are kept in order with the movement between them, so each click lands where it was made,
/// and are replayed once the phone is ready. A cancelled entry discards them.
/// </summary>
internal sealed class PendingEntryInput
{
    internal const int MaximumEvents = 64;

    private readonly List<WindowsEdgeHandoffSession.ProtocolEvent> _events = [];
    private int _segmentDx;
    private int _segmentDy;

    /// <summary>Held clicks, wheel turns and keys, not counting movement.</summary>
    public int EventCount { get; private set; }

    public void AddMovement(int dx, int dy)
    {
        _segmentDx = (int)Math.Clamp((long)_segmentDx + dx, int.MinValue, int.MaxValue);
        _segmentDy = (int)Math.Clamp((long)_segmentDy + dy, int.MinValue, int.MaxValue);
    }

    /// <summary>Returns false when the bounded buffer is full and the event was dropped.</summary>
    public bool TryAdd(WindowsEdgeHandoffSession.ProtocolEvent protocolEvent)
    {
        if (EventCount >= MaximumEvents) return false;
        FlushSegment();
        _events.Add(protocolEvent);
        EventCount++;
        return true;
    }

    /// <summary>Everything held so far, in order, ending with any trailing movement.</summary>
    public IReadOnlyList<WindowsEdgeHandoffSession.ProtocolEvent> Take()
    {
        FlushSegment();
        var items = _events.ToArray();
        _events.Clear();
        EventCount = 0;
        return items;
    }

    public void Clear()
    {
        _events.Clear();
        EventCount = 0;
        _segmentDx = 0;
        _segmentDy = 0;
    }

    private void FlushSegment()
    {
        if (_segmentDx == 0 && _segmentDy == 0) return;
        _events.Add(WindowsEdgeHandoffSession.ProtocolEvent.Move(_segmentDx, _segmentDy));
        _segmentDx = 0;
        _segmentDy = 0;
    }
}
