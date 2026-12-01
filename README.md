<img src="src/RGBender/Assets/RGBender.png" alt="RGBender bulb logo" width="72" />

# RGBender

RGBender is a Windows x64 desktop app for WiZ lighting, Gigabyte fan LEDs, and live hardware monitoring. It uses C# and Windows Presentation Foundation on .NET 10.

## Features

- **WiZ lights** discovers compatible bulbs on the local network. Set power, color, and brightness for each bulb, assign left and right positions, or sync bulb colors to the primary display.
- **Music Sync** drives WiZ bulbs and mapped fans together using the default Windows audio output. Brightness follows the sound level and fades as the audio gets quieter. **WiZ Screen Sync** follows the primary display at 100% brightness while the fans run their selected effect. **Screen + Music Sync** uses screen colors on assigned WiZ bulbs and audio-reactive colors on mapped fans, with the same audio-driven brightness on both. Blackout switches both groups off and restores their previous state on demand.
- **Fan lighting** controls LEDs on mapped Gigabyte RGB and ARGB headers. Effects include Static, Breathing, Pulse, Spectrum, Wave, Color Fade, Chase, and Off. The speed slider shows the duration of a full cycle. Fan speed is managed separately by the motherboard.
- **Lighting profiles** save WiZ and fan lighting together. RGBender restores active settings at launch and can continue playback in the system tray.
- **Hardware monitor** groups live CPU, GPU, memory, storage, and network readings. Available sensors vary by hardware and drivers.

Razer lighting is disabled in 0.2.8. Existing Razer settings are retained for compatibility with previous installs.

## Install and use

Open the Windows x64 MSI from [Releases](../../releases) when an installer is available, or [build one locally](BUILD.md). The MSI installs per user and includes the RGBender runtime, a private OpenRGB engine, and dependency notices. Local builds are unsigned.

In **WiZ lights**, enable local communication in the WiZ app, then discover your bulbs or add them by private IPv4 address. In **Fan lighting**, map the header that is physically connected to your fan LEDs and enter the actual LED count for an addressable header. Use **Apply and save** to remember the effect on that output.

In **Lighting sync** on the **WiZ lights** tab, choose **Music sync**, **WiZ screen sync**, **Screen + music sync**, or **Blackout**. Choosing a sync mode replaces the active mode. Assign at least one WiZ bulb to a screen edge to use either screen mode. **Restore lighting** ends a blackout. The fan tab has a shortcut to Music Sync.

In **Settings**, enable Windows startup to restore lighting when you sign in, or turn off WiZ and fan lighting at Windows sign-out or shutdown. Animated effects and sync run while RGBender is active in the tray. Settings and profiles stay in `%AppData%\RGBender` when you update the app.

## Develop and contribute

The Windows app lives in [src/RGBender](src/RGBender). Open `RGBender.slnx` from the repository root to work on the app.

- [Build from source](BUILD.md)
- [Contributing guide](CONTRIBUTING.md)
- [Changelog](CHANGELOG.md)
- [Performance reports and benchmarks](reports/performance/README.md)
- [Project license](LICENSE) and [third-party notices](packaging/ThirdPartyNotices.txt)

RGBender source and documentation use the MIT License. OpenRGB and LibreHardwareMonitor retain their upstream licenses.
