# Contributing to RGBender

Open a GitHub issue for a reproducible problem or a proposed feature. For a code change, fork the repository, create a branch, and submit a pull request against `main`.

## Make a change

1. Follow the [build guide](BUILD.md) and confirm the project builds before editing.
2. Keep the change focused. Use the existing WPF styles and settings storage for changes to the UI.
3. Run the Release build with warnings treated as errors. For hardware changes, test with the affected device when you have access to it.
4. In the pull request, describe what changed and how you verified it. For lighting changes, list the models, selected effects, and the behavior after restart.

GitHub Actions builds the Windows project. Hardware checks run locally with the appropriate devices. When reporting a problem, include the Windows and RGBender versions. Remove private network addresses, device identifiers, credentials, and local file paths from anything you share.

## Code map

| Area | Location |
| --- | --- |
| WPF screens, dialogs, and theme | [Views](src/RGBender/Views) and [Controls](src/RGBender/Controls) |
| WiZ commands and screen sampling | [WiZ](src/RGBender/Lighting/WiZ) and [ScreenSync](src/RGBender/Lighting/ScreenSync) |
| Fan effects and controller connection | [Lighting](src/RGBender/Lighting) and [OpenRgb](src/RGBender/Lighting/OpenRgb) |
| Active settings and saved profiles | [Settings](src/RGBender/Settings) and [MainWindow.Profiles.cs](src/RGBender/Views/MainWindow.Profiles.cs) |
| Hardware sensor collection | [Monitoring](src/RGBender/Monitoring) |
| Windows tray, startup, and update integration | [Platform/Windows](src/RGBender/Platform/Windows) |
| Installer scripts and packaging assets | [packaging](packaging) |
