# TV Toggle

A small Windows tray app for a PC that is connected to a TV as a "3rd display".

- **Turn the TV on and off as a display** with one click on the tray icon. Each time it is turned
  off, its resolution, refresh rate, HDR state and position are saved, and they are restored when
  it is turned back on.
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

- **Left-click** the tray icon: turn the 3rd display on or off.
- **Right-click**: menu with the TV audio status, *Keep TV audio active*, the *TV audio device*,
  *Settings...*, *Start with Windows* and *Exit*.
- **Settings** window:
  - *Displays*: choose which displays are main displays (always on); every other display is a
    3rd display. Shows current and saved settings of each display.
  - *TV Audio*: turn the keep-alive on or off, choose the playback device, keep it active only
    while it is the default device or whenever it is connected, and choose the signal (a faint
    -96 dB signal, needed for Dolby Atmos, or digital silence). Shows the live status and the log.
  - *General*: start with Windows, and where the settings are stored.

Command line (switch once and exit): `TvToggle.exe toggle | on | off | status | save [--dry-run]`.

## Files next to the exe

| File | What it is |
| --- | --- |
| `settings.ini` | Main displays (`main=`) and TV audio settings (`keepAudio`, `audioDevice`, `audioSignal`, `audioWhen`) |
| `state\<ID>.txt` | Saved settings of each 3rd display, written when TV Toggle turns it off |
| `audio-keepalive.log` | What the TV audio keep-alive did |

## Sources

| File | Contents |
| --- | --- |
| `TvToggle.cs` | Display switching, tray icon, Settings window |
| `AudioKeepAlive.cs` | TV audio keep-alive (Windows Core Audio / WASAPI) |
| `build.ps1` | Build script |
| `make-icon.ps1`, `tv.ico` | App icon |
