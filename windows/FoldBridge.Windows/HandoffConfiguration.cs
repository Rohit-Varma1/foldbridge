using System.Text.Json;

namespace FoldBridge.Windows;

internal sealed record WindowsDisplay(
    string DeviceName,
    ScreenRect Bounds,
    bool IsPrimary)
{
    public string Description =>
        $"{DeviceName} — {Bounds.Width}x{Bounds.Height} at " +
        $"({Bounds.Left},{Bounds.Top}){(IsPrimary ? " [primary]" : string.Empty)}";
}

internal sealed record HandoffConfiguration(
    WindowsDisplay Display,
    HandoffEdge WindowsEdge,
    WindowsDisplay? BridgeDisplay = null,
    int ScrollSpeedPercent = 60,
    int PointerSpeedPercent = 100,
    int WindowsLabelBrightnessPercent = 44)
{
    public const int DefaultScrollSpeedPercent = 60;
    public const int DefaultPointerSpeedPercent = 100;
    public const int DefaultWindowsLabelBrightnessPercent = 44;

    public int EffectiveScrollSpeedPercent => NormalizeScrollSpeedPercent(ScrollSpeedPercent);
    public int EffectivePointerSpeedPercent => NormalizePointerSpeedPercent(PointerSpeedPercent);
    public int EffectiveWindowsLabelBrightnessPercent =>
        NormalizeWindowsLabelBrightnessPercent(WindowsLabelBrightnessPercent);

    public HandoffEdge AndroidEntryEdge => WindowsEdge.Opposite();

    public IReadOnlyList<HandoffRoute> Routes => BridgeDisplay is null
        ? new[] { new HandoffRoute(Display, WindowsEdge, AndroidEntryEdge) }
        : new[]
        {
            new HandoffRoute(Display, WindowsEdge, AndroidEntryEdge),
            new HandoffRoute(BridgeDisplay, WindowsEdge.Opposite(), WindowsEdge),
        };

    public static int NormalizeScrollSpeedPercent(int value) => Math.Clamp(value, 40, 100);

    public static int NormalizePointerSpeedPercent(int value) => Math.Clamp(value, 100, 200);

    public static int NormalizeWindowsLabelBrightnessPercent(int value) => Math.Clamp(value, 20, 100);
}

internal sealed record HandoffRoute(
    WindowsDisplay Display,
    HandoffEdge WindowsEdge,
    HandoffEdge AndroidEdge);

internal static class HandoffConfigurationStore
{
    private const string SettingsFileName = "settings.json";

    public static HandoffConfiguration Resolve(
        IReadOnlyList<WindowsDisplay> displays,
        CommandLineOptions options)
    {
        if (displays.Count == 0)
        {
            throw new InvalidOperationException("Windows reported no connected displays");
        }

        var saved = LoadLayout(displays);
        if (options.ConfigureLayout)
        {
            var configured = ConfigureInteractively(displays, saved);
            SaveLayout(configured);
            return configured;
        }

        var display = options.DisplaySelector is not null
            ? SelectDisplay(displays, options.DisplaySelector)
            : saved?.Display ?? DefaultDisplay(displays);
        var edge = options.HandoffEdge is { } requestedEdge
            ? requestedEdge
            : saved?.WindowsEdge ?? HandoffEdge.Right;
        var resolved = new HandoffConfiguration(
            display,
            edge,
            FindBridgeNeighbor(displays, display, edge),
            saved?.EffectiveScrollSpeedPercent ?? HandoffConfiguration.DefaultScrollSpeedPercent,
            saved?.EffectivePointerSpeedPercent ?? HandoffConfiguration.DefaultPointerSpeedPercent,
            saved?.EffectiveWindowsLabelBrightnessPercent ??
                HandoffConfiguration.DefaultWindowsLabelBrightnessPercent);

        if (saved is null || options.DisplaySelector is not null || options.HandoffEdge is not null)
        {
            SaveLayout(resolved);
        }

        return resolved;
    }

