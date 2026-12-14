# Ambient

Customizable media and idle display for the 128×40 OLED screen of a SteelSeries keyboard. It replaces GG's own Now Playing: turn that one off in GG so they don't fight over the screen.

- **Every player**, Spotify's desktop app included, from Windows' media controls. With several open, Spotify wins (optional), then whatever started playing last.
- **Drawn pixel by pixel:** smooth scrolling titles, a slide-in on each new track, a pause icon, a progress bar, and any installed font.
- **When nothing plays:** a clock or an animation, instead of handing the screen back to GG.
- **Animations:** cube, starfield, tunnel, wave, plasma and dot matrix, for the idle screen or while music plays.
- **Audio visualizers:** a spectrum analyzer, a 2000s hi-fi display, and two 3D flights: **Descent** (an endless fall through a wireframe wormhole) **Terrain** (a low flight up a valley whose mountains are shaped by the music), and **3D title**: the track's title in solid 3D letters that bounce, pump and turn with the music, as you watch from ever-changing angles. Its motion: **spin** (a word at a time, flipping over to the next), **wave** (the title marches across in a 3D wave), **orbit** (on a turning carousel), **fly** (words fly in and rush past) or **auto** (takes turns). It can spell the title, the artist or both, or your own text, in a font of your choice, leaves out tags like "(Official Video)", and shows the time when nothing plays.
- **Utility screens**, each with its own settings:
  - **System monitor:** CPU, GPU, RAM and VRAM load as bars or graphs, CPU/GPU temperatures, and game FPS.
  - **Network monitor:** download and upload speed with a two-minute graph, and your ping. The **downloads** layout is a download tracker: how much the current download has brought in, for how long, and its average and top speed (then the last one, once it's done).
  - **Focus timer:** Pomodoro (work, breaks, long break), stopwatch or countdown, run from hotkeys. When time's up it flashes over any screen.
  - **Weather:** now, the next hours and the next days for any city, from [Open-Meteo](https://open-meteo.com) (free, no account). Flux's **Find** button picks the exact place.
  - **World clock:** the time in up to three places, with optional names, as a list or one big clock at a time.
  - **Sonar:** SteelSeries GG Sonar's mixer: each channel's name, volume and mute (Game, Chat, Media and Mic by default; Master and Aux optional), and ChatMix. Muted channels show their name lit and the bar crossed out. Read-only, from Sonar's own local web server.
  - **Battery:** wireless devices' batteries: Bluetooth devices that report one to Windows, Logitech wireless devices on a Lightspeed or Unifying receiver (or their cable; G HUB doesn't need to run), and SteelSeries Arctis wireless headsets (Nova 7 family, Nova 5, Nova Pro Wireless, Arctis 7+) on their dongle or base station. Pick devices in Flux from the ones Ambient has found, or show them all.
- **Status icons:** Caps Lock, Num Lock, a muted microphone and new Windows notifications, as small icons on the right. Track info, the clock and the utility screens make room for them only while one is lit; animations and visualizers stay clean unless **Over every screen** is on. New notifications (the pop-ups apps like Discord show in the corner of Windows) can also show on the screen with the app, title and text, from every app or the ones you pick.
- **Volume readout** in a car-stereo style when you turn the volume wheel.
- **Cycle keys:** step through screens with keys of your choice (F13–F24, which GG can bind to SteelSeries key combinations).

## Settings

Change them in Flux. They live in `app\config.json` and apply within a second. The default file (`config.json` here) has a comment on every setting.

## Command line

| | |
|---|---|
| `Ambient.exe` | Run (one copy only). |
| `Ambient.exe --stop` | Stop and hand the screen back to GG. |
| `Ambient.exe --preview <folder>` | Render the screens to PNG files. |
| `Ambient.exe --probe <file>` | Write what the system monitor, network monitor, weather, Sonar and battery screens can read on this PC. |

## Troubleshooting

| | |
|---|---|
| Spotify never shows | In Spotify, turn on Settings › Display › **Show desktop overlay when using media keys**. |
| The screen flickers between two things | GG's own Now Playing, or another screen app, is also on. Turn it off. |
| No CPU temperature | Windows can't read it without a driver. Run [HWiNFO](https://www.hwinfo.com) with Settings › **Shared Memory Support** on. |
| FPS shows `--` | It comes from RivaTuner Statistics Server (installed with MSI Afterburner). Keep RTSS running; FPS is for the game in front. |
| The playing screen doesn't change | While music is paused the track info shows (with the time blinking) whatever screen you picked, for `idleAfterPauseSeconds`; then the idle screen takes over. Press play to see the playing screen. |
| Sonar shows "Sonar not running" | Sonar has to be on in GG (GG › Sonar). It's found again on its own after GG restarts. |
| A device's battery doesn't show | Only Bluetooth devices that report a battery to Windows, Logitech devices on a receiver, and the SteelSeries headsets listed above. A wireless device that's asleep shows up once it wakes. `--probe` lists what was found. GG can stay open. |
| Notifications never show | Windows has to allow it: Settings › Privacy & security › Notifications, **Let apps access your notifications**. Some Windows versions only let apps installed from the Store read notifications; `app\log.txt` says so if that's the case. |
| The mic icon doesn't match my headset's mute button | It shows Windows' recording device mute and Sonar's Mic mute. Some headsets mute inside the headset without telling Windows. |
| The screen says SCREEN ERROR | A screen hit something it couldn't draw. It keeps trying, and `app\log.txt` has the details. |
| A setting does nothing | Edit `app\config.json`, not the default in the project folder. Check `app\log.txt`. |

## Building

`publish.ps1` builds `app\Ambient.exe` (needs the .NET 9 SDK). It stops a running copy and restarts it; your `app\config.json` is never overwritten.

## Code

| File | |
|---|---|
| `Program.cs` | Single instance, `--stop`, `--preview`, `--probe`, and the main loop. |
| `Media.cs` | Players from Windows' media controls, and which one to show. |
| `Render.cs` | Fonts, the 128×40 canvas, track info, clock and transitions. |
| `Animations.cs`, `Visualizer.cs`, `AudioCapture.cs` | Animations, visualizers, and listening to what's playing. |
| `Descent.cs`, `Terrain.cs`, `Listener.cs` | The two 3D flights, and how they hear the music. |
| `Text3D.cs` | The 3D title: the title font's pixels extruded into solid letters, ray cast per pixel, and its motion modes. |
| `Volume.cs`, `CoreAudio.cs` | The volume readout. |
| `Hotkeys.cs` | Cycle keys. |
| `Utility\UtilityScreens.cs` | Drawing the utility screens. |
| `Utility\SystemStats.cs`, `NetStats.cs` | System and network readings, from Windows' own counters (no drivers, no packet capture), and the download tracker. |
| `Utility\Sonar.cs`, `Battery.cs` | GG Sonar's mixer (read-only), and battery levels from Windows (Bluetooth), Logitech HID++ and SteelSeries headsets' HID status message. |
| `Detected.cs` | `detected.json`: devices, adapters and apps Ambient found, which Flux lists in its dropdowns. |
| `Indicators.cs` | Status icons: Caps/Num Lock (GetKeyState, no keyboard hook), mic mute, and Windows notifications (UserNotificationListener). |
| `Utility\FocusTimer.cs`, `Weather.cs` | The focus timer, and the Open-Meteo weather client. |
| `Config.cs`, `GameSense.cs`, `Status.cs`, `Log.cs`, `Preview.cs` | Settings, talking to GG, `status.json`, `log.txt`, previews. |
