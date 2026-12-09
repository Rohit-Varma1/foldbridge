namespace FoldBridge.Windows;

internal sealed class PointerDeltaScaler
{
    private double _remainderX;
    private double _remainderY;

    public (int Dx, int Dy) Scale(int dx, int dy, int speedPercent) =>
        (
            ScaleAxis(dx, speedPercent, ref _remainderX),
            ScaleAxis(dy, speedPercent, ref _remainderY)
        );

    public void Reset()
    {
        _remainderX = 0;
        _remainderY = 0;
    }

    private static int ScaleAxis(int delta, int speedPercent, ref double remainder)
    {
        var normalizedPercent = HandoffConfiguration.NormalizePointerSpeedPercent(speedPercent);
        var scaled = delta * (normalizedPercent / 100.0) + remainder;
        if (scaled >= int.MaxValue)
        {
            remainder = 0;
            return int.MaxValue;
        }
        if (scaled <= int.MinValue)
        {
            remainder = 0;
            return int.MinValue;
        }

        var result = (int)Math.Truncate(scaled);
        remainder = scaled - result;
        return result;
    }
}
