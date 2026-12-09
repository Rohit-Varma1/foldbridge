# FoldBridge for Mac

A native menu-bar companion that controls the phone from a Mac mouse, exactly like `FoldBridge-Windows.exe`. It speaks the same protocol v2 identity (`0.10.25-dev`) to the unchanged Android app, so no APK update is needed.

## Build and run

Requires an Apple Silicon Mac with macOS 15 or later, Swift 6 / Apple's Command Line Tools, Python 3 and OpenSSL 3. No full Xcode installation or external packages are needed.

```sh
cd macos
./test.sh
./setup-signing.sh
./build-app.sh
./package-dmg.sh   # after committing; the DMG name records the commit
```

Copy `dist/FoldBridge.app` into `~/Applications` and open it. On first launch macOS asks for **Accessibility** access (System Settings > Privacy & Security > Accessibility); FoldBridge waits without touching ADB until it is granted, then connects automatically.

The first `build-app.sh` after `setup-signing.sh` shows one Keychain prompt for `codesign`; choose **Always Allow**.

### Persistent signing

Signing follows the Clipboard Mac app: `setup-signing.sh` creates one self-signed "FoldBridge Local Development" identity whose private key is non-extractable in the user Keychain. Only the public certificate and fingerprints live in `Signing/`. Builds never fall back to ad-hoc signing.

The designated requirement is `identifier "com.rohitvarma.foldbridge.mac" and certificate leaf = H"5e621fa3…"`. macOS privacy permissions key on that requirement, so the Accessibility grant survives ordinary rebuilds and updates. Keep the identity in the Keychain backup; generating a replacement would require granting Accessibility again. This is a development signature, not an Apple Developer ID or notarized distribution.

## Using it

**Settings & Desk Layout…** (⌘, from the menu-bar icon, or open the app again) shows a dark-glass window with the real displays, their wallpapers and the MacBook notch. Drag the phone tile to any edge of any display; above or below a display it lies sideways, and it glows while the phone owns control. The same window chooses the phone, pairs one over Wi-Fi (the code is passed to `adb pair` on standard input and never saved), sets pointer and scroll speed and the edge-hint brightness live, shows Accessibility and adb status, and turns on Open at login. `FoldBridgeMac --render-settings out.png` renders it offscreen for design review.

The menu-bar icon shows the connection state and offers Start/Stop, **Phone** (automatic single USB phone, or a specific authorized ADB device on either transport), **Phone Position** (left, right, top or bottom of the Mac display), **Mac Display** when more than one is connected, and the diagnostic log. Settings live in `~/Library/Application Support/FoldBridge/settings.json`; the log is `~/Library/Logs/FoldBridge/diagnostic.log`.

Push the pointer off the chosen Mac edge to enter the phone and cross back through the same phone edge to return. A small "Phone →" hint marks each Mac edge that leads to the phone (brightness in **Mac Edge Label**). With a second display beyond that edge, the phone becomes a bridge between both displays, as on Windows.

While the phone has control:

- Left-click taps, left-drag drags, right-click long-presses. Middle-click is Home; the rear and front thumb buttons are Back and Recents.
- The mouse wheel and two-finger trackpad scrolling scroll the phone, following the Mac's natural-scrolling setting. A deliberate two-finger sideways swipe sends one horizontal swipe (for example to dismiss a notification).
- Typing goes to the focused phone field through the FoldBridge keyboard, which is selected only while the phone has control and the previous keyboard is restored on return. Return sends or submits; Shift+Return inserts a new line; ⌘←/⌘→ jump to line start/end.
- ⌘V pastes the Mac clipboard into the phone field. ⌘C/⌘X, or any fresh copy on the phone, lands on the Mac clipboard.
- Esc or ⌃⌥B is Back, ⌃⌥H Home, ⌃⌥R Recents, ⌃⌥A App Search.
- **Pointer Speed** and **Scroll Speed** apply live.
- `Control+Option+Q` is the emergency stop from Mac or phone control. Stop and Quit also release input immediately.
- A handoff never starts while a Mac mouse button is held, so a Mac drag cannot be left pressed.

Mac limits: while a Mac password field or Terminal's Secure Keyboard Entry is active, macOS withholds keystrokes, so typing cannot reach the phone (FoldBridge shows a warning). Three- and four-finger system gestures still act on the Mac.

## How input capture works

A session-level `CGEventTap` on its own run-loop thread reads each event's hardware deltas. At the handoff edge FoldBridge warps the cursor to the edge, hides it through the `SetsCursorInBackground` connection property (the Barrier/Deskflow technique for background apps), and freezes it with `CGAssociateMouseAndMouseCursorPosition(false)`. Movement, clicks and scrolling are then consumed and forwarded. If macOS re-couples the cursor, the next movement re-parks it. Deltas are in Mac points and are multiplied by the display's backing scale, so one Retina point becomes two Android pixels.

The handoff logic is a line-for-line port of the Windows state machines: pointer readiness must be acknowledged within two seconds before input is forwarded, movement during that wait is buffered, reversing across the entry edge cancels locally, and every stop, failure, tap timeout or emergency path releases the Mac cursor before any network cleanup. If the app exits, WindowServer restores the cursor for its connection.

## Diagnostics

```sh
dist/FoldBridge.app/Contents/MacOS/FoldBridgeMac --list-displays
dist/FoldBridge.app/Contents/MacOS/FoldBridgeMac --list-devices
dist/FoldBridge.app/Contents/MacOS/FoldBridgeMac --serial <device> --once
dist/FoldBridge.app/Contents/MacOS/FoldBridgeMac --serial <device> --pointer-demo
```

`./test.sh` runs 66 isolated checks of the platform-neutral core: edge routing, bridge displays, readiness generations, buffering, ADB selection, keyboard and scroll translation, swipe gating, navigation buttons, clipboard bounds, keyboard-handoff ordering, edge-label placement, desk-layout snapping, Wi-Fi address validation, and protocol exchanges against a scripted loopback Android peer. Where a Windows test exists it is ported unchanged. It does not capture input or contact a phone.

## Validation

On 26 September 2026, version 0.1.0 (build 1) was installed locally on a MacBook (built-in Retina display, macOS 26.6.2) and used with a Pixel 11 Pro running Android companion 0.10.32-dev over Wireless ADB. Automated: handshake, heartbeat, pointer demo, and `control_enter_ack` in about 50 ms. Rohit's physical acceptance: crossing the Mac's right edge showed the phone pointer at the Pixel's left edge with the Mac cursor fully hidden; pointer speed felt right; left-click tap and right-click long-press worked; returning restored the Mac cursor in the right place.

On the same day, version 0.2.0 (build 2) added scrolling, horizontal swipes, keyboard handoff, clipboard in both directions, navigation buttons and shortcuts, live speed menus, and the Mac "Phone →" edge hint. The rebuilt app kept its Accessibility permission without a new prompt. Diagnostics showed FoldBridge-keyboard selection and restoration completing in 245–388 ms per handoff. Rohit physically tested most of the new input features and accepted the build as the first Mac release.

Version 0.3.0 (build 3) added the settings window and desk-layout editor. Rohit reviewed the window on the MacBook and moved the phone with it; the running session reconnected with the new layout. Offscreen renders were used to check the design in active, phone-in-control, and phone-above-display states.
