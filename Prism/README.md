# Spectra

Per-key lighting for SteelSeries keyboards, through SteelSeries GG. It only drives the keys, so it runs alongside a screen app. The project folder and exe are named `Prism`.

## Effects

- **Solid**: one colour.
- **Spectrum**: colour bands rolling across the keyboard, either the rainbow or your own 2 to 6 colours, with blend, hold, direction and size settings. This is the default.
- **Color Fusion**: the top and bottom halves in two colours with a sweep, in three motions (Flow, Fade, Sweep).
- **Rainbow split**: a band sweeps out from the middle of the keyboard to both edges.
- **Snowfall**: flakes drifting down over a dark sky.
- **Audio visualizer**: the keyboard reacts to sound. Styles: Meter, Bars, Center, Scroll, Scroll (auto level), Pulse and Ripple. Pulse and Ripple have their own shape, colour and beat settings. It listens to every output device by default (Sonar included), or the default output or your mic. With no sound the keys show the idle colour.

Every moving effect has its own speed and a Defaults button.

## Layers

From bottom to top:

- **Active**: the effect the keyboard normally shows.
- **Reactive**: keys light up when pressed, in one colour or cycling through Spectrum's colours, then fade back.
- **Idle**: another effect fades in after a few minutes without typing. Any key brings Active back.
- **Sleep**: dims or turns off the lights while Windows has the monitor off.

Any key can have its own look on each layer, with its own effect settings. Set this up in Flux's key editor (maximize Flux).

## Settings

Change them in Flux. They live in `app\config.json`, which applies within a second of saving. The default file (`config.json` here) explains every setting in comments, and `config.schema.json` describes each one for Flux.

## Command line

| | |
|---|---|
| `Prism.exe` | Run (one copy only). |
| `Prism.exe --stop` | Stop the running copy and hand the lighting back to GG. |
| `Prism.exe --layout [file]` | The keyboard layout as JSON, for the key editor. |
| `Prism.exe --preview <file> [--config <file>] [--layer active\|idle\|reactive\|sleep]` | Render frames of a layer, for the key editor's preview. |

## Performance

Runs at below-normal priority and sends a frame only when the picture changes. Still effects check 4 times a second; moving ones run at 30 fps. Audio is only captured while the visualizer is on show.

## Building

`publish.ps1` builds `app\Prism.exe` (needs the .NET 9 SDK). It stops a running copy first and restarts it afterwards. Your `app\config.json` is never overwritten.

## Code

| File | |
|---|---|
| `Program.cs` | Single instance, `--stop`, and the main loop. |
| `Config.cs` | Reading and checking `config.json`, including per-key settings. |
| `Effects.cs` | The effects. |
| `AudioVisualizer.cs`, `AudioInput.cs`, `CoreAudio.cs` | The audio visualizer and listening to audio. |
| `Layers.cs` | Putting Active, Idle, Reactive and Sleep together. |
| `KeyInput.cs`, `SystemWatch.cs` | Key presses, and the monitor turning off. |
| `Editor.cs` | `--layout` and `--preview` for Flux's key editor. |
| `GameSense.cs`, `Status.cs`, `Log.cs` | Talking to GG, `status.json`, `log.txt`. |
