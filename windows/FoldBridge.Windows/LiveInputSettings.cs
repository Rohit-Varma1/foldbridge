namespace FoldBridge.Windows;

internal sealed class LiveInputSettings
{
    private int _scrollSpeedPercent;
    private int _pointerSpeedPercent;

    public LiveInputSettings(HandoffConfiguration configuration)
        : this(
            configuration.EffectivePointerSpeedPercent,
            configuration.EffectiveScrollSpeedPercent)
    {
    }

    public LiveInputSettings(int pointerSpeedPercent, int scrollSpeedPercent) =>
        Update(pointerSpeedPercent, scrollSpeedPercent);

    public int PointerSpeedPercent => Volatile.Read(ref _pointerSpeedPercent);

    public int ScrollSpeedPercent => Volatile.Read(ref _scrollSpeedPercent);

    public void Update(int pointerSpeedPercent, int scrollSpeedPercent)
    {
        Volatile.Write(
            ref _pointerSpeedPercent,
            HandoffConfiguration.NormalizePointerSpeedPercent(pointerSpeedPercent));
        Volatile.Write(
            ref _scrollSpeedPercent,
            HandoffConfiguration.NormalizeScrollSpeedPercent(scrollSpeedPercent));
    }
}
