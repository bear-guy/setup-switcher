# TV Toggle

A small Windows tray app for a PC that is connected to a TV as a "3rd display".

- **Turn the TV on and off as a display** with one click on the tray icon. Each time it is turned
  off, its resolution, refresh rate, HDR state and position are saved, and they are restored when
  it is turned back on.
- **Presets** for the whole setup: which displays to turn on and off, which one becomes the main
  display, the resolution, refresh rate, scale and HDR of each display, and the default playback
  and recording devices. For example *TV*: TV on as the main display at 4K 120 Hz with HDR,
  desk monitors off, sound to the TV; *Desk*: the opposite. Pick one from the tray menu.
- **Turn any display on or off**, not only the TV, from the tray menu or the Settings window.
  Its settings are restored the same way when it comes back on.
- **Change the resolution, refresh rate, scale and HDR** of any display from the Settings window.
  A new resolution or refresh rate goes back by itself after 15 seconds unless you keep it.
- **Keep the TV's audio output active.** While the TV is the default playback device, TV Toggle
  plays an inaudible stream to it, so its HDMI audio never goes idle. Without this, Windows stops
  the HDMI audio when nothing is playing, and Dolby Atmos / DTS:X need a moment to start again:
  the beginning of sounds is cut off and the soundbar shows its format banner again.

No installation and no dependencies: it is built with the C# compiler that ships with the
.NET Framework on every Windows 10/11 PC.

## Build

```powershell
.\build.ps1
```

This creates `TvToggle.exe` next to the sources. `.\build.ps1 -Out test.exe` builds under another
name, for example while `TvToggle.exe` is running.

## Use

Run `TvToggle.exe`. It stays in the notification area and starts with Windows (this can be turned
off in the menu or in Settings).

- **Left-click** the tray icon: turn the 3rd display on or off. If only 3rd displays are on (after
  a TV preset), it turns the main displays back on and the 3rd display off.
- **Right-click**: menu with the toggle, *Displays* (turn any display on or off), the presets,
  the TV audio status, *Keep TV audio active*, the *TV audio device*, *Settings...*,
  *Start with Windows* and *Exit*.
- **Settings** window:
  - *Presets*: create, copy, rename, reorder and delete presets. For each display choose *Turn on*,
    *Turn off* or *Don't change*, tick the main display, choose its resolution, refresh rate,
    scale and HDR (each can be *Don't change*), and choose the playback and recording device.
    *Use current setup* fills a preset from the current state; *Apply now* applies it. The first
    time, a *Desk* and a *TV* preset are made from the main displays in `settings.ini`. The
    choices of a display that is off are the ones remembered from the last time it was on.
  - *Displays*: choose which displays are main displays (the toggle leaves them on); every other
    display is a 3rd display. Turn the selected display on or off, and change its resolution,
    refresh rate, scale and HDR. Shows current and saved settings of each display.
  - *TV Audio*: turn the keep-alive on or off, choose the playback device, keep it active only
    while it is the default device or whenever it is connected, and choose the signal (a faint
    -96 dB signal, needed for Dolby Atmos, or digital silence). Shows the live status and the log.
  - *General*: start with Windows, and where the settings are stored.

Command line (do it once and exit):

```text
TvToggle.exe toggle | on | off      the 3rd display
TvToggle.exe on <ID> | off <ID>     one display (IDs are listed by "status")
TvToggle.exe set <ID> [3840x2160] [120Hz] [150%] [hdr=on|off]
                                    change the resolution, refresh rate, scale or HDR of a display
TvToggle.exe modes [<ID>]           list the resolutions, refresh rates and scales
TvToggle.exe preset "<NAME>"        apply a preset
TvToggle.exe presets                list the presets
TvToggle.exe status | save
```

Add `--dry-run` to have Windows only validate a display change (scale, HDR and audio devices are
only checked).

## Files next to the exe

| File | What it is |
| --- | --- |
| `settings.ini` | Main displays (`main=`) and TV audio settings (`keepAudio`, `audioDevice`, `audioSignal`, `audioWhen`) |
| `presets.ini` | Presets (`on`, `off`, `primary`, `audioOut`, `audioIn`, and `res.<ID>`, `hz.<ID>`, `scale.<ID>`, `hdr.<ID>` for each `[name]`) |
| `state\<ID>.txt` | Saved settings of each display, written when TV Toggle turns it off |
| `state\<ID>.modes` | Resolutions, refresh rates and scales of each display, remembered for presets |
| `audio-keepalive.log` | What the TV audio keep-alive did |

## Sources

| File | Contents |
| --- | --- |
| `TvToggle.cs` | Display switching, tray icon, Settings window |
| `Presets.cs` | Presets: storage and applying |
| `DisplaySettings.cs` | Resolution, refresh rate, scale and HDR of each display |
| `AudioDevices.cs` | Lists audio devices and sets the Windows default device |
| `AudioKeepAlive.cs` | TV audio keep-alive (Windows Core Audio / WASAPI) |
| `build.ps1` | Build script |
| `make-icon.ps1`, `tv.ico` | App icon |
