# Contributing to RGBender

Open a GitHub issue for a reproducible problem or a proposed feature. For a code change, fork the repository, create a branch, and submit a pull request against `main`.

## Make a change

1. Follow the [build guide](BUILD.md) and confirm the project builds before editing.
2. Keep the change focused. Use the existing WPF styles and settings storage for changes to the UI.
3. Run the Release build with warnings treated as errors. For hardware changes, test with the affected device when you have access to it.
4. In the pull request, describe what changed and how you verified it. For lighting changes, list the models, selected effects, and the behavior after restart.

GitHub Actions builds the Windows project. Hardware checks run locally with the appropriate devices. When reporting a problem, include the Windows and RGBender versions. Remove private network addresses, device identifiers, credentials, and local file paths from anything you share.

## Code map

| Area | Files |
| --- | --- |
| App lifecycle, appearance, and tray | `App.xaml.cs`, `Appearance.cs`, `TrayIcon.cs` |
| WiZ and screen sync | `MainWindow.xaml.cs`, `WizClient.cs`, `DesktopColorSampler.cs` |
| Fan effects and controller connection | `FanLightingPane.xaml.cs`, `LightingProfiles.cs`, `LightingEngine.cs`, `OpenRgbClient.cs` |
| Settings and profiles | `SettingsStore.cs`, `MainWindow.Profiles.cs`, `SettingsPane.xaml.cs` |
| Hardware sensors | `HardwareMonitor.cs`, `MonitorPane.xaml.cs` |
| Installer | `packaging/Publish-RGBender.ps1`, `packaging/RGBender.wxs` |
