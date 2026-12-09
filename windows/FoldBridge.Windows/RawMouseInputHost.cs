using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace FoldBridge.Windows;

internal readonly record struct RawMouseInput(
    int Dx,
    int Dy,
    ScreenPoint Cursor,
    RawThumbButtonFlags ThumbButtons = RawThumbButtonFlags.None);

[Flags]
internal enum RawThumbButtonFlags
{
    None = 0,
    BackDown = 1 << 0,
    BackUp = 1 << 1,
    ForwardDown = 1 << 2,
    ForwardUp = 1 << 3,
}

internal readonly record struct SuppressedMouseInput(
    string? Action,
    string? Button,
    int WheelDelta,
    string Source = "hook",
    int HorizontalWheelDelta = 0);

internal sealed class RawMouseInputHost : IDisposable
{
    private const uint WmInput = 0x00FF;
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint RidInput = 0x10000003;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const uint RimTypeMouse = 0;
    private const ushort MouseMoveAbsolute = 0x0001;
    private const int WhMouseLowLevel = 14;
    private const int WhKeyboardLowLevel = 13;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSystemKeyDown = 0x0104;
    private const uint WmSystemKeyUp = 0x0105;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLeftButtonDown = 0x0201;
    private const uint WmLeftButtonUp = 0x0202;
    private const uint WmRightButtonDown = 0x0204;
    private const uint WmRightButtonUp = 0x0205;
    private const uint WmMiddleButtonDown = 0x0207;
    private const uint WmMiddleButtonUp = 0x0208;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmXButtonDown = 0x020B;
    private const uint WmXButtonUp = 0x020C;
    private const uint WmMouseHorizontalWheel = 0x020E;
    private const uint WmPointerWheel = 0x024E;
    private const uint WmPointerHorizontalWheel = 0x024F;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmMouseActivate = 0x0021;
    private const uint WmSetCursor = 0x0020;
    private const uint WsPopup = 0x80000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const ushort XButton1 = 0x0001;
    private const ushort XButton2 = 0x0002;
    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly Action<RawMouseInput> _onInput;
    private readonly Action<SuppressedMouseInput> _onSuppressedInput;
    private readonly Action<SuppressedKeyboardInput> _onSuppressedKeyboardInput;
    private readonly Action _onThreadStopping;
    private readonly Func<bool> _shouldSuppressButtons;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _windowClass = $"FoldBridge.RawInput.{Guid.NewGuid():N}";
    private readonly WindowProcedure _windowProcedure;
    private readonly LowLevelMouseProcedure _mouseHookProcedure;
    private readonly LowLevelKeyboardProcedure _keyboardHookProcedure;
    private readonly byte[] _keyboardState = new byte[256];
    private Thread? _thread;
    private IntPtr _window;
    private IntPtr _instance;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private int _disposed;
    private bool _scrollCaptureVisible;
    private bool _loggedWindowWheel;

    public RawMouseInputHost(
        Action<RawMouseInput> onInput,
        Action<SuppressedMouseInput> onSuppressedInput,
        Action<SuppressedKeyboardInput> onSuppressedKeyboardInput,
        Action onThreadStopping,
        Func<bool> shouldSuppressButtons)
    {
        _onInput = onInput;
        _onSuppressedInput = onSuppressedInput;
        _onSuppressedKeyboardInput = onSuppressedKeyboardInput;
        _onThreadStopping = onThreadStopping;
        _shouldSuppressButtons = shouldSuppressButtons;
        _windowProcedure = WindowProc;
        _mouseHookProcedure = MouseHookProc;
        _keyboardHookProcedure = KeyboardHookProc;
    }

    public Task Completion => _completed.Task;
    public IntPtr WindowHandle => _window;

