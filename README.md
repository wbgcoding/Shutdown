<h1 align="center">Shutdown</h1>

<p align="center">
  A small Windows tool that schedules shutdown, restart, hibernation or sleep.<br>
  No more seconds math for <code>shutdown /s /t 5400</code>.
</p>

<p align="center">
  <a href="../../releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/wbgcoding/Shutdown?label=release&cacheSeconds=300"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <img alt=".NET Framework 4.8" src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4">
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-green"></a>
</p>

<p align="center">
  <img src=".github/images/screenshot.png" width="437" alt="Shutdown in dark mode with a countdown of 1 hour 30 minutes">
</p>

## Features

- **Shut down, restart, hibernate or sleep** after a countdown with presets from 15 minutes to 3 hours, or at a chosen date and time.
- **Set the time quickly:** hold an arrow to step faster and faster, or use the mouse wheel or arrow keys. The shortest countdown is one minute, and a date and time must be at least 30 seconds ahead.
- **See when it will happen** above the time fields. Once scheduled, the card shows the time left, the icon in the notification area shows it on hover, and the taskbar shows progress.
- **Close the window any time:** every timer keeps running without it. Closing while a timer is pending asks whether to keep or cancel the timer.
- **Postpone or cancel** a pending timer from its card. Add 15 minutes or an hour with one click, or take that time off again with a right-click (down to 5 minutes before the end).
- Minimizing moves the window to the **notification area**. Click its icon there to reopen the window or right-click for a menu with Open, Quit app, Ask before quitting and, while a timer is pending, +15 min and Cancel timer.
- The **taskbar jump list** offers **Shut down in 30 minutes**, **Shut down in 1 hour** and **Cancel timer** when you right-click the taskbar icon.
- **Fits into Windows:** English, German, Spanish, Portuguese (Brazil), Italian, Dutch, Polish, Turkish, Japanese or Simplified Chinese from the Windows display language (English for any other), light or dark mode and the accent colour from your Windows settings.
- Runs as **a single executable** with no network access or telemetry.

## Install

Choose an installer or a portable copy from the [latest release](../../releases/latest).

- Run `Shutdown-Setup-<version>.exe` to **install for your Windows account or all users**. Setup creates a Start menu shortcut, and its last page offers a desktop shortcut and starting Shutdown. Setup follows the Windows display language; pass `/LANG=<code>` with `en`, `de`, `es`, `pt`, `it`, `nl`, `pl`, `tr`, `ja` or `zh` to override it.
- Put the **portable executable** `Shutdown.exe` in any folder and run it directly. You can also choose **Portable installation** in Setup to copy `Shutdown.exe` to a folder of your choice.

Requires Windows 10 (version 1903 or newer) or Windows 11. The .NET Framework 4.8 it needs is already part of Windows.

The exe is not code signed, so Windows SmartScreen may warn before the first start. Click **More info**, then **Run anyway**. To check the download, compare its SHA-256 hash with the matching line in `SHA256SUMS.txt` from the release:

```bat
certutil -hashfile Shutdown.exe SHA256
```

## How it works

| Setting | What runs | Can the app be closed? |
|---|---|---|
| Shut down or restart | Windows itself: `shutdown /s /f /t <seconds>` (`/r` for restart) | Yes |
| Hibernate | A small background process of the app waits, then runs `shutdown /h /f` | Yes |
| Sleep | A small background process of the app waits, then puts Windows to sleep | Yes |

Shutting down or restarting always closes open apps, even with unsaved work. For hibernation and sleep, the background process has no window, taskbar button or icon in the notification area. It keeps the PC awake until the target time and ends when it has run the action or the timer is cancelled. Task Manager lists it as Shutdown under background processes. Restarting Windows ends it together with the timer. Signing out ends only the background process: open the app again before the target time and the timer goes on. Opening the app shows a pending timer with its time left, and you can cancel it there. If Shutdown is closed unexpectedly while a hibernate or sleep timer waits, a Windows notification shows the time with **Cancel timer** and **Open Shutdown**. If you put the PC to sleep by hand and it wakes more than two minutes after the target time, the action is skipped, and the app tells you so if its window is still open.

