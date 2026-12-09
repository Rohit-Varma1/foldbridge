using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace FoldBridge.Windows.Ui;

/// <summary>
/// FoldBridge settings in the dark-glass style shared with the Mac and Android apps. The
/// public surface matches the WinForms form it replaces, so the tray application, controller,
/// and input engine are unchanged.
/// </summary>
internal partial class SettingsWindow : Window
{
    private readonly DeskLayoutView _desk = new();
    private readonly StatusPill _status = new();
    private readonly PillPicker _edgePicker = new(
        [((int)HandoffEdge.Left, "Left"), ((int)HandoffEdge.Right, "Right"), ((int)HandoffEdge.Top, "Top"), ((int)HandoffEdge.Bottom, "Bottom")],
        "Phone position");
    private readonly PillPicker _connectionPicker = new(
        [((int)FoldBridgeConnectionMode.Usb, "USB cable"), ((int)FoldBridgeConnectionMode.WirelessAdb, "Wi-Fi")],
        "Connection");
    private readonly PillPicker _pointerPicker = new(
        [(100, "Normal"), (150, "Fast"), (200, "Very fast")], "Pointer speed");
    private readonly PillPicker _scrollPicker = new(
        [(40, "Gentle"), (60, "Slow"), (80, "Balanced"), (100, "Fast")], "Scroll speed");

    private IReadOnlyList<WindowsDisplay> _displays = [];
    private WindowsDisplay? _display;
    private HandoffEdge _edge = HandoffEdge.Right;
    private string? _adbPath;
    private IReadOnlyList<AdbDevice> _devices = [];
    private string? _deviceSerial;
    private string? _devicesError;
    private bool _refreshingDevices;
    private bool _running;
    private bool _allowClose;
    private bool _trayHintShown;
    private bool _loadingSettings;
    private FoldBridgeConnectionStatus _lastStatus = new(FoldBridgeConnectionState.Stopped, "Stopped", "FoldBridge is not controlling the phone.");
    private FoldBridgeClipboardNotice? _notice;
    private readonly bool _preview;

    public SettingsWindow() : this(preview: null)
    {
    }

    private SettingsWindow(PreviewState? preview)
    {
        Resources.MergedDictionaries.Add(new FoldTheme());
        InitializeComponent();
        _preview = preview is not null;
        Logo.Source = FoldTheme.Logo;
        StatusHost.Child = _status;
        DeskHost.Child = _desk;
        EdgePickerHost.Child = _edgePicker;
        ConnectionPickerHost.Child = _connectionPicker;
        PointerPickerHost.Child = _pointerPicker;
        ScrollPickerHost.Child = _scrollPicker;
        FooterText.Text = $"FoldBridge for Windows {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)} · " +
            "closing this window keeps FoldBridge running near the clock";
        BuildShortcuts();

        _desk.PlacementChosen += placement => ChooseLayout(placement.DeviceName, placement.Edge);
        _edgePicker.SelectionChanged += value => ChooseLayout(_display?.DeviceName, (HandoffEdge)value);
        _connectionPicker.SelectionChanged += _ => { ForgetPhoneOnOtherConnection(); UpdateConnectionControls(); SaveConnectionQuietly(); };
        _pointerPicker.SelectionChanged += _ => InputSpeedsChanged?.Invoke(_pointerPicker.SelectedValue, _scrollPicker.SelectedValue);
        _scrollPicker.SelectionChanged += _ => InputSpeedsChanged?.Invoke(_pointerPicker.SelectedValue, _scrollPicker.SelectedValue);
        BrightnessSlider.ValueChanged += (_, _) => OnBrightnessChanged();
        EndpointBox.LostKeyboardFocus += (_, _) => SaveConnectionQuietly();
        StartButton.Click += (_, _) => StartCurrentConfiguration();
        StopButton.Click += (_, _) => StopRequested?.Invoke();
        RefreshDisplaysButton.Click += (_, _) => RefreshDisplays();
        RefreshDevicesButton.Click += async (_, _) => await RefreshDevicesAsync();
        PairButton.Click += (_, _) => PairWirelessDevice();
        AdbChooseButton.Click += (_, _) => ChooseAdb();
        AdbAutomaticButton.Click += (_, _) => SetAdbPath(null);
        LogButton.Click += (_, _) => OpenDiagnosticLog();
        InputBindings.Add(new KeyBinding(new RelayCommand(StartCurrentConfiguration), Key.Enter, ModifierKeys.Control));

        if (preview is null)
        {
            SourceInitialized += (_, _) => OnSourceInitialized();
            Loaded += async (_, _) => { StartAmbientDrift(); await RefreshDevicesAsync(); };
            LoadSettings();
            RefreshDisplays();
        }
        else
        {
            ApplyPreview(preview);
        }
        SetStatus(_lastStatus);
    }

