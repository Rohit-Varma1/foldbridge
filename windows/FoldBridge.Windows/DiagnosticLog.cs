using System.Collections.Concurrent;
using System.Text;

namespace FoldBridge.Windows;

internal static class DiagnosticLog
{
    private const int MaximumQueuedLines = 4_096;
    private const long MaximumBytes = 2 * 1024 * 1024;

    // Callers include the low-level mouse and keyboard hook thread. Windows silently removes a
    // hook that responds too slowly, so callers only enqueue; one background thread writes.
    private static readonly BlockingCollection<string> Pending = new(MaximumQueuedLines);
    private static readonly object FlushSync = new();

    static DiagnosticLog()
    {
        new Thread(WriteLoop)
        {
            IsBackground = true,
            Name = "FoldBridge-DiagnosticLog",
            Priority = ThreadPriority.BelowNormal,
        }.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
    }

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FoldBridge",
        "diagnostics.log");

    public static void StartSession(string version)
    {
        Write("session", $"start version={version} pid={Environment.ProcessId}");
    }

    public static void Write(string area, string message)
    {
        try
        {
            var safeArea = OneLine(area);
            var safeMessage = OneLine(message);
            // Dropping a line when the queue is full is better than stalling input.
            Pending.TryAdd($"{DateTimeOffset.UtcNow:O} [{safeArea}] {safeMessage}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never interrupt mouse, keyboard, or clipboard control.
        }
    }

    /// <summary>Writes queued lines now; used at exit so the last lines are not lost.</summary>
    public static void Flush()
    {
        var lines = new StringBuilder();
        while (Pending.TryTake(out var line)) lines.Append(line);
        if (lines.Length > 0) Append(lines.ToString());
    }

    private static void WriteLoop()
    {
        var lines = new StringBuilder();
        foreach (var first in Pending.GetConsumingEnumerable())
        {
            lines.Clear().Append(first);
            while (lines.Length < 64 * 1024 && Pending.TryTake(out var next)) lines.Append(next);
            Append(lines.ToString());
        }
    }

    private static void Append(string text)
    {
        lock (FlushSync)
        {
            try
            {
                var directory = Path.GetDirectoryName(FilePath)
                    ?? throw new InvalidOperationException("Diagnostic path has no directory");
                Directory.CreateDirectory(directory);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaximumBytes)
                {
                    File.Move(FilePath, Path.ChangeExtension(FilePath, ".previous.log"), overwrite: true);
                }
                File.AppendAllText(FilePath, text);
            }
            catch
            {
                // Diagnostics must never interrupt mouse, keyboard, or clipboard control.
            }
        }
    }

    private static string OneLine(string value) =>
        value.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
