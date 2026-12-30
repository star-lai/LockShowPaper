# LockShowPaper (LSP) — Free-form Lock Screen Wallpaper / Video Replacement

[中文说明](README.md)

## The pain point

On Windows 11, when you lock your PC, your secondary monitors go **black**: no wallpaper, and no setting anywhere to change it. The primary screen shows the lock screen image while every other monitor sits pitch dark — a multi-monitor setup instantly looks broken the moment you lock it. Microsoft doesn't offer the option, so I built one.

## What is this

LockShowPaper, **LSP** for short (pun intended — in Chinese internet slang, "LSP" is a cheeky abbreviation, and yes, we know). It's a tool that freely replaces your Windows lock screen wallpaper/video: when you lock with `Win+L`, every monitor gets your own custom video or image as its lock screen background. The primary screen keeps the login box so you can type your password normally, while secondary screens play your own media. What each screen shows on lock is up to you — swap images and videos freely, no longer bound by the system lock screen.

## Origin

This software was built with AI assistance and cost about **20 yuan (~US$3) worth of tokens** in total. It's free and open source under the MIT license — use it, modify it, whatever you like.

## Who is it for

- Dual/triple-monitor office, streaming, or display setups where you want the lock screen to look good too
- Developers curious about Windows lock screen layer / secure desktop implementation details

## Features

- **Per-monitor independent layout**: each screen gets its own media, fill mode (cover/contain), and frame rate; multiple screens can be merged into a group to span one image across them
- **Direct mp4 decoding at runtime**: uses Windows' built-in Media Foundation hardware decoding — no ffmpeg, no pre-extracted frames, no extra disk usage
- **Graphical settings window**: visual screen layout map, click-to-pick media, hot-reloads in 1–2 seconds after saving, no restart needed
- **Lock screen disabling via registry policy**: doesn't modify system files or seize ownership, one-click restore
- **Auto-stop on unlock**: as soon as you're back on the user desktop, overlay windows are destroyed and decoding stops

## Quick start

Requirements: Windows 10/11 x64, .NET Framework 4.x (built into Windows), administrator rights.

1. Run `build.cmd` in the repo root to compile, producing `bin\LockShow.exe` (no Visual Studio needed).
2. Bring your own PsExec: download PsExec64.exe from Microsoft Sysinternals and put it in your tools directory (this repo ships no third-party binaries).
3. Put your own image/video media in the media directory (`scenery` under the data directory by default), or write absolute paths in `layout.json`; in `file` mode just write the mp4 file name.
4. Run `lsp.cmd start` from an administrator command prompt; press `Win+L` to verify.
5. Run `LockShow.exe --ui` to open the settings window: visual layout, click-to-pick media, adjust frame rate and fill mode; saves hot-reload in 1–2 seconds without restarting.
6. Stop with `lsp.cmd stop`; restore the system lock screen policy with `lsp.cmd restore` (the original registry value is backed up and fully restorable).

Note: the binary is not code-signed and may be flagged by antivirus software — please audit the source first. Dual-monitor video playback is tested smooth; triple-monitor is unverified. Full installation, configuration, and uninstall instructions below.

## How it works (please read)

1. Runs as SYSTEM in the interactive session (Session 1)
2. `OpenWindowStation("winsta0")` + `OpenDesktop("Winlogon")` + `SetThreadDesktop` switch to the Winlogon secure desktop
3. On the secure desktop, creates borderless fullscreen windows per `layout.json` to play media on each screen; the primary screen keeps a "hole" for the password input area
4. Windows 11's lock screen UI is a UWP app (LockApp) layered above ordinary user-mode windows, which would cover secondary-screen content → this program writes the HKLM policy `NoLockScreen=1` to disable the system lock screen UI, so locking falls back to the classic login window
5. After unlocking (desktop switches back to Default), the windows are destroyed automatically

## Risk disclaimer (please read carefully)