    public event Action<HandoffConfiguration, string?, FoldBridgeConnectionOptions>? StartRequested;
    public event Action? StopRequested;
    public event Action<int, int>? InputSpeedsChanged;
    public event Action<int>? WindowsLabelBrightnessChanged;
    public event Action? HiddenToTray;

    public void SetStatus(FoldBridgeConnectionStatus status)
    {
        _lastStatus = status;
        _running = status.State is FoldBridgeConnectionState.Connecting or
            FoldBridgeConnectionState.Reconnecting or
            FoldBridgeConnectionState.Active;
        _status.Set(status.State, status.Summary);
        _status.ToolTip = status.Detail;
        StartButton.Visibility = _running ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = _running ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = _displays.Count > 0;
        // Layout and connection are fixed while a session runs; speeds and brightness stay live.
        _desk.Interactive = !_running;
        _edgePicker.Interactive = !_running;
        RefreshDisplaysButton.IsEnabled = !_running;
        DeviceList.IsEnabled = !_running;
        DeviceList.Opacity = _running ? 0.6 : 1;
        AdbChooseButton.IsEnabled = !_running;
        AdbAutomaticButton.IsEnabled = !_running && _adbPath is not null;
        LockedText.Visibility = _running ? Visibility.Visible : Visibility.Collapsed;
        _desk.SetPhone(2.2, status.State == FoldBridgeConnectionState.Active);
        UpdateConnectionControls();
        UpdateNotice();
    }

    /// <summary>Shows a clipboard or safety notice from the session under the header.</summary>
    public void ShowNotice(FoldBridgeClipboardNotice notice)
    {
        _notice = notice;
        UpdateNotice();
    }

    public void StartCurrentConfiguration()
    {
        if (!TrySave(out var configuration, out var adbPath, out var connection)) return;
        _notice = null;
        StartRequested?.Invoke(configuration, adbPath, connection);
    }

