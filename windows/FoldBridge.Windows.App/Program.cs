using System.Threading;

namespace FoldBridge.Windows.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        if (arguments.Length == 2 && arguments[0] == "--render-settings")
        {
            try
            {
                SettingsPreview.Render(arguments[1]);
            }
            catch (Exception error)
            {
                // A windowless app has no console; leave the failure where CI collects it.
                System.IO.Directory.CreateDirectory(arguments[1]);
                System.IO.File.WriteAllText(System.IO.Path.Combine(arguments[1], "render-error.txt"), error.ToString());
                Environment.ExitCode = 3;
            }
            return;
        }

        using var singleInstance = new Mutex(
            initiallyOwned: true,
            name: "Local\\FoldBridge.Windows.App",
            createdNew: out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "FoldBridge is already running. Open it from the notification area near the Windows clock.",
                "FoldBridge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        DiagnosticLog.StartSession(Application.ProductVersion);
        Application.ApplicationExit += (_, _) => WindowsCursorGate.ForceSystemRelease();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => WindowsCursorGate.ForceSystemRelease();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) => ShowFatalError(eventArgs.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            ShowFatalError(eventArgs.ExceptionObject as Exception);
        Application.Run(new FoldBridgeApplicationContext());
    }

    private static void ShowFatalError(Exception? error)
    {
        WindowsCursorGate.ForceSystemRelease();
        MessageBox.Show(
            error?.Message ?? "FoldBridge stopped because of an unexpected error.",
            "FoldBridge error",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}
