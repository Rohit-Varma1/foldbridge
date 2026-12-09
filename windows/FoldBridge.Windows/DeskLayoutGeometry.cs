namespace FoldBridge.Windows;

internal readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;

    public bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public bool Intersects(LayoutRect other) =>
        other.Left < Right && Left < other.Right && other.Top < Bottom && Top < other.Bottom;
}

internal readonly record struct DeskPlacement(string DeviceName, HandoffEdge Edge);

/// <summary>
/// Geometry for the settings desk-layout editor, shared in behavior with the Mac companion's
/// LayoutCanvas: fits the real display arrangement into a canvas, places the phone beside
/// the chosen edge (upright beside a display, sideways above or below one, straddling the
/// seam when it bridges two displays), and snaps a dragged phone to the nearest edge.
/// </summary>
internal sealed class DeskLayoutGeometry
{
    public const double PhoneHeight = 84;
    public const double Gap = 12;

    private readonly IReadOnlyList<WindowsDisplay> _displays;
    private readonly double _scale;
    private readonly double _originX;
    private readonly double _originY;
    private readonly double _unionLeft;
    private readonly double _unionTop;

    public DeskLayoutGeometry(
        IReadOnlyList<WindowsDisplay> displays,
        double width,
        double height,
        double phoneAspect = 2.2)
    {
        _displays = displays;
        var aspect = Math.Clamp(phoneAspect, 1.2, 2.6);
        PhoneWidth = Math.Round(PhoneHeight / aspect);

        if (displays.Count == 0)
        {
            _scale = 1;
            return;
        }
        _unionLeft = displays.Min(display => display.Bounds.Left);
        _unionTop = displays.Min(display => display.Bounds.Top);
        var unionWidth = Math.Max(1, displays.Max(display => display.Bounds.Right) - _unionLeft);
        var unionHeight = Math.Max(1, displays.Max(display => display.Bounds.Bottom) - _unionTop);
        // Room for the phone on every side; its short side faces the display in every orientation.
        var pad = PhoneWidth + Gap * 2;
        _scale = Math.Min(
            Math.Max(1, width - pad * 2) / unionWidth,
            Math.Max(1, height - pad * 2) / unionHeight);
        _originX = (width - unionWidth * _scale) / 2;
        _originY = (height - unionHeight * _scale) / 2;
    }

    public double PhoneWidth { get; }

    public static bool IsLandscape(HandoffEdge edge) => edge is HandoffEdge.Top or HandoffEdge.Bottom;

    public LayoutRect DisplayRect(WindowsDisplay display) => new(
        _originX + (display.Bounds.Left - _unionLeft) * _scale,
        _originY + (display.Bounds.Top - _unionTop) * _scale,
        display.Bounds.Width * _scale,
        display.Bounds.Height * _scale);

    public LayoutRect? PhoneRect(DeskPlacement placement)
    {
        var display = Find(placement.DeviceName);
        if (display is null) return null;
        var host = DisplayRect(display);
        var landscape = IsLandscape(placement.Edge);
        var w = landscape ? PhoneHeight : PhoneWidth;
        var h = landscape ? PhoneWidth : PhoneHeight;
        var frame = placement.Edge switch
        {
            HandoffEdge.Left => new LayoutRect(host.Left - Gap - w, host.CenterY - h / 2, w, h),
            HandoffEdge.Right => new LayoutRect(host.Right + Gap, host.CenterY - h / 2, w, h),
            HandoffEdge.Top => new LayoutRect(host.CenterX - w / 2, host.Top - Gap - h, w, h),
            _ => new LayoutRect(host.CenterX - w / 2, host.Bottom + Gap, w, h),
        };
        // A display directly beyond this edge leaves no gap: straddle the seam instead, which is
        // exactly where the phone bridges the two displays.
        var overlapsNeighbor = _displays.Any(other =>
            !SameDisplay(other, display) && DisplayRect(other).Intersects(frame));
        if (!overlapsNeighbor) return frame;
        return placement.Edge switch
        {
            HandoffEdge.Left => frame with { X = host.Left - w / 2 },
            HandoffEdge.Right => frame with { X = host.Right - w / 2 },
            HandoffEdge.Top => frame with { Y = host.Top - h / 2 },
            _ => frame with { Y = host.Bottom - h / 2 },
        };
    }

    public DeskPlacement? NearestPlacement(double x, double y)
    {
        DeskPlacement? best = null;
        var bestDistance = double.MaxValue;
        foreach (var display in _displays)
        {
            foreach (var edge in Enum.GetValues<HandoffEdge>())
            {
                var placement = new DeskPlacement(display.DeviceName, edge);
                if (PhoneRect(placement) is not { } frame) continue;
                var distance = Math.Pow(frame.CenterX - x, 2) + Math.Pow(frame.CenterY - y, 2);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = placement;
            }
        }
        return best;
    }

    /// <summary>The display edge the pointer crosses, for the glowing edge strip.</summary>
    public (double X1, double Y1, double X2, double Y2)? EdgeSegment(DeskPlacement placement)
    {
        var display = Find(placement.DeviceName);
        if (display is null) return null;
        var r = DisplayRect(display);
        return placement.Edge switch
        {
            HandoffEdge.Left => (r.Left, r.Top, r.Left, r.Bottom),
            HandoffEdge.Right => (r.Right, r.Top, r.Right, r.Bottom),
            HandoffEdge.Top => (r.Left, r.Top, r.Right, r.Top),
            _ => (r.Left, r.Bottom, r.Right, r.Bottom),
        };
    }

    private WindowsDisplay? Find(string deviceName) =>
        _displays.FirstOrDefault(display => string.Equals(display.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));

    private static bool SameDisplay(WindowsDisplay left, WindowsDisplay right) =>
        string.Equals(left.DeviceName, right.DeviceName, StringComparison.OrdinalIgnoreCase);
}