- **Writes a registry policy**: writes `HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization\NoLockScreen = 1` (the original value is automatically backed up to `%ProgramData%\LockShowPaper\install-state.json`, log in `install.log` in the same directory). Side effect: the default lock screen UI no longer appears (no lock screen wallpaper/widgets). Restore with `--lockpolicy-restore` (or `lsp.cmd restore`), or delete the value manually.
- **Runs with high privileges**: the full experience requires running as SYSTEM in Session 1 and occupying the Winlogon secure desktop. This is **not an officially supported** approach; Windows updates or security policy changes may break it or change its behavior at any time.
- **Undocumented API**: the program uses `SetWindowBand` from user32.dll to adjust window z-order. This interface is undocumented and may be removed or changed in future Windows versions.
- **No code signing**: antivirus/EDR software may block or flag it. Please audit the source code yourself before deciding to use it.
- **Known limitations**: performance with three screens playing video simultaneously is unverified (dual-screen tested smooth); if DISPLAY numbering changes after swapping cables or updating drivers, you'll need to reconfigure.
- **Use at your own risk**: the author is not responsible for any loss caused by using this program.

## Requirements

- Windows 10 / 11 x64
- .NET Framework 4.x (the built-in `csc.exe` is enough to compile; no Visual Studio needed)
- Administrator rights; full operation requires starting a process as SYSTEM in Session 1 (see the PsExec note under Installation)

## Building

```bat
build.cmd
```

Output is `bin\LockShow.exe` (`bin/` is excluded by `.gitignore` and not in the repo). The script automatically locates `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (falling back to the 32-bit Framework version if not found).

Equivalent manual command (run in the repo root):

```bat
csc /nologo /codepage:65001 /target:winexe /win32icon:lsp.ico /out:bin\LockShow.exe ^
  /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll ^
  /reference:System.Management.dll ^
  LockOverlay.cs NoLockScreen.cs MiniJson.cs LayoutMgr.cs SettingsUI.cs ScreenMapEditor.cs MfDecoder.cs AppConfig.cs
