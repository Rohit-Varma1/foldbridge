using System.Drawing.Drawing2D;

namespace FoldBridge.Windows.App;

internal sealed class WindowsEdgeDestinationOverlay : IDisposable
{
    private readonly List<EdgeDestinationHintForm> _windows = [];
    private int _brightnessPercent = HandoffConfiguration.DefaultWindowsLabelBrightnessPercent;

    public void Show(HandoffConfiguration configuration)
    {
        Hide();
        _brightnessPercent = configuration.EffectiveWindowsLabelBrightnessPercent;
        foreach (var destination in EdgeDestinationLabels.ForWindowsRoutes(configuration.Routes))
        {
            EdgeDestinationHintForm? window = null;
            try
            {
                window = new EdgeDestinationHintForm(destination, _brightnessPercent);
                window.Show();
                _windows.Add(window);
            }
            catch (Exception error)
            {
                window?.Dispose();
                DiagnosticLog.Write(
                    "layout",
                    $"source=windows_edge_labels;finish=show_failed;errorType={error.GetType().Name}");
            }
        }
        DiagnosticLog.Write(
            "layout",
            $"source=windows_edge_labels;finish=shown;count={_windows.Count}");
    }

    public void SetBrightnessPercent(int brightnessPercent)
    {
        _brightnessPercent = HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(
            brightnessPercent);
        foreach (var window in _windows) window.SetBrightnessPercent(_brightnessPercent);
    }

    public void Hide()
    {
        foreach (var window in _windows)
        {
            window.Close();
            window.Dispose();
        }
        _windows.Clear();
    }

    public void Dispose() => Hide();

    private sealed class EdgeDestinationHintForm : Form
    {
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int WmNcHitTest = 0x0084;
        private const int WmMouseActivate = 0x0021;
        private const int HtTransparent = -1;
        private const int MaNoActivate = 3;
        private readonly string _label;

        public EdgeDestinationHintForm(
            WindowsEdgeDestinationLabel destination,
            int brightnessPercent)
        {
            _label = destination.Label;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(15, 23, 42);
            Font = new Font("Segoe UI Semibold", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            SetBrightnessPercent(brightnessPercent);
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "FoldBridge phone edge";
            TopMost = true;

            var textSize = TextRenderer.MeasureText(
                _label,
                Font,
                Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            ClientSize = new Size(Math.Max(82, textSize.Width + 28), Math.Max(34, textSize.Height + 16));
            var position = WindowsEdgeDestinationPlacement.AtEdge(
                destination.Display.Bounds,
                destination.Edge,
                Width,
                Height);
            Location = new Point(position.X, position.Y);
        }

        public void SetBrightnessPercent(int brightnessPercent)
        {
            Opacity = HandoffConfiguration.NormalizeWindowsLabelBrightnessPercent(
                brightnessPercent) / 100D;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= WsExTransparent | WsExToolWindow | WsExNoActivate;
                return parameters;
            }
        }

        protected override void OnPaint(PaintEventArgs eventArgs)
        {
            base.OnPaint(eventArgs);
            eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var border = new Pen(Color.FromArgb(96, 165, 250), 1F);
            using var path = RoundedRectangle(
                new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F),
                13F);
            eventArgs.Graphics.DrawPath(border, path);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                _label,
                Font,
                ClientRectangle,
                Color.FromArgb(241, 245, 249),
                TextFormatFlags.HorizontalCenter |
                    TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding |
                    TextFormatFlags.SingleLine);
        }

        protected override void OnSizeChanged(EventArgs eventArgs)
        {
            base.OnSizeChanged(eventArgs);
            if (ClientSize.Width > 0 && ClientSize.Height > 0) UpdateRoundedRegion();
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmNcHitTest)
            {
                message.Result = new IntPtr(HtTransparent);
                return;
            }
            if (message.Msg == WmMouseActivate)
            {
                message.Result = new IntPtr(MaNoActivate);
                return;
            }
            base.WndProc(ref message);
        }

        private void UpdateRoundedRegion()
        {
            using var path = RoundedRectangle(ClientRectangle, 13F);
            var previous = Region;
            Region = new Region(path);
            previous?.Dispose();
        }

        private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
        {
            var diameter = radius * 2F;
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180F, 90F);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270F, 90F);
            path.AddArc(
                bounds.Right - diameter,
                bounds.Bottom - diameter,
                diameter,
                diameter,
                0F,
                90F);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90F, 90F);
            path.CloseFigure();
            return path;
        }
    }
}
