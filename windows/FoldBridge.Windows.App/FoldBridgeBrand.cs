using System.Reflection;

namespace FoldBridge.Windows.App;

internal static class FoldBridgeBrand
{
    private static readonly Lazy<Icon> IconLoader = new(
        () => Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application);

    public static Icon AppIcon => IconLoader.Value;

    public static Image? LoadLogo()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "FoldBridge.Windows.App.Assets.FoldBridge-icon-256.png");
        if (stream is null) return null;
        using var source = Image.FromStream(stream);
        return new Bitmap(source);
    }
}
