using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FoldBridge.Windows.Ui;

internal partial class PairingWindow : Window
{
    private readonly string? _adbPath;
    private bool _paired;

    public PairingWindow(string? adbPath)
    {
        _adbPath = adbPath;
        Resources.MergedDictionaries.Add(new FoldTheme());
        InitializeComponent();
        AddStep(1, "On the phone: Settings → Developer options → Wireless debugging.");
        AddStep(2, "Tap “Pair device with pairing code” and enter what it shows below.");
        AddStep(3, "Keep this PC and the phone on the same Wi-Fi.");
        PairButton.Click += async (_, _) => await PairAsync();
        CancelButton.Click += (_, _) => Close();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
    }

    private void AddStep(int number, string text)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Border
        {
            Width = 20,
            Height = 20,
            Margin = new Thickness(0, 0, 10, 0),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, FoldTheme.Accent.R, FoldTheme.Accent.G, FoldTheme.Accent.B)),
            Child = new TextBlock
            {
                Text = number.ToString(),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(FoldTheme.Accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var label = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)) };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        Steps.Children.Add(row);
    }

    private async Task PairAsync()
    {
        if (_paired)
        {
            Close();
            return;
        }
        if (!FoldBridgeConnectionOptions.TryNormalizeEndpoint(AddressBox.Text, out var endpoint, out var endpointError) || endpoint is null)
        {
            Show(endpointError ?? "Enter the pairing address shown on Android.", FoldTheme.Amber);
            return;
        }
        var code = CodeBox.Password.Trim();
        if (code.Length != 6 || code.Any(character => !char.IsAsciiDigit(character)))
        {
            Show("Enter the current six-digit pairing code shown on Android.", FoldTheme.Amber);
            return;
        }

        SetWorking(true);
        Show("Pairing with your phone…", FoldTheme.Accent);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var adb = await AdbConnectionTools.FindAsync(_adbPath, timeout.Token);
            await AdbConnectionTools.PairWirelessAsync(adb, endpoint, code, timeout.Token);
            _paired = true;
            Show("Paired. Leave the address blank for automatic discovery, then press Start.", FoldTheme.Mint);
            PairButton.Content = "Done";
            CancelButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            Show("Pairing timed out. Reopen the Android pairing screen and try its new address and code.", FoldTheme.Amber);
        }
        catch (Exception error)
        {
            Show(error.Message, FoldTheme.Amber);
        }
        finally
        {
            CodeBox.Clear();
            SetWorking(false);
        }
    }

    private void Show(string message, Color color)
    {
        StatusText.Text = message;
        StatusText.Foreground = new SolidColorBrush(color);
        StatusText.Visibility = Visibility.Visible;
    }

    private void SetWorking(bool working)
    {
        AddressBox.IsEnabled = !working;
        CodeBox.IsEnabled = !working;
        PairButton.IsEnabled = !working;
    }
}
