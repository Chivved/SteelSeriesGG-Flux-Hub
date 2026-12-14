# Flux

The hub for SteelSeries GG apps. It finds every app in its apps folder, turns them on and off, shows what they're doing, and edits their settings. Apps run on their own, so they keep running if Flux is closed.

## Using it

**Apps tab:** one card per app. The switch turns it on or off; the line under the name is its live status. Click the card for its page.

**An app's page:**
- Its status, plus Restart, Folder, Log and config.json buttons, and Check for updates for the apps that come with Flux.
- Its settings, saved as you change them. Reset to Default asks first and keeps your presets.
- Delete (the trash icon) stops the app, removes it from GG and deletes its folder, after asking.

**Key editor** (lighting apps such as Spectra): maximize the window. Select keys on the keyboard, pick a tab (Active, Reactive, Idle, Sleep) and give those keys their own look; the preview shows it live. Copy and paste a key's settings, and Undo changes since you opened the editor.

**Presets:** save the whole keyboard (keys included) under a name, and load it from the box. The ⋯ menu has Save as new, Rename, Delete, **Share preset** (saves a `.fluxpreset` file to send) and **Import preset**.

**Settings tab:**

| Setting | Default | |
|---|---|---|
| Start with Windows | off | Opens Flux when you sign in. |
| Start hidden in the tray | on | At sign-in, stay in the tray. |
| Turn on my apps | on | Start the apps you left on when Flux starts. |
| Close to tray / Minimize to tray | on / off | Where the X and minimize send Flux. |
| Restart apps that crash | on | Up to 3 times in 10 minutes. |
| Apply changes automatically | on | Off adds an Apply button. |
| One screen app at a time | on | Turning on a screen app turns the other screen apps off. Lighting apps aren't affected. |
| Apps folder | where Flux is installed | Where to look for apps. |

**Uninstall Flux** deletes Flux and every app in its apps folder (settings, presets and logs included), removes them from GG, and removes Flux's shortcuts and Start with Windows. It asks you to type DELETE first.

About has **Check for updates**: it installs a newer Flux or app from the latest GitHub release (checked by SHA-256), keeps your settings, and reopens where you were.
Checking there also updates every installed app that comes with Flux (ones that were running come straight back up), and adds any new app in the release that you've never had; apps you deleted stay deleted. Each app's page still has its own Check for updates. They're listed under **More apps** on the Apps page with an Install button, and **Check for apps** there looks again.

## Command line

| | |
|---|---|
| `Flux.exe` | Open Flux, or bring the running copy to the front. |
| `Flux.exe --tray` | Start in the tray. |
| `Flux.exe --exit` | Close Flux. Apps keep running. |

## Adding your own app

Put it in the apps folder as `<Name>\app\<Name>.exe` following [STEELSERIES_APP_SETUP.txt](../STEELSERIES_APP_SETUP.txt). Flux reads its name and description from the exe, its icon from `icon.png`, its status from `status.json`, and builds its settings page from `config.schema.json`. The guide lists the schema hints Flux understands (groups, tabs, conditional rows, colour pickers, the key editor and presets).

## Building

`publish.ps1` builds `hub\Flux.exe` (needs the .NET 9 SDK). It closes a running Flux first and reopens it in the tray. `make-icon.ps1` regenerates the icon in `Assets\`.

## Code

| File | |
|---|---|
| `App.xaml.cs` | Command line, single instance, startup and exit. |
| `Hub.cs` | Finding apps, the status tick, start / stop / restart, one screen app at a time, crash restarts. |
| `AppProcess.cs` | Starting and stopping app processes. |
| `MainWindow.xaml(.cs)` | The window: apps list, app page, settings, key editor and prompts. |
| `SettingsForm.cs` | A settings page built from `config.schema.json`, and saving to `config.json`. |
| `KeyEditor.cs`, `KeyboardView.cs` | The per-key editor, presets and live preview. |
| `ConfigFile.cs` | Reading and writing `config.json` without losing its comments. |
| `ColorPicker.cs` | The colour picker. |
| `PlaceWindow.cs`, `DialogWindow.cs` | The weather place finder, and the dark title bar and frame small windows share with the main one. |
| `Updater.cs` | Check for updates. |
| `HubSettings.cs`, `Tray.cs`, `Theme.xaml` | Flux's own settings, the tray icon, and the look. |
