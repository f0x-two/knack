# Knack

A small kit of PC shortcuts for Windows 10/11: window zones, app homes, scenes, pin & fade, spotlight, media controls
and a quick palette. One small download, no admin, lives in the tray and keeps itself up to date.

**[Download Knack](https://github.com/f0x-two/knack/releases/latest/download/Knack.exe)** · [Website](https://f0x-two.github.io/knack/) · [What's new](https://github.com/f0x-two/knack/releases)

## Install

1. Download `Knack.exe` and open it.
2. Windows may say **"Windows protected your PC"** because Knack is a small free app that isn't code-signed.
   Click **More info → Run anyway**. You only see this once; updates install without it.
3. Knack installs itself for your user (no admin), adds itself to the Start menu and starts with Windows. Look for the
   orange icon in the tray, or press `Ctrl + Win + Alt + Space` to search everything it can do.

**Uninstall:** Settings → Apps → Installed apps → Knack → Uninstall, or Knack's own Settings page → *Uninstall Knack*.
Run with `--portable` to use it without installing.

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

### Live mini-view (v0.16)

`Ctrl + Win + Alt + V` floats a small, always-on-top, live copy of the active window in the corner of its screen: a
stream, a download, a game lobby. It keeps updating even when the real window is covered. Drag it to move, scroll over
it to resize, double-click it to jump to the window, and press the shortcut again on that window (or ✕) to close it.

### Scenes (v0.5)

Snap your apps into zones and press **Save current screen as a scene**. The scene's shortcut (`Ctrl + Win + Alt + F1`,
`F2`… by default) starts any app that isn't running and puts every one back in its zone. Scenes are also in the tray
menu, and `Knack.exe --scene "Name"` runs one from a desktop shortcut. Store apps and apps that change folder when they
update (like Discord) are started correctly.

Turn on **Close other apps** on a scene to also close every app that isn't in it (the polite way, so unsaved work
still asks first). Apps on the **Never close** list always stay open.

### Spotlight (v0.6)

`Ctrl + Win + Alt + S` dims everything except the window you're using. The dim follows you as you switch windows,
pinned windows stay bright, and clicks go straight through. Set how dark on the Spotlight page.

### Quick palette (v0.7)

`Ctrl + Win + Alt + Space` opens a search box with every Knack action: scenes, zones, pin, Spotlight, settings.
Type a few letters and press Enter. Long lists scroll (mouse wheel, arrow keys, Page Up / Page Down). A guide beside
the palette lists every word it understands; click one to type it, Ctrl+H hides it.

It also finds your **open windows** (type part of the title or app name to jump to it, even if it's minimized or
on another screen) and every **installed app** (type `calc`, press Enter, and Calculator opens).

**Web search:** type anything and the last row searches the web for it. Start with a short code and a space to
search one site: `yt` YouTube, `w` Wikipedia, `r` Reddit, `a` Amazon, `m` Maps, `gh` GitHub, `img` images, `g` your
search engine (Google, Bing, DuckDuckGo or Brave; pick in Settings).

**Bookmarks:** on the Bookmarks page, save a web address (a LAN address like `192.168.1.20:8096` works), a folder or a
file, with a name and optional extra search words. Type the name in the palette and Enter opens it in your browser,
File Explorer or the file's usual app.

