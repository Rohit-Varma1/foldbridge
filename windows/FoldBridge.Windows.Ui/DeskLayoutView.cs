using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FoldBridge.Windows.Ui;

/// <summary>
/// The desk-layout editor: the real Windows displays with their wallpapers and taskbar, and
/// the phone as a tile that can be dragged to any display edge, where it snaps into place.
/// Drawn directly for smooth animation; geometry comes from the tested DeskLayoutGeometry.
/// </summary>
internal sealed class DeskLayoutView : FrameworkElement
{
    private static readonly Color Accent = FoldTheme.Accent;
    private static readonly Color Violet = FoldTheme.Violet;

    private readonly DispatcherTimer _frame = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private IReadOnlyList<WindowsDisplay> _displays = [];
    private Dictionary<string, ImageSource> _wallpapers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ImageSource, Brush> _wallpaperBrushes = [];
    private DeskPlacement? _placement;
    private string? _bridgeDeviceName;
    private double _phoneAspect = 2.2;
    private bool _connected;
    private bool _interactive = true;
    private string? _hoveredDevice;

    private DeskPlacement? _dragTarget;
    private Point? _dragCenter;
    private Vector _grabOffset;
    private Point? _shownCenter;
    private double _shimmer;
    private double _breathe;

    public DeskLayoutView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Desk layout. Drag the phone to any edge of any display.");
        _frame.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _frame.Stop();
    }

    /// <summary>Raised when the user drags the phone, clicks a display, or uses the arrow keys.</summary>
    public event Action<DeskPlacement>? PlacementChosen;

    public bool Interactive
    {
        get => _interactive;
        set
        {
            _interactive = value;
            Cursor = value ? null : Cursors.Arrow;
            if (!value) CancelDrag();
            InvalidateVisual();
        }
    }

    public void SetDisplays(IReadOnlyList<WindowsDisplay> displays, Dictionary<string, ImageSource> wallpapers)
    {
        _displays = displays;
        _wallpapers = wallpapers;
        _wallpaperBrushes.Clear();
        InvalidateVisual();
    }

    public void SetPlacement(DeskPlacement? placement, string? bridgeDeviceName)
    {
        _placement = placement;
        _bridgeDeviceName = bridgeDeviceName;
        AutomationProperties.SetHelpText(this, placement is { } p ? $"Phone {Describe(p.Edge)} {p.DeviceName}" : "Not placed");
        InvalidateVisual();
    }

    public void SetPhone(double aspect, bool connected)
    {
        _phoneAspect = aspect;
        _connected = connected;
        InvalidateVisual();
    }

    private DeskLayoutGeometry Geometry() => new(_displays, ActualWidth, ActualHeight, _phoneAspect);

    // MARK: Rendering

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)), new Pen(new SolidColorBrush(Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF)), 1), bounds, 14, 14);
        DrawDotGrid(dc, bounds);
        if (_displays.Count == 0)
        {
            DrawText(dc, "No Windows displays detected", 13, FontWeights.Medium, Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF), new Point(bounds.Width / 2, bounds.Height / 2), center: true);
            return;
        }

        var geometry = Geometry();
        var focus = _dragTarget ?? _placement;
        for (var index = 0; index < _displays.Count; index++)
        {
            var display = _displays[index];
            var selected = _placement is { } p && Same(p.DeviceName, display.DeviceName);
            DrawDisplay(dc, geometry.DisplayRect(display), display, index + 1, selected, Same(_hoveredDevice, display.DeviceName));
        }

        if (focus is { } glowPlacement)
        {
            DrawEdgeGlow(dc, geometry, glowPlacement, strong: _dragTarget is not null);
            if (_dragTarget is null && _bridgeDeviceName is not null)
            {
                DrawEdgeGlow(dc, geometry, new DeskPlacement(_bridgeDeviceName, glowPlacement.Edge.Opposite()), strong: false);
            }
        }

        if (_dragTarget is { } target && geometry.PhoneRect(target) is { } ghost)
        {
            var rect = ToRect(ghost);
            var ghostPen = new Pen(new SolidColorBrush(Color.FromArgb(0xE6, Accent.R, Accent.G, Accent.B)), 1.5) { DashStyle = new DashStyle([3, 2.5], 0) };
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x1A, Accent.R, Accent.G, Accent.B)), ghostPen, rect, Math.Min(rect.Width, rect.Height) * 0.24, Math.Min(rect.Width, rect.Height) * 0.24);
        }

        if (_placement is { } placement && geometry.PhoneRect(placement) is { } home)
        {
            var homeCenter = new Point(home.CenterX, home.CenterY);
            var center = _dragCenter ?? _shownCenter ?? homeCenter;
            var landscape = DeskLayoutGeometry.IsLandscape((_dragTarget ?? placement).Edge);
            DrawPhone(dc, center, geometry.PhoneWidth, DeskLayoutGeometry.PhoneHeight, landscape, lifted: _dragCenter is not null);
        }
    }

    private static void DrawDotGrid(DrawingContext dc, Rect bounds)
    {
        var dot = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
        dot.Freeze();
        for (var y = 9.0; y < bounds.Height; y += 18)
        {
            for (var x = 9.0; x < bounds.Width; x += 18) dc.DrawEllipse(dot, null, new Point(x, y), 0.8, 0.8);
        }
    }

    private void DrawDisplay(DrawingContext dc, LayoutRect layout, WindowsDisplay display, int number, bool selected, bool hovered)
    {
        var rect = ToRect(layout);
        // Soft shadow from layered translucent rounded rectangles.
        for (var i = 4; i >= 1; i--)
        {
            var spread = i * 3.0;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(22 - i * 4), 0, 0, 0)), null,
                new Rect(rect.X - spread / 2, rect.Y - spread / 2 + 5, rect.Width + spread, rect.Height + spread), 9 + i, 9 + i);
        }

        var clip = new RectangleGeometry(rect, 7, 7);
        dc.PushClip(clip);
        dc.DrawRectangle(WallpaperBrush(display), null, rect);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x1A, 0, 0, 0)), null, rect);

        // Windows 11 taskbar, with centered app icons.
        var taskbarHeight = Math.Max(4, rect.Height * 0.075);
        var taskbar = new Rect(rect.X, rect.Bottom - taskbarHeight, rect.Width, taskbarHeight);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x8C, 0x14, 0x18, 0x24)), null, taskbar);
        var icon = Math.Max(2, taskbarHeight * 0.5);
        var iconCount = 5;
        var iconsWidth = iconCount * icon + (iconCount - 1) * icon * 0.7;
        for (var i = 0; i < iconCount; i++)
        {
            var x = taskbar.X + (taskbar.Width - iconsWidth) / 2 + i * icon * 1.7;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(i == 0 ? 0xD0 : 0x80), 0xFF, 0xFF, 0xFF)), null,
                new Rect(x, taskbar.Y + (taskbarHeight - icon) / 2, icon, icon), icon * 0.25, icon * 0.25);
        }

        // Name pill.
        var title = display.IsPrimary ? $"Display {number} · Primary" : $"Display {number}";
        var detail = $"{display.Bounds.Width} × {display.Bounds.Height}";
        var titleText = Text(title, 10.5, FontWeights.SemiBold, Colors.White);
        var detailText = Text(detail, 9.5, FontWeights.Medium, Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF));
        var pillWidth = Math.Max(titleText.Width, detailText.Width) + 14;
        var pill = new Rect(rect.X + 7, rect.Bottom - taskbarHeight - 7 - 34, pillWidth, 34);
        if (pill.Width < rect.Width - 10 && pill.Height < rect.Height - taskbarHeight - 8)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), null, pill, 6, 6);
            dc.DrawText(titleText, new Point(pill.X + 7, pill.Y + 3));
            dc.DrawText(detailText, new Point(pill.X + 7, pill.Y + 18));
        }
        dc.Pop();

        var border = selected
            ? new Pen(new SolidColorBrush(Color.FromArgb(0xF2, Accent.R, Accent.G, Accent.B)), 1.5)
            : new Pen(new SolidColorBrush(Color.FromArgb((byte)(hovered ? 0x66 : 0x33), 0xFF, 0xFF, 0xFF)), 1);
        dc.DrawRoundedRectangle(null, border, rect, 7, 7);

        // A monitor stand reads instantly as a desk.
        var standWidth = Math.Min(34, rect.Width * 0.18);
        var standBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
        dc.DrawRectangle(standBrush, null, new Rect(rect.X + rect.Width / 2 - 1.5, rect.Bottom + 1, 3, 5));
        dc.DrawRoundedRectangle(standBrush, null, new Rect(rect.X + (rect.Width - standWidth) / 2, rect.Bottom + 5.5, standWidth, 2.5), 1.2, 1.2);
    }

    private Brush WallpaperBrush(WindowsDisplay display)
    {
        if (_wallpapers.TryGetValue(display.DeviceName, out var image))
        {
            if (!_wallpaperBrushes.TryGetValue(image, out var brush))
            {
                brush = FoldTheme.Frozen(new ImageBrush(image) { Stretch = Stretch.UniformToFill });
                _wallpaperBrushes[image] = brush;
            }
            return brush;
        }
        // No readable wallpaper: a calm Windows-bloom-like gradient.
        var fallback = new RadialGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromRgb(0x3B, 0x5B, 0xB5), 0),
                new(Color.FromRgb(0x2A, 0x2F, 0x6B), 0.55),
                new(Color.FromRgb(0x12, 0x16, 0x2E), 1),
            })
        { GradientOrigin = new Point(0.35, 0.7), Center = new Point(0.4, 0.65), RadiusX = 0.9, RadiusY = 0.9 };
        return FoldTheme.Frozen(fallback);
    }

    private void DrawEdgeGlow(DrawingContext dc, DeskLayoutGeometry geometry, DeskPlacement placement, bool strong)
    {
        if (geometry.EdgeSegment(placement) is not { } segment) return;
        const double inset = 10;
        var horizontal = Math.Abs(segment.Y1 - segment.Y2) < 0.5;
        var start = horizontal ? new Point(segment.X1 + inset, segment.Y1) : new Point(segment.X1, segment.Y1 + inset);
        var end = horizontal ? new Point(segment.X2 - inset, segment.Y2) : new Point(segment.X2, segment.Y2 - inset);
        var glow = Color.FromArgb((byte)(strong ? 0x40 : 0x2A), Accent.R, Accent.G, Accent.B);
        foreach (var width in new[] { 14.0, 9.0 })
        {
            dc.DrawLine(new Pen(new SolidColorBrush(glow), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, start, end);
        }
        var gradient = new LinearGradientBrush(Accent, Violet, start, end) { MappingMode = BrushMappingMode.Absolute };
        dc.DrawLine(new Pen(gradient, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, start, end);
        var shimmer = new Pen(new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)), 1.5)
        {
            DashStyle = new DashStyle([1.3, 9.3], _shimmer),
            DashCap = PenLineCap.Round,
        };
        dc.DrawLine(shimmer, start, end);
    }

    private void DrawPhone(DrawingContext dc, Point center, double width, double height, bool landscape, bool lifted)
    {
        var scale = lifted ? 1.08 : 1.0;
        var w = width * scale;
        var h = height * scale;
        // Glow and shadow.
        var glowAlpha = _connected ? 0.35 + 0.25 * _breathe : 0.12;
        var glowRadius = Math.Max(w, h) * 0.85;
        var glow = new RadialGradientBrush(Color.FromArgb((byte)(glowAlpha * 255), Accent.R, Accent.G, Accent.B), Color.FromArgb(0, Accent.R, Accent.G, Accent.B));
        dc.DrawEllipse(glow, null, center, glowRadius * (landscape ? 1.1 : 0.75), glowRadius * (landscape ? 0.75 : 1.1));
        for (var i = 4; i >= 1; i--)
        {
            var spread = i * (lifted ? 4.0 : 2.5);
            var shadowRect = landscape
                ? new Rect(center.X - h / 2 - spread / 2, center.Y - w / 2 - spread / 2 + (lifted ? 9 : 4), h + spread, w + spread)
                : new Rect(center.X - w / 2 - spread / 2, center.Y - h / 2 - spread / 2 + (lifted ? 9 : 4), w + spread, h + spread);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(24 - i * 5), 0, 0, 0)), null, shadowRect, w * 0.26 + i, w * 0.26 + i);
        }

        dc.PushTransform(new RotateTransform(landscape ? -90 : 0, center.X, center.Y));
        var body = new Rect(center.X - w / 2, center.Y - h / 2, w, h);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x0D, 0x0F, 0x16)), null, body, w * 0.24, w * 0.24);
        var screen = new Rect(body.X + 2.5, body.Y + 2.5, w - 5, h - 5);
        var screenBrush = new LinearGradientBrush(
            Color.FromArgb((byte)(_connected ? 0xE6 : 0x66), Accent.R, Accent.G, Accent.B),
            Color.FromArgb((byte)(_connected ? 0xD9 : 0x55), Violet.R, Violet.G, Violet.B),
            new Point(0, 0), new Point(1, 1));
        dc.DrawRoundedRectangle(screenBrush, null, screen, w * 0.19, w * 0.19);
        dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(center.X - w * 0.15, body.Y + 6.5, w * 0.3, 3.5), 1.75, 1.75);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x5A, 0xFF, 0xFF, 0xFF)), null, new Rect(center.X - w * 0.18, body.Bottom - 6, w * 0.36, 2), 1, 1);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)), 1), body, w * 0.24, w * 0.24);
        dc.Pop();

        if (_connected) DrawSignal(dc, center);
    }

    /// <summary>Three small arcs: the phone is connected and listening.</summary>
    private static void DrawSignal(DrawingContext dc, Point center)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawEllipse(Brushes.White, null, center, 1.8, 1.8);
        foreach (var radius in new[] { 5.0, 8.5 })
        {
            foreach (var sign in new[] { -1, 1 })
            {
                var figure = new PathFigure { StartPoint = new Point(center.X + sign * radius * 0.7, center.Y - radius * 0.7) };
                figure.Segments.Add(new ArcSegment(new Point(center.X + sign * radius * 0.7, center.Y + radius * 0.7), new Size(radius, radius), 0, false, sign > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
                dc.DrawGeometry(null, pen, new PathGeometry([figure]));
            }
        }
    }

    // MARK: Interaction

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (!_interactive || _displays.Count == 0) return;
        var point = e.GetPosition(this);
        var geometry = Geometry();
        if (_placement is { } placement && geometry.PhoneRect(placement) is { } phone &&
            new Rect(phone.X - 6, phone.Y - 6, phone.Width + 12, phone.Height + 12).Contains(point))
        {
            _grabOffset = point - new Point(phone.CenterX, phone.CenterY);
            _dragCenter = point - _grabOffset;
            _dragTarget = geometry.NearestPlacement(_dragCenter.Value.X, _dragCenter.Value.Y);
            CaptureMouse();
            Cursor = Cursors.SizeAll;
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        var clicked = _displays.LastOrDefault(display => geometry.DisplayRect(display).Contains(point.X, point.Y));
        if (clicked is not null)
        {
            // Clicking a display moves the phone to the same side of that display.
            PlacementChosen?.Invoke(new DeskPlacement(clicked.DeviceName, _placement?.Edge ?? HandoffEdge.Right));
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        if (_dragCenter is not null)
        {
            _dragCenter = point - _grabOffset;
            _dragTarget = Geometry().NearestPlacement(_dragCenter.Value.X, _dragCenter.Value.Y);
            InvalidateVisual();
            return;
        }
        if (!_interactive || _displays.Count == 0) return;
        var geometry = Geometry();
        var overPhone = _placement is { } placement && geometry.PhoneRect(placement) is { } phone &&
            new Rect(phone.X - 6, phone.Y - 6, phone.Width + 12, phone.Height + 12).Contains(point);
        var hovered = _displays.LastOrDefault(display => geometry.DisplayRect(display).Contains(point.X, point.Y))?.DeviceName;
        Cursor = overPhone ? Cursors.SizeAll : hovered is not null ? Cursors.Hand : null;
        if (!Same(hovered, _hoveredDevice))
        {
            _hoveredDevice = hovered;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredDevice is null) return;
        _hoveredDevice = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragCenter is null) return;
        var target = _dragTarget;
        _shownCenter = _dragCenter;
        _dragCenter = null;
        _dragTarget = null;
        ReleaseMouseCapture();
        Cursor = null;
        if (target is { } chosen) PlacementChosen?.Invoke(chosen);
        UpdateTimer();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragCenter is not null) CancelDrag();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!_interactive || _placement is not { } placement) return;
        HandoffEdge? edge = e.Key switch
        {
            Key.Left => HandoffEdge.Left,
            Key.Right => HandoffEdge.Right,
            Key.Up => HandoffEdge.Top,
            Key.Down => HandoffEdge.Bottom,
            _ => null,
        };
        if (edge is not { } chosen) return;
        PlacementChosen?.Invoke(placement with { Edge = chosen });
        e.Handled = true;
    }

    private void CancelDrag()
    {
        _dragCenter = null;
        _dragTarget = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    // MARK: Animation

    private void UpdateTimer()
    {
        var animate = IsVisible && SystemParameters.ClientAreaAnimation;
        if (animate) _frame.Start();
        else
        {
            _frame.Stop();
            _shownCenter = null;
            InvalidateVisual();
        }
    }

    private void Tick()
    {
        _shimmer -= 0.5;
        _breathe = (Math.Sin(Environment.TickCount64 / 700.0) + 1) / 2;
        // The dropped phone springs from where it was released to its snapped home.
        if (_shownCenter is { } shown && _dragCenter is null && _placement is { } placement && Geometry().PhoneRect(placement) is { } home)
        {
            var target = new Point(home.CenterX, home.CenterY);
            var next = shown + (target - shown) * 0.28;
            _shownCenter = (next - target).Length < 0.5 ? null : next;
        }
        InvalidateVisual();
    }

    // MARK: Helpers

    private static Rect ToRect(LayoutRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private FormattedText Text(string text, double size, FontWeight weight, Color color) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FoldTheme.Font, FontStyles.Normal, weight, FontStretches.Normal), size,
            new SolidColorBrush(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawText(DrawingContext dc, string text, double size, FontWeight weight, Color color, Point at, bool center)
    {
        var formatted = Text(text, size, weight, color);
        dc.DrawText(formatted, center ? new Point(at.X - formatted.Width / 2, at.Y - formatted.Height / 2) : at);
    }

    private static bool Same(string? left, string? right) =>
        left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static string Describe(HandoffEdge edge) => edge switch
    {
        HandoffEdge.Left => "to the left of",
        HandoffEdge.Right => "to the right of",
        HandoffEdge.Top => "above",
        _ => "below",
    };
}