    public static void PrintDisplays(IReadOnlyList<WindowsDisplay> displays)
    {
        if (displays.Count == 0)
        {
            Console.WriteLine("No Windows displays found");
            return;
        }

        Console.WriteLine("Detected Windows displays:");
        for (var index = 0; index < displays.Count; index++)
        {
            Console.WriteLine($"  {index + 1}. {displays[index].Description}");
        }
    }

    internal static WindowsDisplay SelectDisplay(
        IReadOnlyList<WindowsDisplay> displays,
        string selector)
    {
        if (int.TryParse(selector, out var number) && number >= 1 && number <= displays.Count)
        {
            return displays[number - 1];
        }

        return displays.FirstOrDefault(
                display => string.Equals(
                    display.DeviceName,
                    selector,
                    StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"Display '{selector}' was not found. Use --list-displays to see valid choices.");
    }

    internal static WindowsDisplay DefaultDisplay(IReadOnlyList<WindowsDisplay> displays) =>
        displays
            .OrderByDescending(display => display.Bounds.Right)
            .ThenBy(display => display.Bounds.Top)
            .First();

    internal static HandoffConfiguration LoadOrDefault(
        IReadOnlyList<WindowsDisplay> displays)
    {
        if (displays.Count == 0)
        {
            throw new InvalidOperationException("Windows reported no connected displays");
        }
        var saved = LoadLayout(displays);
        if (saved is not null) return saved;
        var settings = ReadSettings();
        var display = DefaultDisplay(displays);
        const HandoffEdge edge = HandoffEdge.Right;
        return new HandoffConfiguration(
            display,
            edge,
            FindBridgeNeighbor(displays, display, edge),
            HandoffConfiguration.NormalizeScrollSpeedPercent(
                settings?.ScrollSpeedPercent ?? HandoffConfiguration.DefaultScrollSpeedPercent),
            HandoffConfiguration.NormalizePointerSpeedPercent(
                settings?.PointerSpeedPercent ?? HandoffConfiguration.DefaultPointerSpeedPercent),
            HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(
                settings?.WindowsLabelBrightnessPercent ??
                    HandoffConfiguration.DefaultWindowsLabelBrightnessPercent));
    }

    internal static string? LoadAdbPath() => ReadSettings()?.AdbPath;

    internal static FoldBridgeConnectionOptions LoadConnectionOptions()
    {
        var settings = ReadSettings();
        var mode = string.Equals(
            settings?.ConnectionMode,
            "wireless",
            StringComparison.OrdinalIgnoreCase)
            ? FoldBridgeConnectionMode.WirelessAdb
            : FoldBridgeConnectionMode.Usb;
        return new FoldBridgeConnectionOptions(
            mode,
            settings?.WirelessEndpoint,
            string.IsNullOrWhiteSpace(settings?.DeviceSerial) ? null : settings.DeviceSerial);
    }

    internal static void SaveAdbPath(string? adbPath)
    {
        var current = ReadSettings();
        WriteSettings(
            new PersistedSettings(
                current?.DisplayDeviceName,
                current?.WindowsEdge,
                current?.BridgeDisplayDeviceName,
                string.IsNullOrWhiteSpace(adbPath) ? null : adbPath.Trim(),
                current?.ScrollSpeedPercent,
                current?.PointerSpeedPercent,
                current?.ConnectionMode,
                current?.WirelessEndpoint,
                current?.WindowsLabelBrightnessPercent,
                current?.DeviceSerial));
    }

    internal static void SaveConnectionOptions(FoldBridgeConnectionOptions options)
    {
        var current = ReadSettings();
        WriteSettings(
            new PersistedSettings(
                current?.DisplayDeviceName,
                current?.WindowsEdge,
                current?.BridgeDisplayDeviceName,
                current?.AdbPath,
                current?.ScrollSpeedPercent,
                current?.PointerSpeedPercent,
                options.Mode == FoldBridgeConnectionMode.WirelessAdb ? "wireless" : "usb",
                string.IsNullOrWhiteSpace(options.WirelessEndpoint)
                    ? null
                    : options.WirelessEndpoint.Trim(),
                current?.WindowsLabelBrightnessPercent,
                string.IsNullOrWhiteSpace(options.DeviceSerial) ? null : options.DeviceSerial));
    }

    private static HandoffConfiguration ConfigureInteractively(
        IReadOnlyList<WindowsDisplay> displays,
        HandoffConfiguration? current)
    {
        if (Console.IsInputRedirected)
        {
            throw new InvalidOperationException(
                "--configure requires an interactive PowerShell or Command Prompt window");
        }

        PrintDisplays(displays);
        var defaultDisplay = current?.Display ?? DefaultDisplay(displays);
        var defaultDisplayNumber = displays.IndexOf(defaultDisplay) + 1;
        Console.Write($"Display touching the Fold [{defaultDisplayNumber}]: ");
        var displayInput = Console.ReadLine();
        var display = string.IsNullOrWhiteSpace(displayInput)
            ? defaultDisplay
            : SelectDisplay(displays, displayInput);

        var defaultEdge = current?.WindowsEdge ?? HandoffEdge.Right;
        Console.Write(
            "Fold position — left, right, top, or bottom " +
            $"[{defaultEdge.ToWireName()}]: ");
        var edgeInput = Console.ReadLine();
        var edge = string.IsNullOrWhiteSpace(edgeInput)
            ? defaultEdge
            : HandoffEdgeExtensions.TryParse(edgeInput, out var parsed)
                ? parsed
                : throw new ArgumentException(
                    "Fold position must be left, right, top, or bottom");

        return new HandoffConfiguration(
            display,
            edge,
            FindBridgeNeighbor(displays, display, edge),
            current?.EffectiveScrollSpeedPercent ?? HandoffConfiguration.DefaultScrollSpeedPercent,
            current?.EffectivePointerSpeedPercent ?? HandoffConfiguration.DefaultPointerSpeedPercent,
            current?.EffectiveWindowsLabelBrightnessPercent ??
                HandoffConfiguration.DefaultWindowsLabelBrightnessPercent);
    }

    private static HandoffConfiguration? LoadLayout(IReadOnlyList<WindowsDisplay> displays)
    {
        var settings = ReadSettings();
        if (
            settings?.DisplayDeviceName is null ||
            !HandoffEdgeExtensions.TryParse(settings.WindowsEdge, out var edge)
        ) return null;

        var display = displays.FirstOrDefault(
            candidate => string.Equals(
                candidate.DeviceName,
                settings.DisplayDeviceName,
                StringComparison.OrdinalIgnoreCase));
        if (display is null) return null;
        var bridgeDisplay = settings.BridgeDisplayDeviceName is null
            ? null
            : displays.FirstOrDefault(
                candidate => string.Equals(
                    candidate.DeviceName,
                    settings.BridgeDisplayDeviceName,
                    StringComparison.OrdinalIgnoreCase));
        bridgeDisplay ??= FindBridgeNeighbor(displays, display, edge);
        var scrollSpeedPercent = HandoffConfiguration.NormalizeScrollSpeedPercent(
            settings.ScrollSpeedPercent ?? HandoffConfiguration.DefaultScrollSpeedPercent);
        var pointerSpeedPercent = HandoffConfiguration.NormalizePointerSpeedPercent(
            settings.PointerSpeedPercent ?? HandoffConfiguration.DefaultPointerSpeedPercent);
        var windowsLabelBrightnessPercent =
            HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(
                settings.WindowsLabelBrightnessPercent ??
                    HandoffConfiguration.DefaultWindowsLabelBrightnessPercent);
        return new HandoffConfiguration(
            display,
            edge,
            bridgeDisplay,
            scrollSpeedPercent,
            pointerSpeedPercent,
            windowsLabelBrightnessPercent);
    }

    internal static void SaveLayout(HandoffConfiguration configuration)
    {
        var current = ReadSettings();
        WriteSettings(new PersistedSettings(
            configuration.Display.DeviceName,
            configuration.WindowsEdge.ToWireName(),
            configuration.BridgeDisplay?.DeviceName,
            current?.AdbPath,
            configuration.EffectiveScrollSpeedPercent,
            configuration.EffectivePointerSpeedPercent,
            current?.ConnectionMode,
            current?.WirelessEndpoint,
            configuration.EffectiveWindowsLabelBrightnessPercent,
            current?.DeviceSerial));
    }

    internal static void SaveInputSpeeds(int pointerSpeedPercent, int scrollSpeedPercent)
    {
        var current = ReadSettings();
        WriteSettings(new PersistedSettings(
            current?.DisplayDeviceName,
            current?.WindowsEdge,
            current?.BridgeDisplayDeviceName,
            current?.AdbPath,
            HandoffConfiguration.NormalizeScrollSpeedPercent(scrollSpeedPercent),
            HandoffConfiguration.NormalizePointerSpeedPercent(pointerSpeedPercent),
            current?.ConnectionMode,
            current?.WirelessEndpoint,
            current?.WindowsLabelBrightnessPercent,
            current?.DeviceSerial));
    }

    internal static void SaveWindowsLabelBrightness(int brightnessPercent)
    {
        var current = ReadSettings();
        WriteSettings(new PersistedSettings(
            current?.DisplayDeviceName,
            current?.WindowsEdge,
            current?.BridgeDisplayDeviceName,
            current?.AdbPath,
            current?.ScrollSpeedPercent,
            current?.PointerSpeedPercent,
            current?.ConnectionMode,
            current?.WirelessEndpoint,
            HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(brightnessPercent),
            current?.DeviceSerial));
    }

    internal static WindowsDisplay? FindBridgeNeighbor(
        IReadOnlyList<WindowsDisplay> displays,
        WindowsDisplay selected,
        HandoffEdge edge)
    {
        return displays
            .Where(candidate => !string.Equals(
                candidate.DeviceName,
                selected.DeviceName,
                StringComparison.OrdinalIgnoreCase))
            .Select(candidate => new
            {
                Display = candidate,
                Gap = DirectionalGap(selected.Bounds, candidate.Bounds, edge),
                Overlap = OrthogonalOverlap(selected.Bounds, candidate.Bounds, edge),
            })
            .Where(candidate => candidate.Gap >= 0 && candidate.Overlap > 0)
            .OrderBy(candidate => candidate.Gap)
            .ThenByDescending(candidate => candidate.Overlap)
            .Select(candidate => candidate.Display)
            .FirstOrDefault();
    }

    private static int DirectionalGap(ScreenRect selected, ScreenRect candidate, HandoffEdge edge) =>
        edge switch
        {
            HandoffEdge.Left => selected.Left - candidate.Right,
            HandoffEdge.Right => candidate.Left - selected.Right,
            HandoffEdge.Top => selected.Top - candidate.Bottom,
            HandoffEdge.Bottom => candidate.Top - selected.Bottom,
            _ => -1,
        };

    private static int OrthogonalOverlap(
        ScreenRect selected,
        ScreenRect candidate,
        HandoffEdge edge) => edge is HandoffEdge.Left or HandoffEdge.Right
            ? Math.Max(0, Math.Min(selected.Bottom, candidate.Bottom) - Math.Max(selected.Top, candidate.Top))
            : Math.Max(0, Math.Min(selected.Right, candidate.Right) - Math.Max(selected.Left, candidate.Left));

    private static PersistedSettings? ReadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            return JsonSerializer.Deserialize<PersistedSettings>(File.ReadAllText(SettingsPath));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteSettings(PersistedSettings settings)
    {
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            SettingsPath,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FoldBridge",
        SettingsFileName);

    private sealed record PersistedSettings(
        string? DisplayDeviceName,
        string? WindowsEdge,
        string? BridgeDisplayDeviceName = null,
        string? AdbPath = null,
        int? ScrollSpeedPercent = null,
        int? PointerSpeedPercent = null,
        string? ConnectionMode = null,
        string? WirelessEndpoint = null,
        int? WindowsLabelBrightnessPercent = null,
        string? DeviceSerial = null);

    private static int IndexOf<T>(this IReadOnlyList<T> items, T value)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (EqualityComparer<T>.Default.Equals(items[index], value)) return index;
        }
        return -1;
    }
}
