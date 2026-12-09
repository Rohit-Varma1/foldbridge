using System.Diagnostics;

namespace FoldBridge.Windows;

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal sealed class AdbCommandRunner(string adbPath)
{
    /// <summary>
    /// A server started with this variable negotiates delayed acks with the phone, so a
    /// forwarded stream keeps sending while earlier writes are in flight. Without it every
    /// write waits a network round trip, which clumps movement over Wi-Fi.
    /// </summary>
    internal const string BurstModeVariable = "ADB_BURST_MODE";

    public string AdbPath { get; } = adbPath;

    public async Task<ProcessResult> RunAsync(
        IEnumerable<string> arguments,
        CancellationToken cancellationToken,
        string? standardInput = null)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = AdbPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = standardInput is not null,
                CreateNoWindow = true,
            },
        };
        // Only takes effect when this command starts the ADB server.
        process.StartInfo.Environment[BurstModeVariable] = "1";

        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Could not start {AdbPath}");
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            throw new InvalidOperationException($"Could not run ADB at '{AdbPath}'", error);
        }

        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        if (standardInput is not null)
        {
            await process.StandardInput.WriteLineAsync(standardInput);
            process.StandardInput.Close();
        }
        using var cancellationRegistration = cancellationToken.Register(() => KillQuietly(process));

        await process.WaitForExitAsync(cancellationToken);
        return new ProcessResult(
            process.ExitCode,
            (await standardOutput).Trim(),
            (await standardError).Trim());
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between HasExited and Kill.
        }
    }
}
