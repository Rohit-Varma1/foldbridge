using System.IO;
using System.Diagnostics;
using System.Windows.Forms.Integration;
using FoldBridge.Windows.Ui;

namespace FoldBridge.Windows.App;

internal sealed class FoldBridgeApplicationContext : ApplicationContext
{
    private readonly FoldBridgeConnectionController _controller = new();
    private readonly SettingsWindow _settingsForm = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayStatus;
    private readonly ToolStripMenuItem _startItem;
    private readonly ToolStripMenuItem _stopItem;
    private readonly EmergencyStopHotKey _emergencyStopHotKey;
    private readonly WindowsEdgeDestinationOverlay _edgeDestinationOverlay = new();
    private HandoffConfiguration? _edgeHintConfiguration;
    private bool _edgeHintsShown;
    private bool _exiting;
    private int _emergencyStopRunning;

    public FoldBridgeApplicationContext()
    {
        _trayStatus = new ToolStripMenuItem("Stopped") { Enabled = false };
        _startItem = new ToolStripMenuItem("Start FoldBridge", null, (_, _) => StartFromSettings());
        _stopItem = new ToolStripMenuItem("Stop", null, async (_, _) => await StopAsync())
        {
            Enabled = false,
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_trayStatus);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startItem);
        menu.Items.Add(_stopItem);
        menu.Items.Add(new ToolStripMenuItem("Settings...", null, (_, _) => ShowSettings()));
        menu.Items.Add(new ToolStripMenuItem("Open diagnostic log", null, (_, _) => OpenDiagnosticLog()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, async (_, _) => await ExitAsync()));

        _trayIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = FoldBridgeBrand.AppIcon,
            Text = "FoldBridge — Stopped",
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => ShowSettings();
        _emergencyStopHotKey = new EmergencyStopHotKey(RequestEmergencyStop);
        // The WPF settings window runs on this WinForms message loop; route its keyboard input.
        ElementHost.EnableModelessKeyboardInterop(_settingsForm);

