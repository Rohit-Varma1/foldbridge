using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace FoldBridge.Windows.Ui;

/// <summary>
/// A border whose ends are always full semicircles. WPF shrinks an oversized CornerRadius
/// per side rather than to half the height, so a radius like 999 draws an ellipse.
/// </summary>
internal class Capsule : Border
{
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        CornerRadius = new CornerRadius(Math.Min(sizeInfo.NewSize.Width, sizeInfo.NewSize.Height) / 2);
    }
}

/// <summary>A capsule segmented control whose gradient highlight glides between choices.</summary>
internal sealed class PillPicker : Capsule
{
    private readonly Grid _grid = new();
    private readonly Border _highlight;
    private readonly TranslateTransform _slide = new();
    private readonly List<(int Value, TextBlock Label)> _options = [];
    private int _selectedIndex = -1;
    private bool _interactive = true;

    public PillPicker(IEnumerable<(int Value, string Title)> options, string accessibleName)
    {
        Background = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        Padding = new Thickness(3);
        // Never stretch into an oval inside a taller row.
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = true;
        FocusVisualStyle = null;
        AutomationProperties.SetName(this, accessibleName);
        _highlight = new Capsule
        {
            Background = FoldTheme.AccentGradient,
            RenderTransform = _slide,
            HorizontalAlignment = HorizontalAlignment.Left,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = FoldTheme.Accent,
                BlurRadius = 10,
                ShadowDepth = 1,
                Opacity = 0.35,
            },
        };
        _grid.Children.Add(_highlight);
        foreach (var (value, title) in options)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                Padding = new Thickness(6, 6, 6, 6),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };
            var index = _options.Count;
            label.MouseLeftButtonUp += (_, _) => Choose(index);
            Grid.SetColumn(label, index);
            _grid.Children.Add(label);
            _options.Add((value, label));
        }
        Grid.SetColumnSpan(_highlight, 1);
        Child = _grid;
        SizeChanged += (_, _) => PlaceHighlight(animate: false);
        KeyDown += OnKeyDown;
    }

    public event Action<int>? SelectionChanged;

    public int SelectedValue => _selectedIndex >= 0 ? _options[_selectedIndex].Value : 0;

    public bool Interactive
    {
        get => _interactive;
        set
        {
            _interactive = value;
            Opacity = value ? 1 : 0.5;
            foreach (var (_, label) in _options) label.Cursor = value ? Cursors.Hand : Cursors.Arrow;
        }
    }

    /// <summary>Selects without raising <see cref="SelectionChanged"/>.</summary>
    public void Select(int value, bool animate = true)
    {
        var index = _options.FindIndex(option => option.Value == value);
        if (index < 0) index = 0;
        SetIndex(index, animate);
    }

    private void Choose(int index)
    {
        if (!_interactive || index == _selectedIndex) return;
        SetIndex(index, animate: true);
        SelectionChanged?.Invoke(_options[index].Value);
    }

    private void SetIndex(int index, bool animate)
    {
        _selectedIndex = index;
        for (var i = 0; i < _options.Count; i++)
        {
            var selected = i == index;
            _options[i].Label.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
            _options[i].Label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium;
            AutomationProperties.SetItemStatus(_options[i].Label, selected ? "selected" : string.Empty);
        }
        AutomationProperties.SetHelpText(this, _options[index].Label.Text);
        PlaceHighlight(animate);
    }

    private void PlaceHighlight(bool animate)
    {
        if (_selectedIndex < 0 || _options.Count == 0) return;
        var width = _grid.ActualWidth / _options.Count;
        if (width <= 0) return;
        _highlight.Width = width;
        var target = width * _selectedIndex;
        if (animate && SystemParameters.ClientAreaAnimation)
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.X = target;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left && _selectedIndex > 0) { Choose(_selectedIndex - 1); e.Handled = true; }
        if (e.Key == Key.Right && _selectedIndex < _options.Count - 1) { Choose(_selectedIndex + 1); e.Handled = true; }
    }
}

/// <summary>A status capsule whose dot pulses while FoldBridge is connecting or active.</summary>
internal sealed class StatusPill : Capsule
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8 };
    private readonly Ellipse _ring = new() { Width = 16, Height = 16, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform _ringScale = new(0.4, 0.4);
    private readonly TextBlock _label = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(FoldTheme.Text), VerticalAlignment = VerticalAlignment.Center };

    public StatusPill()
    {
        Padding = new Thickness(11, 6, 13, 6);
        BorderThickness = new Thickness(1);
        _ring.RenderTransform = _ringScale;
        var dot = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0) };
        dot.Children.Add(_ring);
        _dot.HorizontalAlignment = HorizontalAlignment.Center;
        _dot.VerticalAlignment = VerticalAlignment.Center;
        dot.Children.Add(_dot);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(_label);
        Child = row;
        Set(FoldBridgeConnectionState.Stopped, "Stopped");
    }

    public void Set(FoldBridgeConnectionState state, string text)
    {
        var color = state switch
        {
            FoldBridgeConnectionState.Active => FoldTheme.Mint,
            FoldBridgeConnectionState.Connecting or FoldBridgeConnectionState.Reconnecting => FoldTheme.Amber,
            FoldBridgeConnectionState.Error => FoldTheme.Rose,
            _ => Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF),
        };
        _label.Text = text;
        _dot.Fill = new SolidColorBrush(color);
        _ring.Fill = new SolidColorBrush(Color.FromArgb(0x5A, color.R, color.G, color.B));
        Background = new SolidColorBrush(Color.FromArgb(0x1A, color.R, color.G, color.B));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x4D, color.R, color.G, color.B));
        AutomationProperties.SetName(this, $"Status: {text}");

        var pulses = state is FoldBridgeConnectionState.Active or FoldBridgeConnectionState.Connecting or FoldBridgeConnectionState.Reconnecting;
        if (pulses && SystemParameters.ClientAreaAnimation)
        {
            var duration = TimeSpan.FromSeconds(1.6);
            var grow = new DoubleAnimation(0.4, 1, duration) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase() };
            _ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            _ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            _ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            _ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _ring.BeginAnimation(OpacityProperty, null);
            _ring.Opacity = 0;
        }
    }
}

/// <summary>A dark title bar whose caption matches the window (Windows 10 20H1+ and 11).</summary>
internal static class DarkTitleBar
{
    public static void Apply(Window window)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var dark = 1;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        var caption = 0x00190E0A; // COLORREF for #0A0E19
        _ = DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(handle, 34, ref caption, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
