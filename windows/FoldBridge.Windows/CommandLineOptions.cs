namespace FoldBridge.Windows;

internal sealed record CommandLineOptions(
    string? AdbPath,
    string? DeviceSerial,
    bool Once,
    bool PointerDemo,
    bool EdgeHandoff,
    bool ConfigureLayout,
    bool ListDisplays,
    string? DisplaySelector,
    HandoffEdge? HandoffEdge,
    bool ShowHelp)
{
    public static CommandLineOptions Parse(string[] args)
    {
        string? adbPath = null;
        string? serial = null;
        var once = false;
        var pointerDemo = false;
        var edgeHandoff = false;
        var configureLayout = false;
        var listDisplays = false;
        string? displaySelector = null;
        HandoffEdge? handoffEdge = null;
        var showHelp = false;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--adb":
                    adbPath = NextValue(args, ref index, "--adb");
                    break;
                case "--serial":
                    serial = NextValue(args, ref index, "--serial");
                    break;
                case "--once":
                    once = true;
                    break;
                case "--pointer-demo":
                    pointerDemo = true;
                    break;
                case "--edge-handoff":
                    edgeHandoff = true;
                    break;
                case "--configure":
                    configureLayout = true;
                    break;
                case "--list-displays":
                    listDisplays = true;
                    break;
                case "--display":
                    displaySelector = NextValue(args, ref index, "--display");
                    break;
                case "--edge":
                    var edgeValue = NextValue(args, ref index, "--edge");
                    if (!HandoffEdgeExtensions.TryParse(edgeValue, out var parsedEdge))
                    {
                        throw new ArgumentException(
                            "--edge must be left, right, top, or bottom");
                    }
                    handoffEdge = parsedEdge;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    showHelp = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument: {args[index]}");
            }
        }

        var selectedModes = (once ? 1 : 0) + (pointerDemo ? 1 : 0) + (edgeHandoff ? 1 : 0);
        if (selectedModes > 1)
        {
            throw new ArgumentException("Use only one of --once, --pointer-demo, or --edge-handoff");
        }

        if (selectedModes == 0 && !showHelp)
        {
            edgeHandoff = true;
        }

        return new CommandLineOptions(
            adbPath,
            serial,
            once,
            pointerDemo,
            edgeHandoff,
            configureLayout,
            listDisplays,
            displaySelector,
            handoffEdge,
            showHelp);
    }

    public static void PrintHelp()
    {
        Console.WriteLine("FoldBridge.Windows transport proof");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  FoldBridge.Windows [--adb <path>] [--serial <device>] [mode]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --adb <path>       Path to adb.exe when it is not on PATH");
        Console.WriteLine("  --serial <device>  Select a device when more than one is authorized");
        Console.WriteLine("  --once             Perform one heartbeat and exit cleanly");
        Console.WriteLine("  --pointer-demo     Move the Android pointer in a visible test pattern, then exit");
        Console.WriteLine("  --edge-handoff     Run live Windows <-> Fold edge handoff (default)");
        Console.WriteLine("  --configure        Choose and save the display and Fold position interactively");
        Console.WriteLine("  --list-displays    List connected Windows displays and exit");
        Console.WriteLine("  --display <n|id>   Select a display number or device name and save it");
        Console.WriteLine("  --edge <position>  Place the Fold left, right, top, or bottom and save it");
    }

    private static string NextValue(string[] args, ref int index, string option)
    {
        index++;
        if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
        {
            throw new ArgumentException($"{option} requires a value");
        }

        return args[index];
    }
}