        _settingsForm.StartRequested += Start;
        _settingsForm.StopRequested += async () => await StopAsync();
        _settingsForm.InputSpeedsChanged += ApplyInputSpeeds;
        _settingsForm.WindowsLabelBrightnessChanged += ApplyWindowsLabelBrightness;
        _settingsForm.HiddenToTray += ShowTrayHint;
        _controller.StatusChanged += OnStatusChanged;
        _controller.ClipboardNotice += OnClipboardNotice;
        _settingsForm.SetStatus(
            new FoldBridgeConnectionStatus(
                FoldBridgeConnectionState.Stopped,
                "Ready",
                "Choose your display and Fold position, then press Start."));
        _settingsForm.Show();
    }

    private void StartFromSettings()
    {
        ShowSettings();
        _settingsForm.StartCurrentConfiguration();
    }

    private void Start(
        HandoffConfiguration configuration,
        string? adbPath,
        FoldBridgeConnectionOptions connectionOptions)
    {
        HandoffConfigurationStore.SaveLayout(configuration);
        HandoffConfigurationStore.SaveAdbPath(adbPath);
        HandoffConfigurationStore.SaveConnectionOptions(connectionOptions);
        // The hints wait for the phone to connect; ApplyStatus shows them on Active.
        HideEdgeHints();
        if (_controller.Start(configuration, adbPath, connectionOptions))
        {
            _edgeHintConfiguration = configuration;
        }
    }

    private void ApplyInputSpeeds(int pointerSpeedPercent, int scrollSpeedPercent)
    {
        HandoffConfigurationStore.SaveInputSpeeds(pointerSpeedPercent, scrollSpeedPercent);
        _controller.UpdateInputSpeeds(pointerSpeedPercent, scrollSpeedPercent);
    }

    private void ApplyWindowsLabelBrightness(int brightnessPercent)
    {
        HandoffConfigurationStore.SaveWindowsLabelBrightness(brightnessPercent);
        _edgeDestinationOverlay.SetBrightnessPercent(brightnessPercent);
    }

    private async Task StopAsync()
    {
        _edgeHintConfiguration = null;
        HideEdgeHints();
        var stopped = await _controller.StopAsync();
        if (!stopped)
        {
            ApplyStatus(
                new FoldBridgeConnectionStatus(
                    FoldBridgeConnectionState.Error,
                    "FoldBridge safety stop",
                    "Windows input was released. FoldBridge is closing because background cleanup did not finish."));
            CloseApplication();
        }
    }

    private async void RequestEmergencyStop()
    {
        if (Interlocked.Exchange(ref _emergencyStopRunning, 1) == 1) return;
        try
        {
            await StopAsync();
        }
        finally
        {
            Interlocked.Exchange(ref _emergencyStopRunning, 0);
        }
    }

    private void OnStatusChanged(FoldBridgeConnectionStatus status)
    {
        if (_exiting) return;
        if (!_settingsForm.Dispatcher.CheckAccess())
        {
            _settingsForm.Dispatcher.BeginInvoke(() => ApplyStatus(status));
        }
        else
        {
            ApplyStatus(status);
        }
    }

    private void ApplyStatus(FoldBridgeConnectionStatus status)
    {
        _settingsForm.SetStatus(status);
        _trayStatus.Text = status.Summary;
        var running = status.State is FoldBridgeConnectionState.Connecting or
            FoldBridgeConnectionState.Reconnecting or
            FoldBridgeConnectionState.Active;
        if (!running) _edgeHintConfiguration = null;
        UpdateEdgeHints(status.State);
        _startItem.Enabled = !running;
        _stopItem.Enabled = running;
        var trayText = $"FoldBridge — {status.Summary}";
        _trayIcon.Text = trayText.Length <= 63 ? trayText : trayText[..63];
    }

    /// <summary>The Windows edge hints show only while the phone is connected.</summary>
    private void UpdateEdgeHints(FoldBridgeConnectionState state)
    {
        if (EdgeDestinationLabels.ShowsPhoneHints(state) && _edgeHintConfiguration is { } configuration)
        {
            if (_edgeHintsShown) return;
            _edgeDestinationOverlay.Show(configuration);
            _edgeHintsShown = true;
        }
        else
        {
            HideEdgeHints();
        }
    }

    private void HideEdgeHints()
    {
        if (!_edgeHintsShown) return;
        _edgeDestinationOverlay.Hide();
        _edgeHintsShown = false;
    }

    private void OnClipboardNotice(FoldBridgeClipboardNotice notice)
    {
        if (_exiting) return;
        if (!_settingsForm.Dispatcher.CheckAccess())
        {
            _settingsForm.Dispatcher.BeginInvoke(() => ShowClipboardNotice(notice));
        }
        else
        {
            ShowClipboardNotice(notice);
        }
    }

    private void ShowClipboardNotice(FoldBridgeClipboardNotice notice)
    {
        _settingsForm.ShowNotice(notice);
        _trayIcon.ShowBalloonTip(
            3500,
            notice.Summary,
            notice.Detail,
            ToolTipIcon.Warning);
    }

    private void ShowSettings()
    {
        if (!_settingsForm.IsVisible) _settingsForm.Show();
        if (_settingsForm.WindowState == System.Windows.WindowState.Minimized)
        {
            _settingsForm.WindowState = System.Windows.WindowState.Normal;
        }
        _settingsForm.Activate();
    }

    private void ShowTrayHint()
    {
        _trayIcon.ShowBalloonTip(
            2500,
            "FoldBridge is still running",
            "Right-click the FoldBridge icon near the clock for Settings, Start, Stop, or Exit.",
            ToolTipIcon.Info);
    }

    private static void OpenDiagnosticLog()
    {
        if (!File.Exists(DiagnosticLog.FilePath))
        {
            DiagnosticLog.Write("session", "log_opened_before_first_event");
        }
        Process.Start(
            new ProcessStartInfo
            {
                FileName = DiagnosticLog.FilePath,
                UseShellExecute = true,
            });
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _edgeDestinationOverlay.Hide();
        await _controller.StopAsync();
        CloseApplication();
    }

    private void CloseApplication()
    {
        if (!_exiting) _exiting = true;
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _emergencyStopHotKey.Dispose();
        _edgeDestinationOverlay.Dispose();
        _controller.Dispose();
        _settingsForm.AllowClose();
        _settingsForm.Close();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _trayIcon.Dispose();
            _emergencyStopHotKey.Dispose();
            _edgeDestinationOverlay.Dispose();
            _controller.Dispose();
            _settingsForm.AllowClose();
            _settingsForm.Close();
        }
        base.Dispose(disposing);
    }
}
