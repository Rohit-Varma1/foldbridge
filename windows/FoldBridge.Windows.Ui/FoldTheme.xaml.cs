using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FoldBridge.Windows.Ui;

/// <summary>
/// Compiled theme dictionary. It is merged in code rather than by pack URI, because the
/// window lives inside the WinForms tray application without a WPF Application object.
/// </summary>
internal partial class FoldTheme : ResourceDictionary
{
    public FoldTheme() => InitializeComponent();

    public static readonly Color Background = Color.FromRgb(0x0A, 0x0E, 0x19);
    public static readonly Color Accent = Color.FromRgb(0x60, 0xA5, 0xFA);
    public static readonly Color Violet = Color.FromRgb(0xA7, 0x8B, 0xFA);
    public static readonly Color Mint = Color.FromRgb(0x5C, 0xDB, 0xA3);
    public static readonly Color Amber = Color.FromRgb(0xFC, 0xC2, 0x54);
    public static readonly Color Rose = Color.FromRgb(0xFA, 0x75, 0x85);
    public static readonly Color Text = Color.FromRgb(0xF1, 0xF5, 0xF9);

    public static readonly FontFamily Font = new("Segoe UI Variable Display, Segoe UI");

    public static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    public static readonly Brush AccentGradient = Frozen(new LinearGradientBrush(Accent, Violet, new Point(0, 0), new Point(1, 1)));

    public static ImageSource? Logo { get; } = LoadLogo();

    private static ImageSource? LoadLogo()
    {
        try
        {
            using var stream = typeof(FoldTheme).Assembly.GetManifestResourceStream("FoldBridge.Windows.Ui.Logo.png");
            if (stream is null) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