Closing the window while a timer is pending asks first. With **Timer active** on, the timer goes on without the window; switch it off and quitting cancels the timer. **Don't ask again** remembers that choice, and **Ask before quitting** in the right-click menu of the notification area icon brings the question back.

Starting the app a second time brings the open window to the front.

## Command line

Use `Shutdown.exe` or the filename of your portable copy. An action switch on its own selects that action in the window. A time switch schedules the selected action immediately, using the saved selection if you omit the action switch. If Shutdown is already open, it brings the window forward and applies the command there.

| Switch | Effect |
|---|---|
| `--shutdown`, `--restart`, `--hibernate`, `--sleep` | Select one action. |
| `--in <minutes>` or `--in <h:mm>` | Schedule a countdown, for example `--in 90` or `--in 1:30`. |
| `--at <hh:mm>` | Schedule at a local time on the 24-hour clock, for example `--at 22:30`. Uses today if that time is ahead, or tomorrow if it has passed. |
| `--abort` | Cancel the timer set by Shutdown. Use this switch alone. |

Switch names are case-insensitive and also accept a `/` prefix, as in `/sleep /in 30`. A countdown needs at least 1 minute, and `--at` needs a time at least 20 seconds ahead.

When Shutdown is already open, the second start ends with exit code 0 once the open window has taken the command, 2 when another command is still being handed over, and 3 when the open window did not answer. Invalid switches are reported in the window.

## Files

Settings (`Shutdown.settings.json`) and a small log (rotated at 512 KB, one old copy kept) live in `%APPDATA%\Shutdown`. For an installed copy, use Windows Settings to uninstall Shutdown and optionally delete that data. The settings hold only your preferences (theme, language, last action and time, window position, close behaviour) and the pending timer; the log holds only events and error text, with your user folder replaced by `%USERPROFILE%`. Nothing is encrypted because nothing personal is stored, and Shutdown never connects to a network. The uninstaller asks whether to delete the settings, the log and the data folder (silent uninstall keeps them). Uninstalling also cancels a shutdown or restart that Shutdown scheduled. For a portable copy, delete the exe and optionally delete the data folder.

When the window of a scheduled hibernate or sleep is closed unexpectedly, Shutdown shows a Windows notification so the timer does not run unnoticed. For its name and icon it writes one registry key, `HKEY_CURRENT_USER\Software\Classes\AppUserModelId\BGCoding.Shutdown`, and the icon file `notify.png` in the data folder. Uninstalling always removes both, whatever you answer about the data; for a portable copy, delete that key and file by hand.

To use another language than the Windows display language, set `"Language"` in `Shutdown.settings.json` to `en`, `de`, `es`, `pt`, `it`, `nl`, `pl`, `tr`, `ja` or `zh`. The default `system` (also used for any unknown value) follows Windows. Restart Shutdown after changing it.

## Build from source

Requires the .NET SDK 8 or newer (it builds for .NET Framework 4.8 through reference assemblies).

```bat
build.bat
```

This builds `dist\Shutdown.exe` without starting it. Set `NOPAUSE=1` to never wait for a key on errors. A second run with nothing changed reports "up to date" and builds nothing; `build.bat --force` or `FORCE=1` rebuilds.

To build the installer as well, install Inno Setup 6 and run this after `build.bat`:

```bat
powershell -ExecutionPolicy RemoteSigned -File tools\build-installer.ps1
```

It writes `Shutdown-Setup-<version>.exe` to `dist\release`.

Run the tests:

```bat
dotnet test tests\Shutdown.Tests
```

## Security

Please report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE)

<p align="right">© 2026 BGCoding · Made with Claude</p>