    // Called on the raw-input thread at the same boundary as cursor clipping.
    // Precision touchpads can bypass WH_MOUSE_LL and deliver scrolling to the
    // hit-tested HWND. A message-only window cannot receive that input.
    public void CaptureScrollAt(ScreenPoint point)
    {
        if (Volatile.Read(ref _disposed) != 0 || _window == IntPtr.Zero) return;
        var bounds = ScrollCaptureBounds(point);
        _loggedWindowWheel = false;
        _scrollCaptureVisible = true;
        if (!SetWindowPos(_window, HwndTopmost, bounds.Left, bounds.Top,
                bounds.Width, bounds.Height, SwpNoActivate | SwpShowWindow))
        {
            _scrollCaptureVisible = false;
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not capture touchpad scrolling");
        }
    }

    public void ReleaseScrollCapture()
    {
        _scrollCaptureVisible = false;
        if (_window != IntPtr.Zero) ShowWindow(_window, 0);
    }

    internal static ScreenRect ScrollCaptureBounds(ScreenPoint point) =>
        new(point.X - 16, point.Y - 16, point.X + 16, point.Y + 16);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (_thread is not null) throw new InvalidOperationException("Raw mouse input is already running");

        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "FoldBridge-RawInput",
        };
        _thread.Start();
        await _ready.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        // Do not wait on this thread while the session's input lock may be held.
        // Hit testing and wheel routing also check _disposed immediately.
        if (_window != IntPtr.Zero) ShowWindowAsync(_window, 0);

        // Low-level hooks affect the whole desktop. Remove them synchronously before
        // asking the message thread to perform its slower window cleanup.
        RemoveHooks();

        var window = _window;
        if (window != IntPtr.Zero)
        {
            PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        if (_thread is { } thread && !ReferenceEquals(thread, Thread.CurrentThread))
        {
            thread.Join(TimeSpan.FromMilliseconds(250));
        }
    }

    private void ThreadMain()
    {
        try
        {
            _instance = GetModuleHandle(null);
            var windowClass = new WindowClass
            {
                WindowProcedure = _windowProcedure,
                Instance = _instance,
                ClassName = _windowClass,
                BackgroundBrush = GetStockObject(4), // BLACK_BRUSH; painted at 1/255 opacity.
            };
            if (RegisterClass(ref windowClass) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register the raw-input window class");
            }

            _window = CreateWindowEx(
                WsExToolWindow | WsExLayered | WsExNoActivate,
                _windowClass,
                "FoldBridge raw mouse input",
                WsPopup,
                0,
                0,
                0,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                _instance,
                IntPtr.Zero);
            if (_window == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the raw-input window");
            }

            // Alpha zero and WS_EX_TRANSPARENT pass input to the app underneath.
            // Keep a nearly invisible, hit-testable receiver at the clipped point.
            if (!SetLayeredWindowAttributes(_window, 0, 1, 0x00000002))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not prepare the touchpad scroll receiver");
            }

            RegisterMouse(RidevInputSink, _window);
            _mouseHook = SetWindowsHookEx(
                WhMouseLowLevel,
                _mouseHookProcedure,
                _instance,
                0);
            if (_mouseHook == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the mouse-button safety hook");
            }
            InitializeKeyboardState();
            _keyboardHook = SetWindowsKeyboardHookEx(
                WhKeyboardLowLevel,
                _keyboardHookProcedure,
                _instance,
                0);
            if (_keyboardHook == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the keyboard safety hook");
            }
            _ready.TrySetResult();
            if (Volatile.Read(ref _disposed) == 1)
            {
                PostMessage(_window, WmClose, IntPtr.Zero, IntPtr.Zero);
            }

            while (true)
            {
                var result = GetMessage(out var message, IntPtr.Zero, 0, 0);
                if (result == -1)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Raw-input message loop failed");
                }
                if (result == 0) break;
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
            _completed.TrySetResult();
        }
        catch (Exception error)
        {
            _ready.TrySetException(error);
            _completed.TrySetException(error);
        }
        finally
        {
            ReleaseScrollCapture();
            try
            {
                _onThreadStopping();
            }
            catch (Exception)
            {
                // Process teardown remains the final cursor-safety net.
            }
            RemoveHooks();
            if (_window != IntPtr.Zero)
            {
                try
                {
                    RegisterMouse(RidevRemove, IntPtr.Zero);
                }
                catch (Win32Exception)
                {
                    // Window/process teardown still releases the registration.
                }
                DestroyWindow(_window);
                _window = IntPtr.Zero;
            }
            if (_instance != IntPtr.Zero)
            {
                UnregisterClass(_windowClass, _instance);
            }
        }
    }

    private void RemoveHooks()
    {
        var keyboardHook = Interlocked.Exchange(ref _keyboardHook, IntPtr.Zero);
        if (keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(keyboardHook);
        }

        var mouseHook = Interlocked.Exchange(ref _mouseHook, IntPtr.Zero);
        if (mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(mouseHook);
        }
    }

    private IntPtr KeyboardHookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        var message = unchecked((uint)wParam.ToInt64());
        if (code >= 0 && message is WmKeyDown or WmKeyUp or WmSystemKeyDown or WmSystemKeyUp)
        {
            var data = Marshal.PtrToStructure<LowLevelKeyboardData>(lParam);
            var isDown = message is WmKeyDown or WmSystemKeyDown;
            var wasDown = data.VirtualKey < _keyboardState.Length && IsKeyDown((int)data.VirtualKey);
            UpdateKeyboardState(data.VirtualKey, isDown);
            if (_shouldSuppressButtons())
            {
                try
                {
                    if (isDown)
                    {
                        var translated = TranslateKeyboardInput(data);
                        if (
                            (translated.AndroidAction is not null ||
                                translated.SystemCommand is not null ||
                                translated.NavigationButton is not null) &&
                            wasDown
                        )
                        {
                            return new IntPtr(1);
                        }
                        if (
                            translated.Text is not null ||
                            translated.Command is not null ||
                            translated.AndroidAction is not null ||
                            translated.SystemCommand is not null ||
                            translated.NavigationButton is not null
                        )
                        {
                            _onSuppressedKeyboardInput(translated);
                        }
                    }
                    return new IntPtr(1);
                }
                catch (Exception)
                {
                    // Never let managed failures escape a system hook callback.
                }
            }
        }
        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    private SuppressedKeyboardInput TranslateKeyboardInput(LowLevelKeyboardData data)
    {
        var controlDown = IsKeyDown(0x11);
        var altDown = IsKeyDown(0x12);
        var shiftDown = IsKeyDown(0x10);
        var systemCommand = KeyboardInputTranslator.SystemCommandFor(
            data.VirtualKey,
            controlDown,
            altDown);
        if (systemCommand is not null)
        {
            return new SuppressedKeyboardInput(null, null, null, systemCommand);
        }
        var navigationButton = KeyboardInputTranslator.DedicatedNavigationButtonFor(
            data.VirtualKey,
            controlDown,
            altDown);
        if (navigationButton is not null)
        {
            return new SuppressedKeyboardInput(null, null, null, null, navigationButton);
        }
        var androidAction = KeyboardInputTranslator.AndroidActionFor(
            data.VirtualKey,
            controlDown,
            altDown);
        if (androidAction is not null)
        {
            return new SuppressedKeyboardInput(null, null, androidAction, null);
        }
        var command = KeyboardInputTranslator.CommandFor(
            data.VirtualKey,
            controlDown,
            altDown,
            shiftDown);
        if (command is not null) return new SuppressedKeyboardInput(null, command, null, null);

        if (controlDown || altDown || IsKeyDown(0x5B) || IsKeyDown(0x5C)) return default;
        if (data.VirtualKey is 0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C) return default;

        var buffer = new StringBuilder(8);
        var count = ToUnicodeEx(
            data.VirtualKey,
            data.ScanCode,
            _keyboardState,
            buffer,
            buffer.Capacity,
            0,
            GetActiveKeyboardLayout());
        return count > 0
            ? new SuppressedKeyboardInput(buffer.ToString(0, count), null, null, null)
            : default;
    }

    private void UpdateKeyboardState(uint virtualKey, bool isDown)
    {
        if (virtualKey >= _keyboardState.Length) return;
        var index = (int)virtualKey;
        if (isDown && virtualKey is 0x14 or 0x90 or 0x91)
        {
            _keyboardState[index] ^= 0x01;
        }
        _keyboardState[index] = (byte)((_keyboardState[index] & 0x01) | (isDown ? 0x80 : 0));

        if (virtualKey is 0xA0 or 0xA1) SetAggregateKey(0x10, 0xA0, 0xA1);
        if (virtualKey is 0xA2 or 0xA3) SetAggregateKey(0x11, 0xA2, 0xA3);
        if (virtualKey is 0xA4 or 0xA5) SetAggregateKey(0x12, 0xA4, 0xA5);
    }

    private void SetAggregateKey(int aggregate, int left, int right)
    {
        _keyboardState[aggregate] =
            (byte)((IsKeyDown(left) || IsKeyDown(right)) ? 0x80 : 0);
    }

    private bool IsKeyDown(int virtualKey) => (_keyboardState[virtualKey] & 0x80) != 0;

    private void InitializeKeyboardState()
    {
        Array.Clear(_keyboardState);
        foreach (var virtualKey in new[] { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 })
        {
            if ((GetAsyncKeyState(virtualKey) & 0x8000) != 0)
            {
                _keyboardState[virtualKey] = 0x80;
            }
        }
        foreach (var virtualKey in new[] { 0x14, 0x90, 0x91 })
        {
            if ((GetKeyState(virtualKey) & 0x0001) != 0)
            {
                _keyboardState[virtualKey] = 0x01;
            }
        }
    }

    private static IntPtr GetActiveKeyboardLayout()
    {
        var foregroundWindow = GetForegroundWindow();
        var threadId = foregroundWindow == IntPtr.Zero
            ? 0
            : GetWindowThreadProcessId(foregroundWindow, IntPtr.Zero);
        return GetKeyboardLayout(threadId);
    }

    private IntPtr MouseHookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        var message = unchecked((uint)wParam.ToInt64());
        if (code >= 0 && _shouldSuppressButtons())
        {
            if (message == WmMouseMove)
            {
                SetCursor(IntPtr.Zero);
                return new IntPtr(1);
            }
            if (!IsButtonOrWheelMessage(message))
            {
                return CallNextHookEx(_mouseHook, code, wParam, lParam);
            }
            try
            {
                ForwardSuppressedInput(message, lParam);
                return new IntPtr(1);
            }
            catch (Exception)
            {
                // Never let managed failures escape a system hook callback.
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private static bool IsButtonOrWheelMessage(uint message) => message is
        WmLeftButtonDown or
        WmLeftButtonUp or
        WmRightButtonDown or
        WmRightButtonUp or
        WmMiddleButtonDown or
        WmMiddleButtonUp or
        WmMouseWheel or
        WmXButtonDown or
        WmXButtonUp or
        WmMouseHorizontalWheel;

    private void ForwardSuppressedInput(uint message, IntPtr dataPointer)
    {
        var mouseData = message is WmMouseWheel or WmMouseHorizontalWheel or WmXButtonDown or WmXButtonUp
            ? Marshal.PtrToStructure<LowLevelMouseData>(dataPointer).MouseData
            : 0;
        var input = TranslateSuppressedInput(message, mouseData);
        if (input.Action is not null || input.WheelDelta != 0 || input.HorizontalWheelDelta != 0)
        {
            _onSuppressedInput(input);
        }
    }

    internal static SuppressedMouseInput TranslateSuppressedInput(uint message, uint mouseData) =>
        message switch
        {
            WmLeftButtonDown => new SuppressedMouseInput("mouse_down", "left", 0),
            WmLeftButtonUp => new SuppressedMouseInput("mouse_up", "left", 0),
            WmRightButtonDown => new SuppressedMouseInput("mouse_down", "right", 0),
            WmRightButtonUp => new SuppressedMouseInput("mouse_up", "right", 0),
            WmMiddleButtonDown => new SuppressedMouseInput("mouse_down", "middle", 0),
            WmMiddleButtonUp => new SuppressedMouseInput("mouse_up", "middle", 0),
            WmXButtonDown => new SuppressedMouseInput(
                "mouse_down",
                TranslateXButton(mouseData),
                0),
            WmXButtonUp => new SuppressedMouseInput(
                "mouse_up",
                TranslateXButton(mouseData),
                0),
            WmMouseWheel => new SuppressedMouseInput(
                null,
                null,
                unchecked((short)(mouseData >> 16))),
            WmMouseHorizontalWheel => new SuppressedMouseInput(
                null, null, 0, HorizontalWheelDelta: unchecked((short)(mouseData >> 16))),
            _ => default,
        };

    private static string? TranslateXButton(uint mouseData) =>
        unchecked((ushort)(mouseData >> 16)) switch
        {
            XButton1 => "thumb_back",
            XButton2 => "thumb_forward",
            _ => null,
        };

    private IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (message)
            {
                case WmMouseWheel:
                case WmMouseHorizontalWheel:
                case WmPointerWheel:
                case WmPointerHorizontalWheel:
                    HandleWindowWheel(message, wParam);
                    // Ordinary mouse wheels are already consumed by the hook.
                    // Consume direct delivery here so DefWindowProc cannot forward
                    // it to another window or promote a pointer wheel a second time.
                    return IntPtr.Zero;
                case WmNcHitTest:
                    return new IntPtr(IsScrollCaptureActive() ? 1 : -1); // HTCLIENT / HTTRANSPARENT
                case WmMouseActivate:
                    return new IntPtr(3); // MA_NOACTIVATE; preserve the user's Windows focus.
                case WmSetCursor when IsScrollCaptureActive():
                    SetCursor(IntPtr.Zero);
                    return new IntPtr(1);
                case WmInput:
                    ReadMouseInput(lParam);
                    break;
                case WmClose:
                    try
                    {
                        _onThreadStopping();
                    }
                    catch (Exception)
                    {
                        // Process teardown remains the final cursor-safety net.
                    }
                    PostQuitMessage(0);
                    return IntPtr.Zero;
                case WmDestroy:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        catch (Exception error)
        {
            _completed.TrySetException(error);
            PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        return DefWindowProc(window, message, wParam, lParam);
    }

    private bool IsScrollCaptureActive() =>
        Volatile.Read(ref _disposed) == 0 && _scrollCaptureVisible && _shouldSuppressButtons();

    private void HandleWindowWheel(uint message, IntPtr wParam)
    {
        if (!IsScrollCaptureActive()) return;
        var input = TranslateWindowWheel(message, wParam);
        if (input.WheelDelta == 0 && input.HorizontalWheelDelta == 0) return;
        _onSuppressedInput(input);
        if (!_loggedWindowWheel)
        {
            _loggedWindowWheel = true;
            DiagnosticLog.Write("scroll", $"source=window;finish=received;delta={input.WheelDelta};horizontalDelta={input.HorizontalWheelDelta}");
        }
    }

    internal static SuppressedMouseInput TranslateWindowWheel(uint message, IntPtr wParam) =>
        message is WmMouseWheel or WmPointerWheel
            ? new SuppressedMouseInput(null, null,
                unchecked((short)((ulong)wParam.ToInt64() >> 16)), "window")
            : message is WmMouseHorizontalWheel or WmPointerHorizontalWheel
                ? new SuppressedMouseInput(null, null, 0, "window",
                    unchecked((short)((ulong)wParam.ToInt64() >> 16)))
                : default;

    private void ReadMouseInput(IntPtr rawInputHandle)
    {
        uint size = 0;
        var headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        if (GetRawInputData(rawInputHandle, RidInput, IntPtr.Zero, ref size, headerSize) != 0 || size == 0)
        {
            return;
        }

        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (GetRawInputData(rawInputHandle, RidInput, buffer, ref size, headerSize) == uint.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read raw mouse input");
            }

            var header = Marshal.PtrToStructure<RawInputHeader>(buffer);
            if (header.Type != RimTypeMouse) return;

            var mouse = Marshal.PtrToStructure<RawMouse>(IntPtr.Add(buffer, (int)headerSize));
            var isAbsolute = (mouse.Flags & MouseMoveAbsolute) != 0;
            var dx = isAbsolute ? 0 : mouse.LastX;
            var dy = isAbsolute ? 0 : mouse.LastY;
            var thumbButtons = TranslateRawThumbButtons(mouse.Buttons);
            if (dx == 0 && dy == 0 && thumbButtons == RawThumbButtonFlags.None) return;

            var cursor = default(NativePoint);
            if ((dx != 0 || dy != 0) && !GetCursorPos(out cursor))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the Windows cursor position");
            }

            _onInput(
                new RawMouseInput(dx, dy, new ScreenPoint(cursor.X, cursor.Y), thumbButtons));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static RawThumbButtonFlags TranslateRawThumbButtons(uint buttons)
    {
        var buttonFlags = unchecked((ushort)buttons);
        var translated = RawThumbButtonFlags.None;
        if ((buttonFlags & RiMouseButton4Down) != 0) translated |= RawThumbButtonFlags.BackDown;
        if ((buttonFlags & RiMouseButton4Up) != 0) translated |= RawThumbButtonFlags.BackUp;
        if ((buttonFlags & RiMouseButton5Down) != 0) translated |= RawThumbButtonFlags.ForwardDown;
        if ((buttonFlags & RiMouseButton5Up) != 0) translated |= RawThumbButtonFlags.ForwardUp;
        return translated;
    }

    private static void RegisterMouse(uint flags, IntPtr target)
    {
        var devices = new[]
        {
            new RawInputDevice
            {
                UsagePage = 0x01,
                Usage = 0x02,
                Flags = flags,
                Target = target,
            },
        };
        if (!RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawInputDevice>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register for raw mouse input");
        }
    }

    private const ushort RiMouseButton4Down = 0x0040;
    private const ushort RiMouseButton4Up = 0x0080;
    private const ushort RiMouseButton5Down = 0x0100;
    private const ushort RiMouseButton5Up = 0x0200;

    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr LowLevelMouseProcedure(int code, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr LowLevelKeyboardProcedure(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProcedure WindowProcedure;
        public int ClassExtraBytes;
        public int WindowExtraBytes;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr BackgroundBrush;
        public IntPtr MenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Value;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public NativePoint Point;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LowLevelMouseData
    {
        public NativePoint Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LowLevelKeyboardData
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInformation;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(4)] public uint Buttons;
        [FieldOffset(8)] public uint RawButtons;
        [FieldOffset(12)] public int LastX;
        [FieldOffset(16)] public int LastY;
        [FieldOffset(20)] public uint ExtraInformation;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClass(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out Message message, IntPtr window, uint minimum, uint maximum);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Message message);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] devices,
        uint deviceCount,
        uint deviceSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr rawInput,
        uint command,
        IntPtr data,
        ref uint size,
        uint headerSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(
        int hookType,
        LowLevelMouseProcedure hookProcedure,
        IntPtr module,
        uint threadId);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern IntPtr SetWindowsKeyboardHookEx(
        int hookType,
        LowLevelKeyboardProcedure hookProcedure,
        IntPtr module,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(
        IntPtr hook,
        int code,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint virtualKey,
        uint scanCode,
        byte[] keyState,
        [Out] StringBuilder buffer,
        int bufferLength,
        uint flags,
        IntPtr keyboardLayout);
}