**PC care (v0.21):**
- **App store:** `install vlc` finds apps through winget (Windows' own package manager); Enter twice installs one in the
  background and Knack tells you when it's done. `updates` lists apps with a newer version: update one, or all at once.
- **Startup apps:** `startup` lists everything that starts with Windows; Enter turns one off or back on (the same switch
  Task Manager uses, nothing is deleted). Entries for all users need admin, so Knack opens Task Manager for those.
- **Space finder:** `space` shows your drives; Enter measures one, biggest folders first, filling in as it goes. Enter
  goes into a folder, Ctrl+Enter opens it in File Explorer, and a row moves it to the Recycle Bin (Enter twice; never
  offered for drives, Windows' folders or your main folders). Each row has a bar showing its share.
- **Space map (v0.22):** `space map` (or "windirstat") draws a drive as boxes, like WinDirStat: every folder and big
  file is a box sized by what it holds, three levels deep, coloured by top-level folder. Click a box to go in,
  right-click opens it in File Explorer, Backspace goes up. It fills in as folders are measured. Read-only.
- **Boost:** `boost` (or "slow") shows live CPU and memory and the apps using the most. Enter closes an app the normal
  way, Ctrl+Enter force quits it. Also: switch to the High performance power plan and back, and restart Windows Explorer
  when the taskbar gets stuck. Windows' own processes are never listed. Each app has CPU and RAM bars, and the top row
  shows the last minute as small graphs.
- **Live graphs (v0.22):** "graphs" (or "Show live graphs" in Boost) opens a window with CPU and memory over the last
  few minutes, stacked by app so the hogs stand out, and ranked bars of what's using the most right now.
- **Network watch (v0.23):** `net` shows live download and upload with the last minute as graphs, and which apps are
  online (connections and how many places). Enter on an app lists where it's connected, with host names. Each app's own
  speed shows when Knack runs as administrator (Windows only gives that to admin, and only for TCP).
- **Duplicate finder (v0.23):** `dupes` finds files you have more than once in Desktop, Documents, Downloads, Pictures,
  Videos and Music (`dupes D:\` looks somewhere else). Every byte is compared; app, game and Windows folders are
  skipped. Recycle all extra copies (keeps the oldest), or open a set and keep the one you want.
- **Downloads tidy (v0.23):** `tidy` shows Downloads by kind and age, and clears old installers, zips you've already
  unpacked and unfinished downloads in one go. Everything goes to the Recycle Bin.
- **PC health check (v0.28):** `health` (or "checkup") is one report card: each drive, memory, startup apps, app
  updates, Downloads, the Recycle Bin and a pending restart get a green, amber or red light, worst first. Enter on a
  row opens the tool that fixes it. Once a week Knack checks quietly and only speaks up when something is red (the
  last row turns that off).
- **Uninstaller (v0.29):** `uninstall` lists your apps biggest first with size bars (`uninstall steam` filters).
  Enter twice runs the app's own uninstaller; when it's gone, Knack finds the folders it left in AppData, ProgramData
  and Program Files (exact name matches only, never a folder another app still uses) and offers them at the top of the
  list, to the Recycle Bin.
- **Send a file to your phone (v0.29):** `send budget` finds files (`send ` lists recent ones), or right-click a file in
  File Explorer → Send to → Phone (Knack). A QR code appears; the phone's camera downloads the file straight from this PC
  over your Wi-Fi. No cloud, no app. Only the picked files, at a random secret address, and only while the window is
  open. The first time, Windows Firewall may ask to let Knack talk on private networks: allow it.
- **Typos:** "restrat", "notpad" or "bost" find Restart, Notepad++ and Boost before offering a web search.
- **Settings jumps:** type `bluetooth`, `display`, `default apps`, `mic`, `env`, `device manager`… and Enter opens that
  exact page of Windows Settings, or the classic tool (about 100 of them).

**Smarter suggestions (v0.20):** the palette learns what you pick. Pick Spotlight after typing `sp` a couple of times
and `s` alone puts it first; rows you use most show up near the top when the palette opens. File search ranks by how
likely a file is the one you want: an exact name first, then files you opened lately (anywhere in Windows) or often
from Knack, your own folders before app data, caches and build output, and newer before older. Files and folders you
opened lately are found even on drives the index doesn't cover. `f` on its own lists the files you use most and opened
lately. All of this stays on your PC (`%APPDATA%\Knack\history.json`); "Forget what search has learned" in the
palette clears it.

**Pinned favourites (v0.19):** press Ctrl+P (or right-click) on any row to pin it: an app, a bookmark, a scene, an
action, even a file or an emoji from a search. Pinned rows come first, with a ★, when the palette opens. Ctrl+↑/↓
moves a pinned row; Ctrl+P again unpins it.

**Power commands (v0.19):** `lock`, `sleep`, `screens off`, `sign out`, `restart`, `shut down` and `empty the Recycle
Bin`. Sign out, restart, shut down and emptying the bin ask first: press Enter twice.

**Windows key (v0.18):** turn on *Settings → Palette search → The Windows key opens the palette* and a tap of the
Windows key on its own opens the palette instead of Start. Win + another key (Win+E, Win+L, Win+Shift+S…) works as
usual, Ctrl+Esc still opens Start, and so does the palette's "Open the Start menu" row.

**File search (v0.17):** type `f`, a space and part of a file name: `f budget`. Results come from the Windows search
index, so they show up as you type. Enter opens the file, Ctrl+Enter shows it in its folder. `f` and a space on its own
lists your **recent files**. The index covers your user folders; add other drives in Windows' Indexing Options (Settings
→ Palette search → Choose folders for file search).

**Emoji and symbols (v0.17):** `:fire` finds 🔥 and `sym degree` finds °. Enter pastes it into whatever you were typing
in, Ctrl+Enter only copies it. Arrows, maths, currency, ™ ©, and `sym shrug` for ¯\\_(ツ)_/¯.

**Send to phone (v0.17):** copy a link (or any text), type `qr` and press Enter. Knack shows it as a big QR code; point
your phone's camera at it to open the link. `qr some text` sends that text instead. Nothing leaves your PC.

### Force quit (v0.17)

`Ctrl + Win + Alt + Q` turns the mouse into a crosshair. The window under it gets an orange outline and its app's
name; click it and that app closes at once, like Task Manager's End task. It stays on so you can pick off several
in a row; Esc (or a right-click, or the shortcut again) ends it. Windows' own
parts (the desktop, taskbar, File Explorer) and Knack can't be picked. Also in the palette: "Force quit an app".

### Media mini-player (v0.9)

`Ctrl + Win + Alt + M` shows a small card next to the mouse with what's playing in any app (Spotify, a browser tab…):
cover art, play/pause, skip and the system volume (or scroll over the card). It never takes focus, so games keep
the keyboard, and it hides itself when the mouse leaves.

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
- `MainWindow.xaml`, `Theme.xaml`: UI theme (pure black, glass cards, orange #f28c28).
- `App.xaml.cs`: single instance, tray icon, `--tray` / `--snapshot` args.

## Feedback

Found a bug or have an idea? In the palette type `bug` or `idea` (or use **Send feedback…** in the tray menu). Knack
fills in a GitHub issue for you, with its version and the last error (names and addresses taken out). No GitHub
account? Choose **Copy instead** and send the text any way you like. You can also open an issue directly at
https://github.com/f0x-two/knack/issues.
