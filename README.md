# Knack

A small kit of PC shortcuts for Windows 10/11. One exe, no installer, no admin. Lives in the tray.

## Tools

### Window zones (v0.1)
Snap windows into custom zones, made for ultrawide screens.

- **Drag + Shift:** drag a window by its title bar, hold **Shift**, and the zones appear on every screen. Let go over
  one and the window fills it. Hold **Ctrl** as well to stretch across several zones.
  (Settings can flip this to "always show zones, Shift to skip".)
- **Keyboard:** `Ctrl + Win + Alt + 1…9` puts the active window in that zone; `Ctrl + Win + Alt + ← / →` moves it
  zone by zone, on to the next screen at the end.
- **Layouts:** columns, each split into 1–4 rows. Drag the orange bars to resize; presets include Center focus
  (25/50/25), Focus + stacked sides, Thirds, Quarters, Main + side. Each screen gets its own layout; ultrawides
  default to Center focus.
- **Gap** between windows: 0–40 px.

### App homes (v0.3)

Snap an app into a zone and press **Remember** on the App homes page. New windows of that app open in that zone;
`Ctrl + Win + Alt + 0` (or the tray) puts every open app back. Fullscreen games and minimized windows are left alone.

### Pin & fade (v0.4)

`Ctrl + Win + Alt + P` keeps the active window on top of everything (orange edge on Windows 11). Hold
`Ctrl + Win + Alt` and scroll over any window to fade it down to 20%. Everything goes back to normal when Knack quits.

### Scenes (v0.5)

Snap your apps into zones and press **Save current screen as a scene**. The scene's shortcut (`Ctrl + Win + Alt + F1`,
`F2`… by default) starts any app that isn't running and puts every one back in its zone. Scenes are also in the tray
menu, and `Knack.exe --scene "Name"` runs one from a desktop shortcut. Store apps and apps that change folder when they
update (like Discord) are started correctly.

### Shortcuts (v0.4)

Every shortcut can be changed in **Settings → Shortcuts**: click it and press the new keys (Esc cancels, Backspace
turns it off). Knack warns about clashes with its own shortcuts and with other apps.

## Build

Needs the .NET 10 SDK.

```
dotnet build                         # debug build in bin\
dotnet publish -c Release -o dist    # dist\Knack.exe: self-contained single file to share
Knack.exe --snapshot <folder>        # render the UI and an ultrawide overlay to PNGs (testing; works on a locked PC)
tools\drag-test.ps1 -X 0.12 -Y 0.5   # real drag test: opens a window, drags it with Shift, prints where it landed
tools\make-icon.ps1                  # redraw Assets\Knack.ico
Knack.exe --overlay-test <png>       # show the real overlay, glide through zones, screenshot + fps stats
tools\update-test.ps1                # self-update test against a local feed (see the script header)
```

Settings: `%APPDATA%\Knack\settings.json`. Start with Windows: HKCU Run key `Knack` (toggle in Settings).

## Updates

Every installed copy updates itself from GitHub Releases on `f0x-two/knack`. It checks 20 s after start and then
every 3 hours, downloads the new exe, verifies its SHA-256, and swaps it in while the window is closed
(`Knack.exe` → `Knack.exe.old`, new exe in place, restart in the tray with `--updated`). It can be turned off in Settings.

To ship a change: `tools\release.ps1 -Version 0.3.0 -Notes "What changed"`. This bumps the version, publishes,
writes `latest.json`, commits, tags, pushes and creates the release. `KNACK_UPDATE_FEED` overrides the feed URL for testing.

## Code map

- `Zones/ZoneEngine.cs`: WinEvent hook on move/size start/end, drag tracking, drop, hotkeys, `WindowMover`.
- `Zones/ZoneOverlay.cs`: overlay per screen. GPU-composited (DWM frame extended, not a layered window), fades in
  and out, and the highlight glides between zones once per display frame.
- `Updater.cs`: self-update from GitHub Releases.
- `Zones/AppHomes.cs`: per-app home zones, `EVENT_OBJECT_SHOW` hook, put-all-home.
- `Pin/PinTool.cs`: pin (topmost + DWM border colour) and fade (low-level mouse hook on its own thread, layered alpha).
- `Zones/Scenes.cs`: scenes (capture, run, launch incl. Store apps via `shell:AppsFolder`), scene hotkeys.
- `Shortcuts.cs`: every shortcut's id, name, default and the user's override (`settings.json` → `Shortcuts`).
- Live tests: `tools/homes-test.ps1`, `tools/scene-test.ps1` (own throwaway app, no key presses), `tools/pin-test.ps1` (refuses to press keys unless its test window is active).
- `Zones/ZoneModel.cs`, `Zones/Screens.cs`: layouts as fractions, zone rects in physical pixels with gaps.
- `Zones/LayoutViews.cs`: layout thumbnails and the drag-to-resize editor.
- `MainWindow.xaml`, `Theme.xaml`: UI in the Todd Theme (pure black, glass cards, orange #f28c28).
- `App.xaml.cs`: single instance, tray icon, `--tray` / `--snapshot` args.
