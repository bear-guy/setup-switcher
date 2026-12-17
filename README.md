# Setup Switcher

A small Windows tray app to switch between display setups, for example between the desk monitors
and a TV.

- **Presets** for the whole setup: which displays to turn on and off, which one becomes the main
  display, the resolution, refresh rate, scale and HDR of each display, and the default playback
  and recording devices. For example *TV*: TV on as the main display at 4K 120 Hz with HDR,
  desk monitors off, sound to the TV; *Desk*: the opposite. Pick one from the tray menu, or let a
  click on the tray icon go to the next preset or switch between two.
- **Turn any display on or off** from the tray menu or the Settings window. Each time Setup Switcher
  turns a display off, its resolution, refresh rate, HDR state and position are saved, and they
  are restored when it is turned back on.
- **Windows go back where they were.** For each set of displays that are on, Setup Switcher remembers
  where the windows are and puts them back when that set comes back, e.g. Discord on the right
  monitor at the desk. Windows opened or closed in between are left as they are; a program that
  was closed and opened again goes back to its place if that is unambiguous. After Windows starts,
  the windows of the last session go back to their places as the programs open them (for 5
  minutes after signing in).

(Formerly called TV Toggle.)
- **Change the resolution, refresh rate, scale and HDR** of any display from the Settings window.
  A new resolution or refresh rate goes back by itself after 15 seconds unless you keep it.
- **Keep the TV's audio output active.** While the TV is the default playback device, Setup Switcher
  plays an inaudible stream to it, so its HDMI audio never goes idle. Without this, Windows stops
  the HDMI audio when nothing is playing, and Dolby Atmos / DTS:X need a moment to start again:
  the beginning of sounds is cut off and the soundbar shows its format banner again.

No installation and no dependencies: it is built with the C# compiler that ships with the
.NET Framework on every Windows 10/11 PC.

## Build

```powershell
.\build.ps1
```

This creates `SetupSwitcher.exe` next to the sources. `.\build.ps1 -Out test.exe` builds under another
name, for example while `SetupSwitcher.exe` is running.

## Use

Run `SetupSwitcher.exe`. It stays in the notification area and starts with Windows (this can be turned
off in the menu or in Settings).

- **Left-click** the tray icon: opens Settings. This can be changed in *Settings > General* to:
  show the menu; turn a chosen display on or off (if it is the only display that is on, the
  others are turned on instead); apply the next preset (in the order of the Presets tab); or
  switch between two chosen presets. The preset in use is recognized by which displays are on,
  the main display and the playback device.
- **Right-click**: menu with turning the chosen display on or off, *Displays* (turn any display
  on or off), the presets (the one in use is ticked), the TV audio status, *Keep TV audio
  active*, the *TV audio device*, *Settings...*, *Start with Windows* and *Exit*.
- **Settings** window:
  - *Presets*: create, copy, rename, reorder and delete presets. *New from current setup* makes a
    preset of what is set now. For each display choose *Turn on*, *Turn off* or *Don't change*,
    tick the main display, choose its resolution, refresh rate, scale and HDR (each can be
    *Don't change*), and choose the playback and recording device. *Use current setup* fills the
    selected preset from the current state; *Apply now* applies it. The first time, a *Desk* and
    a *TV* preset are made from the desk displays in `settings.ini`. The choices of a display that
    is off are the ones remembered from the last time it was on.
  - *Displays*: turn the selected display on or off, and change its resolution, refresh rate,
    scale and HDR. Shows current and saved settings of each display.
  - *TV Audio*: turn the keep-alive on or off, choose the playback device, keep it active only
    while it is the default device or whenever it is connected, and choose the signal (a faint
    -96 dB signal, needed for Dolby Atmos, or digital silence). Shows the live status and the log.
  - *General*: what a click on the tray icon does, putting windows back (on/off, *Forget window
    positions*), start with Windows, and where the settings are stored.

Window positions are saved right before Setup Switcher changes the displays, every 30 seconds and
when signing out or shutting down, and put back about 1.5 and 4.5 seconds after the displays
changed (also when they were changed outside Setup Switcher, while it is running). After Windows
starts, each window of a program that had one in the last session is put back when it appears,
matched by program and window class (a window with the same title first), and once more 4 seconds
later; then it is left alone. This happens only in the first 5 minutes after signing in, not when
only Setup Switcher is restarted.

Command line (do it once and exit):

```text
SetupSwitcher.exe toggle | on | off [<ID>]   a display (without ID: the one chosen for the click;
                                        IDs are listed by "status")
SetupSwitcher.exe set <ID> [3840x2160] [120Hz] [150%] [hdr=on|off]
                                        change the resolution, refresh rate, scale or HDR of a display
SetupSwitcher.exe modes [<ID>]               list the resolutions, refresh rates and scales
SetupSwitcher.exe preset "<NAME>"            apply a preset
SetupSwitcher.exe next                       apply the next preset, as a click would
SetupSwitcher.exe presets                    list the presets
SetupSwitcher.exe status | save              list the displays | save the settings of those that are on
```

Add `--dry-run` to have Windows only validate a display change (scale, HDR and audio devices are
only checked).

## Files next to the exe

| File | What it is |
| --- | --- |
| `settings.ini` | Click action (`click`, `toggleDisplay`, `clickPresetA`, `clickPresetB`), the preset in use (`lastPreset`), TV audio settings (`keepAudio`, `audioDevice`, `audioSignal`, `audioWhen`) and the desk displays used for the first presets (`main`) |
| `presets.ini` | Presets (`on`, `off`, `primary`, `audioOut`, `audioIn`, and `res.<ID>`, `hz.<ID>`, `scale.<ID>`, `hdr.<ID>` for each `[name]`) |
| `state\<ID>.txt` | Saved settings of each display, written when Setup Switcher turns it off |
| `state\<ID>.modes` | Resolutions, refresh rates and scales of each display, remembered for presets |
| `state\<IDs>.windows` | Window positions for each set of displays that are on (e.g. `DELA1E7+DELD0D9.windows`) |
| `audio-keepalive.log` | What the TV audio keep-alive did |

## Sources

| File | Contents |
| --- | --- |
| `SetupSwitcher.cs` | Turning displays on and off, tray icon, Settings window |
| `Presets.cs` | Presets: storage, applying, which one is in use |
| `DisplaySettings.cs` | Resolution, refresh rate, scale and HDR of each display |
| `WindowLayouts.cs` | Window positions for each set of displays |
| `AudioDevices.cs` | Lists audio devices and sets the Windows default device |
| `AudioKeepAlive.cs` | TV audio keep-alive (Windows Core Audio / WASAPI) |
| `build.ps1` | Build script |
| `make-icon.ps1`, `tv.ico` | App icon |
