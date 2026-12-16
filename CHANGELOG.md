# Changelog

## 0.2.23

- Restore the previous screen sync brightness curve after user feedback.

## 0.2.22

- Raise screen sync brightness for ordinary display colors while keeping dark edges dim.
- Show when an edge is dark or screen capture is blocked.

## 0.2.21

- Check GitHub for stable releases from Settings, download the Windows x64 installer with progress, and verify its SHA-256 before running it.
- Keep the local installer picker available. In-app updates preserve saved lighting and preferences.

## 0.2.20

- Add a saved fan LED toggle that works during either Screen Sync or Music Sync.
- Restore the selected fan effect when unmuting during Screen Sync or when stopping sync.

## 0.2.19

- Highlight the active sync button.
- Keep Screen Sync on WiZ and offer Music Sync with mapped fan LEDs synced or temporarily off.
- Boost saturation on colorful screen edges while preserving the screen-driven brightness.

## 0.2.18

- Dim WiZ bulbs with dark screen colors instead of converting shadows into bright white.
- Use the WiZ white emitter for brighter tones and show the current left and right screen brightness.

## 0.2.17

- Retry interrupted WiZ commands during sync while the other lights keep running.

## 0.2.16

- Improve screen color sampling at the left and right edges and use the WiZ white emitter for neutral tones.
- Add a WiZ-only Music Sync option, label the shared audio mode All Lights Sync, and remove the manual Blackout button.

## 0.2.15

- Limit Screen Sync to assigned WiZ bulbs so mapped fans continue playing their selected effects.
- Make Music Sync follow loud and quiet passages smoothly.
- Add Screen + Music Sync with screen colors on WiZ, music colors on fans, and common audio-driven brightness.

## 0.2.14

- Make Music Sync pulse both WiZ bulbs and mapped fans from 0 to 100 percent brightness using the same color and beat envelope.
- Fade Music Sync to off in silence and display live music brightness in Lighting sync.

## 0.2.13

- Add Music Sync for WiZ bulbs and mapped fan LEDs using Windows playback audio.
- Run Screen Sync on assigned WiZ bulbs and mapped fans. Both sync modes automatically use 100% brightness.
- Add a shared Blackout control with restoration. Extend the Windows sign-out and shutdown setting to WiZ.
- Confirm full per-LED fan frames, including a two-color Wave.

## 0.2.12

- Replace the Windows color dialog with a theme-matched RGBender picker for WiZ and fan lighting.
- Pause Hardware Monitor polling while its tab is hidden or the app is minimized. Resume readings automatically when visible.

## 0.2.11

- Center the RGBender wordmark and style the title bar to match the active theme.
- Refine navigation, action buttons, and settings controls in both themes.

## 0.2.10

- Hide the saved-profile dropdown and actions when no lighting profiles exist.

## 0.2.9

- Show progress and allow cancellation during WiZ commands.
- Confirm power, color, and brightness with the bulb before saving changes. Report offline and unconfirmed commands and let users reconnect.

## 0.2.8

- Removed the Razer lighting tab and disabled Razer detection and playback. Existing Razer settings remain available for compatibility.
- Retained WiZ lighting, Gigabyte fan controls, saved profiles, and grouped hardware readings.

## 0.2.7

- Changed the fan speed range to 120 seconds per cycle at 5% and 8 seconds at 100%.
- Added the full cycle period to the fan speed control.

## 0.2.6

- Added named lighting profiles and background startup at Windows sign-in.
- Added configurable fan transition smoothing and improved WiZ screen-sync smoothing.
