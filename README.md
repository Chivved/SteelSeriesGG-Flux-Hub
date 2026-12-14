# Flux for SteelSeries

Flux is a hub for SteelSeries GG apps. It ships with two apps: **Spectra** for per-key keyboard lighting, and **Ambient**, a customizable media and idle display for the keyboard's OLED screen. Turn apps on and off, see what they're doing, and change every setting from one window. Apps keep running if Flux is closed.

Built and tested on an Apex Pro TKL. Other Apex keyboards with the 128×40 OLED should work too, though Spectra's key editor shows a TKL layout for now. Needs Windows 10 or 11 and SteelSeries GG running.

## Preview

https://github.com/user-attachments/assets/167685c7-33c6-4da3-b445-af051ae13ea0

https://github.com/user-attachments/assets/7d2799a7-bb61-4246-b938-0659ae40b6eb

## Install

1. Download **FluxSetup.exe** from the [latest release](../../releases/latest) and run it.
2. Open **Flux** from the Start menu if it doesn't automatically open.
3. In SteelSeries GG, keep the apps enabled (GG's Engine › Apps list). Turn off GG's own screen apps, like its Now Playing, so they don't fight over the screen.

Setup installs to `C:\Tools\SteelseriesApps` unless you pick another folder, needs no admin rights, and installs Microsoft's .NET 9 Desktop Runtime if it's missing. Updates come through **Check for updates** in Flux (Settings › About, or on an app's page) and keep your settings. New apps added to a release install themselves on Flux's next update check, and any app you removed can be put back from **More apps** on the Apps page (or from its own zip in the release). To remove Flux and all its apps, use **Uninstall Flux** in Flux's Settings, or Windows' Installed apps.

Something broke after an update? Every earlier version stays on the [releases page](../../releases). Download all of that release's files (FluxSetup.exe, updates.json and the zips) into one folder and run FluxSetup.exe from there: it installs that version instead of the latest. Your settings are kept.

Windows may show a SmartScreen warning the first time, because the setup isn't code-signed. Choose **More info › Run anyway**, or build it yourself from this repo.

## Flux

- One card per app: a switch to turn it on or off, and a live status line.
- A settings page for each app, built from the app's own description of its settings: dropdowns, sliders, colour pickers and lists. Changes save as you make them.
- A per-key editor for lighting apps: maximize the window, select keys and give them their own effect, reaction to key presses, idle look and sleep brightness, with a live preview.
- Presets you can save, rename, share as a file and import.
- Runs one screen app at a time automatically, while a lighting app runs alongside.
- Start with Windows, tray icon, restart apps that crash, and one Check for updates that updates Flux and your apps together.

## The apps

**Spectra** (per-key lighting)
- Effects: Solid, Spectrum (the rainbow or your own colours), Color Fusion, Rainbow split, Snowfall, and an Audio visualizer with seven styles.
- Reactive keys that light up when pressed, an idle effect after a few minutes away, and a dimmer while the monitor sleeps.
- Every key can have its own effect and settings.

**Ambient** (OLED screen)
- What's playing from any player, Spotify included, with smooth scrolling, a pause icon and your choice of font. Streaming services' names ("Prime Video: …", "… - YouTube") are left out of titles.
- An idle clock or retro animations when nothing plays, and audio visualizers, including two 3D flights through music (Descent and Terrain) and a 3D title: the track's name (or your own text) in solid 3D letters that bounce, spin, wave, orbit and fly with the music.
- Utility screens: system monitor, network monitor (with a download tracker), focus timer, weather, world clock, GG Sonar mixer and device batteries.
- Status icons for Caps Lock, Num Lock, a muted mic and new notifications.
- A volume readout when you turn the wheel, and keys to cycle through screens.

## Make your own app

Any app that follows [STEELSERIES_APP_SETUP.txt](STEELSERIES_APP_SETUP.txt) shows up in Flux, with a settings page built from its `config.schema.json`. The two apps here are working examples.

## Build

Each app builds with `publish.ps1` in its folder (.NET 9 SDK). `Setup` builds the installer. A tag like `v1.2.0` runs the release workflow, which builds everything and publishes the release.

## Credits

Made by Chivved, with [Claude](https://claude.ai) (Anthropic) as coding partner.

## License

[MIT](LICENSE)
