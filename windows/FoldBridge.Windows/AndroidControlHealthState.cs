namespace FoldBridge.Windows;

internal readonly record struct AndroidControlHealthSnapshot(
    int Generation,
    bool IsCaptured,
    bool IsEntryConfirmed,
    bool CanProcessInput);

/// <summary>
/// Separates local Windows cursor capture from Android's confirmed input readiness. A wireless
/// control-enter can take noticeably longer than USB, and a transient Accessibility rebind can
/// temporarily make input unhealthy while the ADB transport itself remains connected.
/// </summary>
internal sealed class AndroidControlHealthState
{
    private readonly object _sync = new();
    private int _generation;
    private bool _captured;
    private bool _entryConfirmed;
    private bool _inputHealthy;

    public int BeginEntry()
    {
        lock (_sync)
        {
            _generation++;
            _captured = true;
            _entryConfirmed = false;
            _inputHealthy = false;
            return _generation;
        }
    }

    public bool ConfirmEntry(int generation)
    {
        lock (_sync)
        {
            if (!_captured || _generation != generation) return false;
            _entryConfirmed = true;
            _inputHealthy = true;
            return true;
        }
    }

    public void ReportInputUnavailable(int generation)
    {
        lock (_sync)
        {
            if (_captured && _entryConfirmed && _generation == generation)
            {
                _inputHealthy = false;
            }
        }
    }

    public void ReportInputAvailable(int generation)
    {
        lock (_sync)
        {
            if (_captured && _entryConfirmed && _generation == generation)
            {
                _inputHealthy = true;
            }
        }
    }

    public void EndControl()
    {
        lock (_sync)
        {
            _generation++;
            _captured = false;
            _entryConfirmed = false;
            _inputHealthy = false;
        }
    }

    public bool IsCaptured
    {
        get { lock (_sync) return _captured; }
    }

    public bool IsEntryConfirmed
    {
        get { lock (_sync) return _captured && _entryConfirmed; }
    }

    public bool CanProcessInput
    {
        get { lock (_sync) return _captured && _entryConfirmed && _inputHealthy; }
    }

    public int Generation
    {
        get { lock (_sync) return _generation; }
    }

    public AndroidControlHealthSnapshot Snapshot
    {
        get
        {
            lock (_sync)
            {
                return new AndroidControlHealthSnapshot(
                    _generation,
                    _captured,
                    _captured && _entryConfirmed,
                    _captured && _entryConfirmed && _inputHealthy);
            }
        }
    }
}

internal sealed class AndroidInputUnavailableException(string message) :
    InvalidOperationException(message);
