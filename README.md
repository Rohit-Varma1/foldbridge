# FoldBridge

Shared mouse and keyboard control between a Windows or macOS computer and an Android phone. The phone works as an additional screen: the pointer moves from a monitor edge onto the phone, where clicks, drags, scrolling and typing act on Android directly. Input is transferred; the screen is not mirrored.

## Architecture

- **Desktop:** Windows (C# and .NET 8, with a WPF settings app and a visual display-layout editor) and macOS (Swift menu-bar app with trackpad gestures). Global input hooks are active only while the phone holds control, and the phone's position is resolved against the actual monitor layout.
- **Transport:** ADB over USB or Wi-Fi, carrying a framed protocol with handshake, heartbeat and display geometry, and port forwards that are owned and cleaned up on exit.
- **Android (Kotlin):** an accessibility service converts pointer events into taps, long presses, held drags and swipes. A dedicated input method commits text, editing keys and clipboard shortcuts to the focused field. The previous keyboard is restored on every return to the desktop.

## Technical highlights

- **Multi-monitor edge handoff,** including laptop → phone → external monitor chains, cursor confinement and a phone positioned across the seam between two displays.
- **Native-feeling input.** Mouse thumb buttons map to Back and Recents, middle-click to Home with a held-wheel flick for Back, and macOS three-finger swipes to Home, Recents and Back, calibrated from recorded gestures.
- **Fail-safe behaviour.** An emergency stop, guaranteed keyboard restoration, and generated scrolling kept clear of Android's system-navigation regions.

## Tests

| Suite | Tests | Command |
|---|---|---|
| Android unit tests | 98 | `./gradlew testDebugUnitTest` |
| Edge handoff (.NET, cross-platform) | 87 | `cd windows/FoldBridge.Windows.Tests && dotnet run` |
| macOS | 91 | `cd macos && ./test.sh` |

## Development process

Built with AI coding agents (Claude Code and OpenAI Codex) working from milestone specifications I wrote. Each milestone was reviewed by a second model and accepted only after verification on the physical phone and monitors. The milestone history is in [DEVELOPMENT_LOG.md](DEVELOPMENT_LOG.md).
