using System.IO;
using FoldBridge.Windows.Ui;

namespace FoldBridge.Windows.App;

/// <summary>
/// `FoldBridge-Windows.exe --render-settings DIR` renders the settings window in sample states
/// to PNG files, so the design can be reviewed from CI without a Windows desktop session.
/// </summary>
internal static class SettingsPreview
{
    public static void Render(string directory)
    {
        Directory.CreateDirectory(directory);
        var laptop = new WindowsDisplay("\\\\.\\DISPLAY1", new ScreenRect(0, 0, 1920, 1200), true);
        var monitor = new WindowsDisplay("\\\\.\\DISPLAY2", new ScreenRect(1920, -240, 4480, 1200), false);

        // Several phones, as on a desk with a Pixel on Wi-Fi, a Fold on USB and an emulator.
        IReadOnlyList<AdbDevice> phones =
        [
            new("100.64.0.10:5555", "device", "product:grizzly model:Pixel_11_Pro device:grizzly transport_id:38"),
            new("R5CX10ABCDE", "device", "product:q8 model:SM_F971U1 device:q8 transport_id:12"),
            new("100.64.0.11:39669", "device", "product:CPH2797 model:CPH2797 device:OP5E8BL1 transport_id:4"),
            new("emulator-5556", "unauthorized", "transport_id:51"),
        ];

        SettingsWindow.RenderPreview(
            Path.Combine(directory, "settings-phone-list.png"),
            new SettingsWindow.PreviewState(
                [laptop],
                HandoffEdge.Right,
                new FoldBridgeConnectionStatus(
                    FoldBridgeConnectionState.Stopped,
                    "Ready",
                    "Choose your display and phone position, then press Start."),
                FoldBridgeConnectionMode.WirelessAdb,
                Devices: phones,
                DeviceSerial: "100.64.0.10:5555"));

        SettingsWindow.RenderPreview(
            Path.Combine(directory, "settings-phone-missing.png"),
            new SettingsWindow.PreviewState(
                [laptop],
                HandoffEdge.Right,
                new FoldBridgeConnectionStatus(
                    FoldBridgeConnectionState.Reconnecting,
                    "Waiting for phone",
                    "ADB device '100.64.0.10:5555' was not found. Next check in 5s."),
                FoldBridgeConnectionMode.WirelessAdb,
                Devices: [phones[1]],
                DeviceSerial: "100.64.0.10:5555"));

        SettingsWindow.RenderPreview(
            Path.Combine(directory, "settings-active-bridge.png"),
            new SettingsWindow.PreviewState(
                [laptop, monitor],
                HandoffEdge.Right,
                new FoldBridgeConnectionStatus(
                    FoldBridgeConnectionState.Active,
                    "FoldBridge is active",
                    "Pixel_11_Pro • \\\\.\\DISPLAY1 • USB • Fold on the right"),
                FoldBridgeConnectionMode.Usb));

        SettingsWindow.RenderPreview(
            Path.Combine(directory, "settings-stopped-top-wifi.png"),
            new SettingsWindow.PreviewState(
                [laptop],
                HandoffEdge.Top,
                new FoldBridgeConnectionStatus(
                    FoldBridgeConnectionState.Stopped,
                    "Ready",
                    "Choose your display and phone position, then press Start."),
                FoldBridgeConnectionMode.WirelessAdb));

        SettingsWindow.RenderPreview(
            Path.Combine(directory, "settings-maximized.png"),
            new SettingsWindow.PreviewState(
                [laptop, monitor],
                HandoffEdge.Left,
                new FoldBridgeConnectionStatus(
                    FoldBridgeConnectionState.Active,
                    "FoldBridge is active",
                    "Pixel_11_Pro • \\\\.\\DISPLAY1 • Wi-Fi • Fold on the left"),
                FoldBridgeConnectionMode.WirelessAdb),
            width: 1920,
            height: 1080);
        Console.WriteLine($"Rendered settings previews to {directory}");
    }
}
