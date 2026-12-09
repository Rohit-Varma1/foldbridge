namespace FoldBridge.Windows;

internal sealed class AndroidImeLease : IAsyncDisposable
{
    internal const string FoldBridgeIme =
        "com.rohitvarma.foldbridge.control/" +
        "com.rohitvarma.foldbridge.inputmethod.FoldBridgeInputMethodService";

    private readonly AdbCommandRunner _adb;
    private readonly string _serial;
    private readonly bool _autoSwitchAvailable;
    private string? _restoreIme;
    private string? _lastUserIme;
    private bool _ownsSelection;
    private bool _disposed;

    private AndroidImeLease(
        AdbCommandRunner adb,
        string serial,
        bool autoSwitchAvailable)
    {
        _adb = adb;
        _serial = serial;
        _autoSwitchAvailable = autoSwitchAvailable;
    }

    public static async Task<AndroidImeLease> TryCreateAsync(
        AdbCommandRunner adb,
        string serial,
        CancellationToken cancellationToken)
    {
        try
        {
            var enabled = await adb.RunAsync(
                DeviceShell(serial, "ime", "list", "-s"),
                cancellationToken);
            var available = enabled.ExitCode == 0 &&
                ContainsIme(enabled.StandardOutput, FoldBridgeIme);
            Console.WriteLine(
                available
                    ? "Keyboard handoff: ready — FoldBridge only while pointer is on the Fold"
                    : "Keyboard handoff: enable FoldBridge keyboard once in the Android app");
            return new AndroidImeLease(adb, serial, available);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.WriteLine($"Keyboard handoff: unavailable ({error.Message})");
            return new AndroidImeLease(adb, serial, autoSwitchAvailable: false);
        }
    }

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Always ask the phone: it hands its keyboard back by itself when this restore is late
        // or lost, so a remembered "already selected" can be stale.
        if (!_autoSwitchAvailable) return;

        KeyboardSwitch result;
        try
        {
            result = await SwitchAsync(
                $"case \"$c\" in ''|null|{Quote(FoldBridgeIme)}) ;; *) ime set {Quote(FoldBridgeIme)} >/dev/null 2>&1;; esac",
                cancellationToken);
        }
        catch
        {
            // The switch may have happened before the command failed. Restore the user's last
            // known keyboard if FoldBridge is now selected.
            if (_lastUserIme is not null)
            {
                _restoreIme = _lastUserIme;
                _ownsSelection = true;
                await RestoreAfterFailureAsync();
            }
            throw;
        }

        var currentIme = result.Before;
        if (string.IsNullOrWhiteSpace(currentIme))
        {
            Console.WriteLine("Keyboard: current Android keyboard unknown; auto-switch skipped");
            return;
        }
        if (string.Equals(currentIme, FoldBridgeIme, StringComparison.Ordinal))
        {
            Console.WriteLine("Keyboard: FoldBridge already selected");
            // Still selected from an earlier entry; keep the keyboard remembered then.
            if (_lastUserIme is not null)
            {
                _restoreIme ??= _lastUserIme;
                _ownsSelection = true;
            }
            return;
        }

        _restoreIme = currentIme;
        _lastUserIme = currentIme;
        _ownsSelection = true;
        if (string.Equals(result.After, FoldBridgeIme, StringComparison.Ordinal))
        {
            Console.WriteLine("Keyboard: FoldBridge selected for Fold control");
            return;
        }

        if (string.IsNullOrWhiteSpace(result.After))
        {
            await RestoreAfterFailureAsync();
            throw new InvalidOperationException("Android keyboard switch could not be verified");
        }

        Console.WriteLine("Keyboard: Android did not select FoldBridge; use Switch now in the app");
        _ownsSelection = false;
        _restoreIme = null;
    }

    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        if (!_ownsSelection || string.IsNullOrWhiteSpace(_restoreIme)) return;
        if (!IsSafeComponent(_restoreIme))
        {
            Console.WriteLine("Warning: the previous Android keyboard name is not restorable");
            _ownsSelection = false;
            _restoreIme = null;
            return;
        }

        var restoreIme = _restoreIme;
        var result = await SwitchAsync(
            $"if [ \"$c\" = {Quote(FoldBridgeIme)} ]; then ime set {Quote(restoreIme)} >/dev/null 2>&1; fi",
            cancellationToken);
        if (string.IsNullOrWhiteSpace(result.Before))
        {
            Console.WriteLine("Warning: current Android keyboard could not be verified; restore will retry");
            return;
        }
        if (!string.Equals(result.Before, FoldBridgeIme, StringComparison.Ordinal))
        {
            _ownsSelection = false;
            _restoreIme = null;
            return;
        }

        Console.WriteLine(
            string.Equals(result.After, restoreIme, StringComparison.Ordinal)
                ? "Keyboard: previous Android keyboard restored in Windows mode"
                : "Warning: Android did not restore the previous keyboard");
        if (string.Equals(result.After, restoreIme, StringComparison.Ordinal))
        {
            _ownsSelection = false;
            _restoreIme = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await RestoreAsync(timeout.Token);
        }
        catch (Exception error)
        {
            Console.WriteLine($"Warning: could not restore the previous Android keyboard ({error.Message})");
        }
        finally
        {
            _disposed = true;
        }
    }

    internal static bool ContainsIme(string output, string component) =>
        output
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(line => string.Equals(line, component, StringComparison.Ordinal));

    private async Task RestoreAfterFailureAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await RestoreAsync(timeout.Token);
        }
        catch (Exception error)
        {
            Console.WriteLine($"Warning: keyboard switch recovery failed ({error.Message})");
        }
    }

    /// <summary>
    /// Reads the selected keyboard into <c>$c</c>, runs <paramref name="switchCommand"/>, and
    /// reads it again, all in one device shell. Over a relayed wireless link every separate adb
    /// command costs several network round trips; three per switch took about two seconds.
    /// </summary>
    private async Task<KeyboardSwitch> SwitchAsync(
        string switchCommand,
        CancellationToken cancellationToken)
    {
        var result = await _adb.RunAsync(
            DeviceShell(
                _serial,
                "c=$(settings get secure default_input_method); " +
                switchCommand +
                "; echo \"before=$c\"; echo \"after=$(settings get secure default_input_method)\""),
            cancellationToken);
        return result.ExitCode == 0 ? ParseKeyboardSwitch(result.StandardOutput) : default;
    }

    internal static KeyboardSwitch ParseKeyboardSwitch(string output)
    {
        string? before = null, after = null;
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("before=", StringComparison.Ordinal)) before = ImeValue(line["before=".Length..]);
            if (line.StartsWith("after=", StringComparison.Ordinal)) after = ImeValue(line["after=".Length..]);
        }
        return new KeyboardSwitch(before, after);
    }

    private static string? ImeValue(string value) =>
        string.IsNullOrWhiteSpace(value) || value == "null" ? null : value;

    /// <summary>Keyboard components are package/class names; anything else is never sent to a shell.</summary>
    internal static bool IsSafeComponent(string component) =>
        component.Length > 0 &&
        component.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '/' or '_' or '$');

    private static string Quote(string component) =>
        IsSafeComponent(component)
            ? $"'{component}'"
            : throw new ArgumentException("Unsafe keyboard component", nameof(component));

    internal readonly record struct KeyboardSwitch(string? Before, string? After);

    private static string[] DeviceShell(string serial, params string[] arguments) =>
        new[] { "-s", serial, "shell" }.Concat(arguments).ToArray();
}
