# FoldBridge.Windows

This directory contains the FoldBridge Windows .NET transport client.

It discovers an authorized ADB device, selects an available host port, performs the FoldBridge v1 handshake and heartbeat, and removes only its owned forward on shutdown. The explicit-port approach is compatible with older ADB builds that do not report the port selected by `tcp:0`.

Fold mode consumes Windows mouse and keyboard input, hides the parked Windows cursor, and restores it on every controlled return and shutdown path. The client selects the already-enabled FoldBridge Android input method only while the pointer is on the Fold and restores the user's previous keyboard on return. Scroll strokes avoid Android's protected system-gesture regions. `Ctrl+V` explicitly pastes bounded Windows text into the Fold; `Ctrl+C` and `Ctrl+X` copy or cut the current Fold selection back to Windows without background clipboard monitoring. `Esc` sends Android Back, `Ctrl+Alt+H` sends Home, and `Ctrl+Alt+R` opens Recents. `Ctrl+Alt+Q` is registered by the desktop app and stops FoldBridge safely from either Windows or Fold control, including connection/reconnect waits.

On a standard five-button mouse, the rear thumb button invokes Android Back, the front thumb button opens Recents, and middle-click opens Home. FoldBridge accepts the thumb buttons from device-level Raw Input, normal XBUTTON hook events, or Logitech's Browser Back/Forward key form; all three converge through one duplicate-safe mapper. Right-click remains Android long-press for selection and contextual actions. FoldBridge captures these mappings only while the pointer is on Android; the same buttons retain their normal Windows behavior after returning to the desktop.

## Normal Windows app

The packaged `FoldBridge-Windows.exe` is a quiet desktop app—no PowerShell is required.

1. Double-click the executable.
2. Choose the Windows display touching the Fold.
3. Choose whether the Fold is left, right, above, or below that display.
4. If automatic ADB detection fails, browse to the existing `adb.exe` once.
5. Press **Save & Start**.

Closing Settings keeps FoldBridge in the Windows notification area. Double-click its icon to reopen Settings, or right-click it for Start, Stop, Settings, and Exit. Starting another copy reports that FoldBridge is already running instead of installing duplicate input hooks.

## Diagnostic CLI

The source-level console project remains available for engineering diagnostics. Install the .NET 8 SDK, open PowerShell in this directory, and run:

```powershell
dotnet run -- --once
```

If ADB is not on `PATH`, provide its location:

```powershell
dotnet run -- --adb "C:\path\to\platform-tools\adb.exe" --once
```

Configure the physical layout from the console when testing the diagnostic client:

```powershell
FoldBridge-Windows.exe --configure
```

The wizard lists each connected display, asks which display touches the Fold, and lets you place the Fold on its left, right, top, or bottom edge. The choice is saved under the current Windows user's local application data. Running without a mode then starts live handoff at that edge. Return through the matching Fold edge. Press `Ctrl+C` to stop safely.

To inspect display numbers without connecting to Android:

```powershell
FoldBridge-Windows.exe --list-displays
```

Non-interactive alternatives such as `--display 2 --edge right` select and save the same settings.

If multiple authorized devices are attached, select the Fold with `--serial R5GL74T017N`.

To run the Android pointer test and exit automatically:

```powershell
dotnet run -- --pointer-demo
```

Run the pure edge-state tests on any .NET 8 machine:

```powershell
dotnet run --project ..\FoldBridge.Windows.Tests -c Release
```
