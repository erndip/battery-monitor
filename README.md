# Battery Monitor

A quiet Windows 11 battery logger. It runs in the system tray, records every battery statistic Windows exposes, and opens a Task Manager-style window with live readings and interactive charts of your recent history.

## Download

**[Download the installer (BatteryMonitor-Setup.exe)](https://github.com/erndip/Battery-Monitor/releases/latest/download/BatteryMonitor-Setup.exe)**, or see all versions on the [Releases page](https://github.com/erndip/Battery-Monitor/releases).

1. Run the downloaded file.
2. Leave **Launch Battery Monitor when I sign in to Windows** ticked if you want it to start by itself.
3. Finish, and look for the battery icon in the system tray (it may be under the `^` arrow).

The installer isn't code-signed yet, so Windows SmartScreen may say *"Windows protected your PC"*. Choose **More info**, then **Run anyway**.

To check your download wasn't corrupted, compare its hash with `SHA256SUMS.txt` from the same release:

```powershell
(Get-FileHash .\BatteryMonitor-Setup.exe -Algorithm SHA256).Hash
```

## Features

- **Live summary.** Charge, power draw, time remaining or time to full, capacity, voltage, health and cycle count.
- **Background logging from the tray.** Reads the battery driver directly (no PowerShell or WMI process per poll) at a rate you choose, from every second to every 10 minutes.
- **One expandable chart per statistic.** Charge, power, power source, time remaining, remaining capacity, voltage, battery health, and temperature (when your laptop reports it). Drag to pan, scroll to zoom, hover for exact values, double-click to return to live. Sleep and shutdown show as gaps.
- **Configurable history.** Keep anywhere from 1 hour to 31 days (default 1 day). Older records are cleaned up automatically, so the file never grows past what you asked for.
- **Storage and memory calculator.** Shows the projected database size and RAM use for your settings, next to the actual figures.
- **CSV export** of the range on screen.
- **Installer** with Start-menu shortcut, optional desktop shortcut, launch at sign-in, clean upgrade and uninstall.

## Install

The installer (see [Download](#download)) installs for the current user only (no admin prompt) into `%LOCALAPPDATA%\Programs\Battery Monitor`. Tick **Launch Battery Monitor when I sign in to Windows** to have it start in the tray. You can change that later in Settings, or in Windows' *Startup apps*.

Requires Windows 10 1809 or later (built for Windows 11) and a device with a battery. The .NET runtime is bundled.

## How data is stored

| | |
|---|---|
| Location | `%LOCALAPPDATA%\BatteryMonitor\` (`history.db`, `settings.json`, `app.log`) |
| Format | SQLite, one integer row per sample: about 31 bytes per record |
| Disk writes | Batched every 60 seconds (or after each sample at slower poll rates), plus right before sleep, sign-out and exit |
| Cleanup | On start, every hour, and immediately when you shorten the history setting |

Examples: default settings (1 min, 1 day) keep 1,440 records, about 60 KB. The maximum (every second, 31 days) keeps about 2.7 million records, about 83 MB.

The window always shows the newest samples, including ones collected since the last disk write.

## Memory use

Measured on the Release build, in private bytes:

| State | RAM |
|---|---|
| Tray only | ~43 MB |
| Window open (31 days of 1-second data) | ~80 MB |
| Tray, after the window has been opened and closed | ~70 MB |

Charts load at most a few thousand downsampled points per range, so RAM barely depends on how much history you keep.

## Build from source

Requirements: .NET 10 SDK, and Inno Setup 6 for the installer (`winget install Microsoft.DotNet.SDK.10 JRSoftware.InnoSetup`).

```powershell
./build.ps1                          # test, publish, build installer -> artifacts\installer
./build.ps1 -SkipInstaller           # test + publish only -> artifacts\publish\win-x64
./build.ps1 -Runtime win-arm64       # ARM64 build
dotnet test                          # unit tests only
```

### Publishing a release

1. Set `<Version>` in `src/BatteryMonitor/BatteryMonitor.csproj` (for example `2.0.1`) and commit.
2. Tag and push: `git tag v2.0.1 && git push origin v2.0.1`.

The [Release workflow](.github/workflows/release.yml) then runs the tests, builds the installer, and publishes it to the Releases page with a fixed-name copy (`BatteryMonitor-Setup.exe`, which the Download link points to) and `SHA256SUMS.txt`. The tag must match the project version, or the workflow stops before publishing. Tags containing a hyphen, such as `v2.1.0-beta.1`, are published as pre-releases and aren't picked up by the Download link.

To rehearse locally without publishing: `./build.ps1`, then `./tools/prepare-release.ps1 -Tag v2.0.1` (files land in `artifacts\release`).

Developer command-line options:

| Option | Purpose |
|---|---|
| `--data-dir <path>` | Use a different data folder (testing) |
| `--seed <days>:<seconds>` | Fill the data folder with synthetic history, then exit |
| `--startup` | Launched at sign-in: stay in the tray if *Start in the system tray* is on |
| `--exit` | Ask a running instance to save and quit (used by the installer) |

## Project layout

```
src/BatteryMonitor/Core   battery reader (IOCTL + WMI fallback), SQLite store, collector, retention, settings, calculator
src/BatteryMonitor/UI     main window, monitor view, chart sections, settings view
tests/                    xUnit tests
installer/                Inno Setup script
.github/workflows/        release workflow (tag -> installer on GitHub Releases)
tools/make-icon.ps1       regenerates Assets/app.ico
tools/prepare-release.ps1 collects release files and checksums
legacy/                   the original V1 batch script
```