    public void AllowClose() => _allowClose = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose && !_preview)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                HiddenToTray?.Invoke();
            }
            return;
        }
        base.OnClosing(e);
    }

    // MARK: Layout

    public void RefreshDisplays()
    {
        try
        {
            _displays = WindowsNative.GetDisplays();
            var saved = HandoffConfigurationStore.LoadOrDefault(_displays);
            _display = saved.Display;
            _edge = saved.WindowsEdge;
            _desk.SetDisplays(_displays, Wallpapers.Load(_displays));
            UpdateLayoutViews();
            StartButton.IsEnabled = _displays.Count > 0;
        }
        catch (Exception error)
        {
            SetStatus(new FoldBridgeConnectionStatus(FoldBridgeConnectionState.Error, "Display detection failed", error.Message));
        }
    }

    private void ChooseLayout(string? deviceName, HandoffEdge edge)
    {
        if (_running || deviceName is null) return;
        var display = _displays.FirstOrDefault(d => string.Equals(d.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
        if (display is null) return;
        _display = display;
        _edge = edge;
        UpdateLayoutViews();
        if (_preview) return;
        // The layout saves as soon as it changes, so the next Start uses it.
        HandoffConfigurationStore.SaveLayout(CurrentConfiguration());
        DiagnosticLog.Write("settings", $"finish=layout_changed;edge={edge.ToWireName()}");
    }

    private void UpdateLayoutViews()
    {
        if (_display is null)
        {
            _desk.SetPlacement(null, null);
            PositionText.Text = "Choose a display";
            BridgeChip.Visibility = Visibility.Collapsed;
            return;
        }
        var bridge = HandoffConfigurationStore.FindBridgeNeighbor(_displays, _display, _edge);
        _desk.SetPlacement(new DeskPlacement(_display.DeviceName, _edge), bridge?.DeviceName);
        _edgePicker.Select((int)_edge);
        PositionText.Text = $"Phone {DeskLayoutView.Describe(_edge)} {DisplayName(_display)}";
        BridgeChip.Visibility = bridge is null ? Visibility.Collapsed : Visibility.Visible;
        BridgeText.Text = bridge is null ? string.Empty : $"Bridges to {DisplayName(bridge)}";
    }

    private string DisplayName(WindowsDisplay display)
    {
        var index = _displays.ToList().FindIndex(d => string.Equals(d.DeviceName, display.DeviceName, StringComparison.OrdinalIgnoreCase));
        return display.IsPrimary ? $"Display {index + 1} (primary)" : $"Display {index + 1}";
    }

    private HandoffConfiguration CurrentConfiguration()
    {
        var display = _display ?? throw new InvalidOperationException("No display selected");
        return new HandoffConfiguration(
            display,
            _edge,
            HandoffConfigurationStore.FindBridgeNeighbor(_displays, display, _edge),
            _scrollPicker.SelectedValue,
            _pointerPicker.SelectedValue,
            (int)Math.Round(BrightnessSlider.Value));
    }

    // MARK: Settings

    private void LoadSettings()
    {
        _loadingSettings = true;
        try
        {
            var displays = WindowsNative.GetDisplays();
            var saved = HandoffConfigurationStore.LoadOrDefault(displays);
            _pointerPicker.Select(saved.EffectivePointerSpeedPercent, animate: false);
            _scrollPicker.Select(saved.EffectiveScrollSpeedPercent, animate: false);
            BrightnessSlider.Value = saved.EffectiveWindowsLabelBrightnessPercent;
            var connection = HandoffConfigurationStore.LoadConnectionOptions();
            _connectionPicker.Select((int)connection.Mode, animate: false);
            EndpointBox.Text = connection.WirelessEndpoint ?? string.Empty;
            _deviceSerial = connection.DeviceSerial;
            _adbPath = HandoffConfigurationStore.LoadAdbPath();
        }
        finally
        {
            _loadingSettings = false;
        }
        UpdateBrightnessPreview();
        UpdateAdbRow();
        UpdateConnectionControls();
        BuildDeviceRows();
    }

    private bool TrySave(out HandoffConfiguration configuration, out string? adbPath, out FoldBridgeConnectionOptions connection)
    {
        configuration = null!;
        adbPath = null;
        connection = FoldBridgeConnectionOptions.Usb;
        if (_display is null)
        {
            ShowWarning("Choose a Windows display first", "Drag the phone next to one of your displays.");
            return false;
        }
        if (!FoldBridgeConnectionOptions.TryNormalizeEndpoint(EndpointBox.Text, out var endpoint, out var endpointError))
        {
            ShowWarning("Check the wireless address", endpointError ?? "Use host:port, for example 192.168.1.20:37123.");
            return false;
        }
        if (_adbPath is not null && !File.Exists(_adbPath))
        {
            ShowWarning("adb.exe was not found", "The chosen adb.exe no longer exists. Choose it again or use Automatic.");
            return false;
        }

        configuration = CurrentConfiguration();
        adbPath = _adbPath;
        connection = new FoldBridgeConnectionOptions((FoldBridgeConnectionMode)_connectionPicker.SelectedValue, endpoint, _deviceSerial);
        HandoffConfigurationStore.SaveLayout(configuration);
        HandoffConfigurationStore.SaveAdbPath(adbPath);
        HandoffConfigurationStore.SaveConnectionOptions(connection);
        return true;
    }

    private void SaveConnectionQuietly()
    {
        if (_loadingSettings || _preview || _running) return;
        if (!FoldBridgeConnectionOptions.TryNormalizeEndpoint(EndpointBox.Text, out var endpoint, out _)) return;
        HandoffConfigurationStore.SaveConnectionOptions(
            new FoldBridgeConnectionOptions((FoldBridgeConnectionMode)_connectionPicker.SelectedValue, endpoint, _deviceSerial));
    }

    // MARK: Phone

    /// <summary>Lists the phones ADB can see, like the Mac app's Phone card.</summary>
    private async Task RefreshDevicesAsync()
    {
        if (_preview || _refreshingDevices) return;
        _refreshingDevices = true;
        RefreshDevicesButton.IsEnabled = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var adb = await AdbConnectionTools.FindAsync(_adbPath, timeout.Token);
            _devices = await AdbDeviceDiscovery.ListAsync(adb, timeout.Token);
            _devicesError = null;
        }
        catch (Exception error)
        {
            _devices = [];
            _devicesError = "ADB could not list phones. Check adb.exe under Advanced, then Refresh.";
            DiagnosticLog.Write("settings", $"finish=device_list_failed;errorType={error.GetType().Name}");
        }
        finally
        {
            _refreshingDevices = false;
            RefreshDevicesButton.IsEnabled = true;
        }
        BuildDeviceRows();
    }

    private void ChooseDevice(string? serial)
    {
        if (_running || _preview) return;
        _deviceSerial = serial;
        if (serial is not null)
        {
            // The chosen phone decides USB or Wi-Fi.
            var mode = AdbDeviceDiscovery.IsWirelessSerial(serial)
                ? FoldBridgeConnectionMode.WirelessAdb
                : FoldBridgeConnectionMode.Usb;
            if (_connectionPicker.SelectedValue != (int)mode) _connectionPicker.Select((int)mode);
        }
        SaveConnectionQuietly();
        DiagnosticLog.Write("settings", $"finish=phone_chosen;automatic={serial is null}");
        BuildDeviceRows();
    }

    /// <summary>Switching USB/Wi-Fi by hand away from the chosen phone's link goes back to Automatic.</summary>
    private void ForgetPhoneOnOtherConnection()
    {
        if (_deviceSerial is null) return;
        var wireless = _connectionPicker.SelectedValue == (int)FoldBridgeConnectionMode.WirelessAdb;
        if (AdbDeviceDiscovery.IsWirelessSerial(_deviceSerial) == wireless) return;
        _deviceSerial = null;
        BuildDeviceRows();
    }

    private void BuildDeviceRows()
    {
        DeviceList.Children.Clear();
        DeviceList.Children.Add(DeviceRow(
            "\uE945",
            "Automatic",
            "The only phone on the chosen connection",
            transport: null,
            selected: _deviceSerial is null,
            () => ChooseDevice(null)));
        foreach (var device in _devices.Where(device => device.IsAuthorized))
        {
            var wireless = AdbDeviceDiscovery.IsWirelessSerial(device.Serial);
            DeviceList.Children.Add(DeviceRow(
                wireless ? "\uE701" : "\uE88E",
                AdbDeviceDiscovery.Label(device),
                device.Serial,
                wireless ? "Wi-Fi" : "USB",
                string.Equals(_deviceSerial, device.Serial, StringComparison.Ordinal),
                () => ChooseDevice(device.Serial)));
        }
        if (_deviceSerial is { } saved && !_devices.Any(device =>
                device.IsAuthorized && string.Equals(device.Serial, saved, StringComparison.Ordinal)))
        {
            var missing = DeviceRow("\uE783", "Not connected", saved, transport: null, selected: true, () => { });
            missing.Opacity = 0.7;
            DeviceList.Children.Add(missing);
        }
        var waiting = _devices.Count(device => !device.IsAuthorized);
        var note = _devicesError ?? (waiting > 0
            ? $"{waiting} device{(waiting == 1 ? "" : "s")} waiting for USB debugging approval on the phone."
            : null);
        if (note is not null)
        {
            DeviceList.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 11,
                Margin = new Thickness(2, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(FoldTheme.Amber),
            });
        }
    }

    private Border DeviceRow(string glyph, string title, string detail, string? transport, bool selected, Action choose)
    {
        var accent = FoldTheme.Accent;
        Brush Fill(bool hovered) => new SolidColorBrush(selected
            ? Color.FromArgb(0x21, accent.R, accent.G, accent.B)
            : Color.FromArgb((byte)(hovered ? 0x0F : 0x06), 0xFF, 0xFF, 0xFF));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = selected ? FoldTheme.AccentGradient : (Brush)Resources["Secondary"],
            },
        };
        grid.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(FoldTheme.Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = detail,
            FontSize = 10.5,
            FontFamily = (FontFamily)Resources["MonoFont"],
            Foreground = (Brush)Resources["Tertiary"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (transport is not null)
        {
            var color = transport == "USB" ? FoldTheme.Mint : FoldTheme.Accent;
            var tag = new Capsule
            {
                Margin = new Thickness(6, 0, 8, 0),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(0x1F, color.R, color.G, color.B)),
                Child = new TextBlock
                {
                    Text = transport,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(color),
                },
            };
            Grid.SetColumn(tag, 2);
            grid.Children.Add(tag);
        }

        var check = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
            Background = selected ? new SolidColorBrush(accent) : Brushes.Transparent,
            BorderBrush = selected ? new SolidColorBrush(accent) : new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1.5),
            Child = selected
                ? new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(FoldTheme.Background),
                }
                : null,
        };
        Grid.SetColumn(check, 3);
        grid.Children.Add(check);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 6),
            CornerRadius = new CornerRadius(12),
            Background = Fill(false),
            BorderThickness = new Thickness(1),
            BorderBrush = selected
                ? new SolidColorBrush(Color.FromArgb(0x59, accent.R, accent.G, accent.B))
                : Brushes.Transparent,
            Cursor = Cursors.Hand,
            Focusable = true,
            FocusVisualStyle = null,
        };
        System.Windows.Automation.AutomationProperties.SetName(row, $"{title} {detail}");
        row.MouseEnter += (_, _) => row.Background = Fill(row.IsEnabled);
        row.MouseLeave += (_, _) => row.Background = Fill(false);
        row.MouseLeftButtonUp += (_, _) => choose();
        row.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            choose();
        };
        return row;
    }

    private void UpdateConnectionControls()
    {
        var wireless = _connectionPicker.SelectedValue == (int)FoldBridgeConnectionMode.WirelessAdb;
        _connectionPicker.Interactive = !_running;
        WirelessPanel.Visibility = wireless ? Visibility.Visible : Visibility.Collapsed;
        EndpointBox.IsEnabled = !_running;
        PairButton.IsEnabled = !_running;
        ConnectionHint.Text = wireless
            ? "Pair once, then leave the address blank for automatic discovery. If office Wi-Fi blocks discovery, enter the address from Android's Wireless debugging screen."
            : "The most reliable option. Plug in the phone with USB debugging on; FoldBridge reconnects by itself whenever the cable returns.";
    }

    private void OnBrightnessChanged()
    {
        UpdateBrightnessPreview();
        if (!_loadingSettings && !_preview) WindowsLabelBrightnessChanged?.Invoke((int)Math.Round(BrightnessSlider.Value));
    }

    private void UpdateBrightnessPreview()
    {
        var percent = (int)Math.Round(BrightnessSlider.Value);
        BrightnessValue.Text = $"{percent}%";
        HintPreview.Opacity = percent / 100.0;
    }

    private void ChooseAdb()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            CheckFileExists = true,
            Filter = "Android Debug Bridge (adb.exe)|adb.exe|Executable files (*.exe)|*.exe",
            Title = "Choose adb.exe",
        };
        if (dialog.ShowDialog(this) == true) SetAdbPath(dialog.FileName);
    }

    private void SetAdbPath(string? path)
    {
        _adbPath = string.IsNullOrWhiteSpace(path) ? null : path;
        if (!_preview) HandoffConfigurationStore.SaveAdbPath(_adbPath);
        UpdateAdbRow();
        AdbAutomaticButton.IsEnabled = !_running && _adbPath is not null;
    }

    private void UpdateAdbRow()
    {
        var found = _adbPath is not null
            ? File.Exists(_adbPath) ? _adbPath : null
            : AdbLocator.Candidates(null).FirstOrDefault(candidate => Path.IsPathRooted(candidate) && File.Exists(candidate));
        AdbPathText.Text = found ?? (_adbPath is null ? "Looks for adb.exe on PATH when FoldBridge starts" : "Chosen adb.exe is missing");
        AdbBadge.Text = found is not null ? "✔" : "⚠";
        AdbBadge.Foreground = new SolidColorBrush(found is not null ? FoldTheme.Mint : FoldTheme.Amber);
        AdbAutomaticButton.Visibility = _adbPath is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PairWirelessDevice()
    {
        var dialog = new PairingWindow(_adbPath) { Owner = this };
        dialog.ShowDialog();
    }

    private static void OpenDiagnosticLog()
    {
        if (!File.Exists(DiagnosticLog.FilePath)) DiagnosticLog.Write("session", "log_opened_before_first_event");
        Process.Start(new ProcessStartInfo { FileName = DiagnosticLog.FilePath, UseShellExecute = true });
    }

    // MARK: Notice line

    private void ShowWarning(string title, string detail)
    {
        _notice = new FoldBridgeClipboardNotice(title, detail);
        UpdateNotice();
    }

    private void UpdateNotice()
    {
        if (_notice is { } notice)
        {
            NoticeCard.Visibility = Visibility.Visible;
            NoticeIcon.Text = "⚠";
            NoticeIcon.Foreground = new SolidColorBrush(FoldTheme.Amber);
            NoticeTitle.Text = notice.Summary;
            NoticeTitle.Visibility = Visibility.Visible;
            NoticeDetail.Text = notice.Detail;
            return;
        }
        var active = _lastStatus.State == FoldBridgeConnectionState.Active;
        NoticeCard.Visibility = string.IsNullOrWhiteSpace(_lastStatus.Detail) ? Visibility.Collapsed : Visibility.Visible;
        NoticeIcon.Text = _lastStatus.State == FoldBridgeConnectionState.Error ? "⚠" : active ? "✔" : "ⓘ";
        NoticeIcon.Foreground = new SolidColorBrush(_lastStatus.State switch
        {
            FoldBridgeConnectionState.Error => FoldTheme.Rose,
            FoldBridgeConnectionState.Active => FoldTheme.Mint,
            _ => Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF),
        });
        NoticeTitle.Visibility = Visibility.Collapsed;
        NoticeDetail.Text = FriendlyDetail(_lastStatus);
    }

    /// <summary>Readable status: "Display 1 (primary)" instead of \\.\DISPLAY1, spaces in the phone model.</summary>
    private string FriendlyDetail(FoldBridgeConnectionStatus status)
    {
        var detail = status.Detail;
        foreach (var display in _displays)
        {
            detail = detail.Replace(display.DeviceName, DisplayName(display), StringComparison.OrdinalIgnoreCase);
        }
        if (status.State != FoldBridgeConnectionState.Active) return detail;
        var parts = detail.Split(" • ");
        parts[0] = parts[0].Replace('_', ' ');
        return string.Join(" • ", parts).Replace("Fold on the", "phone on the", StringComparison.Ordinal);
    }

    // MARK: Shortcuts

    private void BuildShortcuts()
    {
        var rows = new (string[] Keys, string Text)[]
        {
            (["Ctrl", "Alt", "Q"], "Stop safely"),
            (["Esc"], "Back"),
            (["Ctrl", "Alt", "H"], "Home"),
            (["Ctrl", "Alt", "R"], "Recents"),
            (["Ctrl", "Alt", "A"], "App Search"),
            (["Shift", "Enter"], "New line"),
            (["Ctrl", "V"], "Paste Windows text"),
            (["Ctrl", "C"], "Copy from phone"),
            (["Middle click"], "Home"),
            (["Rear thumb"], "Back"),
            (["Front thumb"], "Recents"),
            (["Two-finger ⇆"], "Swipe once"),
        };
        foreach (var (keys, text) in rows)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 9) };
            foreach (var key in keys)
            {
                row.Children.Add(new Border
                {
                    Style = (Style)Resources["KeyCap"],
                    Child = new TextBlock
                    {
                        Text = key,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF)),
                    },
                });
            }
            row.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            ShortcutGrid.Children.Add(row);
        }
    }

    // MARK: Window chrome and motion

    private void OnSourceInitialized()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (HwndSource.FromHwnd(handle) is { } source) source.AddHook(WindowProc);
        DarkTitleBar.Apply(this);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmDisplayChange = 0x007E;
        if (message == WmDisplayChange && !_running) Dispatcher.BeginInvoke(RefreshDisplays);
        return IntPtr.Zero;
    }

    private void StartAmbientDrift()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Animate(DriftA, TranslateTransform.XProperty, 150, 14);
        Animate(DriftA, TranslateTransform.YProperty, 70, 17);
        Animate(DriftB, TranslateTransform.XProperty, -130, 16);
        Animate(DriftB, TranslateTransform.YProperty, 90, 13);
    }

    private static void Animate(TranslateTransform target, DependencyProperty property, double to, double seconds) =>
        target.BeginAnimation(property, new DoubleAnimation(0, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });

    // MARK: Preview rendering (design review without a Windows desktop)

    internal sealed record PreviewState(
        IReadOnlyList<WindowsDisplay> Displays,
        HandoffEdge Edge,
        FoldBridgeConnectionStatus Status,
        FoldBridgeConnectionMode Mode,
        bool Dragging = false,
        IReadOnlyList<AdbDevice>? Devices = null,
        string? DeviceSerial = null);

    /// <summary>Renders the window with sample state to a PNG, for CI design review.</summary>
    public static void RenderPreview(string path, PreviewState state, int width = 920, int height = 1180)
    {
        var window = new SettingsWindow(state);
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.Resources.MergedDictionaries.Add(new FoldTheme());
        // Detached from the window, the root must carry the inherited text defaults itself.
        System.Windows.Documents.TextElement.SetFontFamily(root, FoldTheme.Font);
        System.Windows.Documents.TextElement.SetForeground(root, new SolidColorBrush(FoldTheme.Text));
        var size = new Size(width, height);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private void ApplyPreview(PreviewState state)
    {
        _displays = state.Displays;
        _display = state.Displays.FirstOrDefault(d => d.IsPrimary) ?? state.Displays.FirstOrDefault();
        _edge = state.Edge;
        _pointerPicker.Select(150, animate: false);
        _scrollPicker.Select(60, animate: false);
        _connectionPicker.Select((int)state.Mode, animate: false);
        _devices = state.Devices ?? [];
        _deviceSerial = state.DeviceSerial;
        BuildDeviceRows();
        BrightnessSlider.Value = 44;
        UpdateBrightnessPreview();
        UpdateAdbRow();
        _desk.SetDisplays(_displays, new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase));
        _lastStatus = state.Status;
        UpdateLayoutViews();
        UpdateConnectionControls();
    }

    private sealed class RelayCommand(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }
}