```

`ScenerySaver.cs` is a standalone screensaver example (with a clock) and is not part of `build.cmd`; compile it yourself from `ScenerySaver.cs + AppConfig.cs + MiniJson.cs` into a `.scr` if you want it.

## Installation

1. Compile: run `build.cmd` in the repo root to get `bin\LockShow.exe`. You may copy `LockShow.exe` to your own runtime directory, e.g. `C:\ProgramData\LockShow\` (create the directory yourself).
2. **Bring your own PsExec**: download the PsExec toolset from Microsoft Sysinternals and put `PsExec64.exe` in your own tools directory. This repo ships **no** third-party binaries (PsExec is governed by Microsoft's own license terms). `lsp.cmd start` looks for it in this order: the `LSP_PSEXEC` environment variable / `tools\PsExec64.exe` / `PATH` / `%ProgramFiles%\Sysinternals\PsExec64.exe`; you can also specify it with `set LSP_PSEXEC=<full path>`.
3. Open a command prompt as administrator and run in the repo root:

```bat
lsp.cmd start
```

   Or run these manually, in order:

```bat
LockShow.exe --lockpolicy-apply
PsExec64.exe -accepteula -s -i 1 -d "C:\ProgramData\LockShow\LockShow.exe"
```

4. Press `Win+L` to verify the effect.
5. To adjust settings via the UI, run `LockShow.exe --ui` (or `bin\LockShow.exe --ui` from the repo root).

On first run, if there's no `layout.json` in the data directory, the program infers a default layout from your current monitors; clicking "Save & Apply" in the settings window writes `layout.json`.

## Usage

| Command | What it does |
|---|---|
| `lsp.cmd start` | Apply the lock screen policy and start the overlay as SYSTEM via PsExec (admin + your own PsExec required) |
| `lsp.cmd stop` | Stop the overlay process |
| `lsp.cmd status` | Show overlay process and lock screen policy status |
| `lsp.cmd restore` | Restore the lock screen policy and stop the overlay (admin required) |
| `lsp.cmd policy` | Show lock screen policy status only |
| `LockShow.exe --ui` | Open the settings window (screen layout / media / frame rate / fill) |
| `LockShow.exe --lockpolicy-apply` | Write the `NoLockScreen=1` policy (backs up original value first, verifies by reading back) |
| `LockShow.exe --lockpolicy-restore` | Restore the policy from backup |
| `LockShow.exe --lockpolicy-status` | Show current policy and backup status |
| `LockShow.exe --dump [dir]` | Debug: render and save each screen as PNG |
| `LockShow.exe --shot [dir]` | Debug: switch to the Winlogon desktop and screenshot fullscreen |
| `LockShow.exe --uidump [file]` | Debug: export the settings window control tree |

### layout.json

- `screens.<device name>`: e.g. `\\.\DISPLAY1`; fields `enabled` / `mode` / `source` / `group` / `fps` / `fit` / `offx` / `offy`
- `mode`: `file` (video file, recommended) / `image` (still image) / `video` (legacy frame sequence) / `solid` (solid color) / `none` (show nothing)
- `source`: media file name (relative to the media directory) or an absolute path
- `groups.<group name>`: merge multiple screens into one group sharing a single `source`
- `drawOnPrimary`: whether to draw content on the primary screen too; `hole*` are the login-box cutout parameters
- See `layout.sample.json`

## config.json (optional)

Copy `config.sample.json` to `config.json` (ignored by `.gitignore`). Every field may be left empty, in which case the default is used:

| Field | Description | Default |
|---|---|---|
| `dataDir` | Data directory (layout.json / logs; policy backup and `install.log` are always written to `%ProgramData%\LockShowPaper`) | `%ProgramData%\LockShow` |
| `debugOutputDir` | Default output directory for `--dump` / `--shot` / `--uidump` | `%TEMP%\LockShowPaper-dbg` |
| `sceneryDir` | Media directory | `<dataDir>\scenery` |
| `sourceUrl` | Optional media mirror URL (used with `scripts/fetch-assets.ps1`) | Empty = no network access |

Path fields support `%ENV%` environment variable expansion.

## Bring your own media

For copyright reasons, **this repo contains no image/video media**. Put your own mp4/jpg files in the media directory (`<data directory>\scenery` by default), or write absolute paths directly in `layout.json`. The settings UI's default background `bg-default.jpg` is also bring-your-own (optional; place it next to the exe).

- Video mode `file`: just write the mp4 file name; decoded at runtime via Media Foundation, no preprocessing needed
- Frame-sequence mode `video` (legacy): extract frames yourself with ffmpeg into `scenery\vidN\vidN_0001.jpg` form
- If you host your own media mirror, set `sourceUrl` in `config.json` and run:
  `powershell -ExecutionPolicy Bypass -File scripts\fetch-assets.ps1 -Names demo.mp4`

## Repository layout

```
LockShowPaper/
├─ LockOverlay.cs      Main program: Winlogon desktop windows, rendering, media loading, hot reload
├─ SettingsUI.cs       Settings window
├─ LayoutMgr.cs        layout.json read/write and layout application logic
├─ ScreenMapEditor.cs  Visual screen layout editor
├─ NoLockScreen.cs     Lock-screen-disable registry policy (backup / write / restore)
├─ MfDecoder.cs        Media Foundation direct mp4 decoding (GUIDs / vtable order from Windows SDK headers)
├─ MiniJson.cs         Minimal JSON parser (hand-written, zero third-party dependencies)
├─ AppConfig.cs        config.json reading
├─ ScenerySaver.cs     Standalone screensaver example (not part of build.cmd)
├─ build.cmd           Build script (.NET Framework csc.exe)
├─ lsp.cmd             Lifecycle entry: start / stop / status / restore / policy
├─ lsp.ico             Program icon
├─ config.sample.json  Runtime config sample
├─ layout.sample.json  Layout config sample
├─ scripts/fetch-assets.ps1  Fetch media from a mirror (optional)
├─ LICENSE             MIT
└─ .gitignore
```

## Uninstall & restore

1. End the process: `taskkill /F /IM LockShow.exe /T` (or `lsp.cmd stop`)
2. Restore the lock screen policy: `LockShow.exe --lockpolicy-restore` (or `lsp.cmd restore`)
   (or manually delete the `NoLockScreen` value under `HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization`)
3. If you created your own auto-start scheduled task, delete it too
4. Delete the runtime directory, the data directory (default `C:\ProgramData\LockShow`, or your configured `dataDir`), and the policy backup/log directory `C:\ProgramData\LockShowPaper`
5. PsExec is just a tool; no special handling needed

## License

MIT License, see [LICENSE](LICENSE). Copyright (c) 2026 star

Third-party note: the Media Foundation interface GUIDs / vtable order in `MfDecoder.cs` reference the Windows SDK headers (`mfreadwrite.h` / `mfobjects.h`); this repo contains no third-party binaries or media.
