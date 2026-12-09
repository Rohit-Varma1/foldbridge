using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FoldBridge.Windows.App;

internal sealed class EmergencyStopHotKey : NativeWindow, IDisposable
{
    private const int HotKeyId = 0x4642;
    private const int WmHotKey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VirtualKeyQ = 0x51;

    private readonly Action _pressed;
    private bool _registered;
    private bool _disposed;

    public EmergencyStopHotKey(Action pressed)
    {
        _pressed = pressed;
        CreateHandle(new CreateParams { Caption = "FoldBridge emergency stop hotkey" });
        _registered = RegisterHotKey(
            Handle,
            HotKeyId,
            ModControl | ModAlt | ModNoRepeat,
            VirtualKeyQ);
        if (!_registered)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            DiagnosticLog.Write(
                "safety",
                $"finish=hotkey_registration_failed;errorType={error.GetType().Name};" +
                $"message={error.Message}");
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotKey && message.WParam.ToInt32() == HotKeyId)
        {
            DiagnosticLog.Write("safety", "source=global_hotkey;action=stop;finish=requested");
            _pressed();
        }
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered)
        {
            UnregisterHotKey(Handle, HotKeyId);
            _registered = false;
        }
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(
        IntPtr window,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
