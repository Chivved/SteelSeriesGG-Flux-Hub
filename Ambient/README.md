# Ambient

Customizable media and idle display for the 128×40 OLED screen of a SteelSeries keyboard. It replaces GG's own Now Playing: turn that one off in GG so they don't fight over the screen.

- **Every player**, Spotify's desktop app included, from Windows' media controls. With several open, Spotify wins (optional), then whatever started playing last.
- **Drawn pixel by pixel:** smooth scrolling titles, a slide-in on each new track, a pause icon, a progress bar, and any installed font.
- **When nothing plays:** a clock or an animation, instead of handing the screen back to GG.
- **Animations:** cube, starfield, tunnel, wave, plasma and dot matrix, for the idle screen or while music plays.
- **Audio visualizers:** a spectrum analyzer, a 2000s hi-fi display, and two 3D flights: **Descent** (an endless fall through a wireframe wormhole) and **Terrain** (a low flight up a valley whose mountains are shaped by the music).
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

## Troubleshooting

| | |
|---|---|
| Spotify never shows | In Spotify, turn on Settings › Display › **Show desktop overlay when using media keys**. |
| The screen flickers between two things | GG's own Now Playing, or another screen app, is also on. Turn it off. |
| A setting does nothing | Edit `app\config.json`, not the default in the project folder. Check `app\log.txt`. |

## Building

`publish.ps1` builds `app\Ambient.exe` (needs the .NET 9 SDK). It stops a running copy and restarts it; your `app\config.json` is never overwritten.

## Code

| File | |
|---|---|
| `Program.cs` | Single instance, `--stop`, `--preview`, and the main loop. |
| `Media.cs` | Players from Windows' media controls, and which one to show. |
| `Render.cs` | Fonts, the 128×40 canvas, track info, clock and transitions. |
| `Animations.cs`, `Visualizer.cs`, `AudioCapture.cs` | Animations, visualizers, and listening to what's playing. |
| `Descent.cs`, `Terrain.cs`, `Listener.cs` | The two 3D flights, and how they hear the music. |
| `Volume.cs`, `CoreAudio.cs` | The volume readout. |
| `Hotkeys.cs` | Cycle keys. |
| `Config.cs`, `GameSense.cs`, `Status.cs`, `Log.cs`, `Preview.cs` | Settings, talking to GG, `status.json`, `log.txt`, previews. |
