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
- `Zones/ZoneModel.cs`, `Zones/Screens.cs`: layouts as fractions, zone rects in physical pixels with gaps.
- `Zones/LayoutViews.cs`: layout thumbnails and the drag-to-resize editor.
- `MainWindow.xaml`, `Theme.xaml`: UI in the Todd Theme (pure black, glass cards, orange #f28c28).
- `App.xaml.cs`: single instance, tray icon, `--tray` / `--snapshot` args.
