# Changelog

All notable changes to this project are documented here. The format follows Keep a Changelog; versions follow semantic versioning.

## [1.5.2] - unreleased

### Fixed
- On the night the clocks go back, a date and time that has passed no longer moves an hour ahead; it moves to the next minute.

## [1.5.1] - 2026-12-31

### Fixed
- When a sign-out or shutdown of Windows is stopped, for example by an app with unsaved work, the window stays open; before, it was gone while the timer went on.
- When a new timer cannot be set and the old one cannot be removed from the settings file either, the window says so and offers Try again; before, the old one could come back with the next start without a word.
- Try again is also offered when the background process of a hibernate or sleep timer does not start or has ended and the timer stays in the settings file.
- A hibernate or sleep timer moved to an earlier time no longer runs long after its new time when the background process missed the change.
- When the selected action has been turned off on this PC, a command no longer leaves it selected.

## [1.5.0] - 2026-12-26

### Added
- More of the window moves with you: the accent stretches as it glides to another choice, buttons give a little when pressed, menus grow out of the pointer, the close question grows out of the X and goes back into it, the timer card and messages make room and close up smoothly, when a timer is moved, only the digits that change roll over, the words on the start button roll to the new action, switches and check marks settle softly, and Copy turns into a check. When the content gets taller or shorter, as after scheduling or cancelling a timer, the edge of the window moves along with it. With animations off in Windows everything still changes at once.

### Changed
- One name for each thing in all ten languages: the notification area menu now says Quit app and Ask before quitting like the close question, and the countdown and the timer no longer share a name in Portuguese and Italian.
- Tooltips that only repeated the button they belong to are gone.

### Fixed
- The timer card is there the moment you schedule or cancel; before, the window stood still until Windows or the background timer had answered.
- The window no longer flashes when you cancel a timer.
- When the timer card opens, the lower edge of the window grows along with it; before, it jumped to its full height at once.
- `--at` with a time less than 30 seconds away keeps that minute instead of quietly moving to a later one; under 20 seconds the window says so and nothing changes.
- With monitors of different sizes, the window no longer opens where none of them shows it.
- A window close to the taskbar glides up when a timer card needs the room, instead of jumping, and goes back to its place afterwards; before, it stayed higher up.
- A message no longer jumps when the timer card appears or leaves above it.
- Switching to another program and back while the close question is open no longer changes the selected action to Shut down.
- A command sent while the close question is open is carried out; before, it was refused as unavailable on this PC.
- A command with only a time no longer schedules hibernation or sleep on a PC where it has since been turned off, and an action that has become available is shown at once.
- The close X stays white on its red background while the window is in the background, and the switch in the close question stays visible under the pointer in high contrast.
- The window opens without waiting for the taskbar, which could delay the start by many seconds when it was busy.
- When a later time for hibernation or sleep cannot be saved, the window says that the timer keeps its old time; before, it said that nothing was scheduled, although the timer went on.
- Cancelling from the notification shows it again when the timer could not be cancelled; before, it disappeared and the timer went on unnoticed.
- Cancelling right after changing the time always cancels, also while the background process is being restarted.
- The timer card shows the right end time when the clock is set while a changed time could not be applied.
- A number pasted behind digits that are already there keeps its zeros, and one that does not fit is refused instead of being cut off.
- A settings file that a virus scanner or a backup holds for a moment no longer makes a save fail.
- The notification about a running timer no longer stays behind when the timer ends while it is being shown.
- Starting the app several times while its window is busy no longer closes the open window without a new one.
- A schedule that could not be removed from the settings file is reported until a retry removes it; before, it could come back with the next start.
- A newer version is no longer refused because a changed time could not be saved while the timer itself was saved.
- A hibernate or sleep timer set right after another one gets its background process restarted when that ends unexpectedly.
- Screen readers no longer hear an error when a time that has passed moves on by itself.
- Holding a time arrow keeps its pace when the pointer leaves the arrow and comes back.
- Setup: a hibernate or sleep timer runs on as soon as an update is in place, not only once the last page is closed. Answering No when uninstalling leaves the app and its timer running, and a desktop shortcut of the same name that starts something else is left alone.
- Updating into another folder removes the copy in the old one; before, its uninstaller could later take the new version's entries with it.
- A Start menu shortcut named Shutdown that starts something else is no longer overwritten or deleted by setup.
- Uninstalling with another account than the signed-in one says first that this user's timer and settings stay.
- Cancel timer in the notification tries again when another program holds the settings file for a moment.
- A settings file saved by an editor with a byte order mark is read; before, it counted as damaged.
- Moving a timer just before a newer version takes over no longer leaves the PC without any window.
- With the keyboard, choosing Today or Tomorrow moves on to the other button instead of losing the place in the window.
- A chosen time that moves on with the clock no longer writes the settings file every minute.
- With monitors of different scaling, the window opens where it was closed.
- A window mostly on the monitor to the right no longer jumps up when a timer starts.

## [1.4.0] - 2026-12-11

### Added
- Eight more languages in the app and in Setup: Spanish, Portuguese (Brazil), Italian, Dutch, Polish, Turkish, Japanese and Simplified Chinese. Shutdown follows your Windows display language, and a `Language` entry in its settings file lets you choose another one.
- Hibernate and sleep timers keep running after you close the window, just like shutdown and restart. Open Shutdown again to see the time left or cancel the timer; Cancel timer also works from the tray menu and the command line.
- If Shutdown is closed unexpectedly while a hibernate or sleep timer waits, a Windows notification shows the time with the buttons Cancel timer and Open Shutdown, so the PC never goes to sleep without you knowing.
- Closing the window while a timer is pending asks first. Leave Timer active on and the timer goes on without the window, or switch it off to cancel it. Don't ask again remembers your choice, and Ask before closing in the tray menu brings the question back.

### Changed
- Updating Shutdown no longer has to wait for a pending hibernate or sleep timer: the timer carries on after the update. Uninstalling cancels it.
- Calmer, smoother animations: the time area, the selection and the switch start softly and settle gently, and the close question and the timer card fade in.
- The title bar and the taskbar button show just "Shutdown"; the time left stays on the card and in the tray icon tooltip.

### Fixed
- Typing a time works as expected: today's date accepts any later hour such as 18 at noon, the field no longer jumps while you type, and pasting 00015 as minutes gives 15.
- A hibernate or sleep timer still runs when another program briefly locks the settings file at the target time.
- The card always shows the time that is really running, also when a +15 min or -15 min change could not be applied.
- Choosing Exit in the tray menu right as the timer ends closes Shutdown properly instead of leaving it hidden.
- Settings saved by a newer version are kept instead of being reset to defaults.
- Uninstalling no longer cancels a shutdown or restart that another program set up.
- The log replaces your user folder with %USERPROFILE% in every message and keeps correct times across a daylight saving change.
- The window title sits level with the logo.

## [1.3.0] - 2026-11-27

### Fixed
- The note that a duration is too long goes away once a new duration is chosen.
- Screen readers read the preset chips as "15 minutes" or "1 hour" instead of the abbreviations.
- With a light Windows accent colour (for example yellow), the start button text is now black instead of hard-to-read white.
- A settings file that is only locked for a moment (for example by a virus scanner) is no longer replaced with defaults, so a saved schedule stays.
- Starting Shutdown while a copy already runs as administrator now says so instead of doing nothing.
- A hanging shutdown.exe blocks the window for at most 5 seconds instead of 15.
- When startup takes more than one second, the log shows how long each step took through the first frame.
- If Windows refuses to go to sleep, the window now says so instead of only turning the display off.
- The command line ends with exit code 2 or 3 when the open window could not take the command, so scripts can tell.
- The log and copied error details show %USERPROFILE% instead of a path that contains the account name.
- Setup for all users explains how to remove a copy installed for one account instead of reporting a failed uninstall.

### Changed
- Dark mode looks like Windows 11 itself: buttons and number fields stand out by a slightly lighter fill instead of bright outlines. Light mode is less glaring, with clearly outlined controls set slightly darker than their panel.
- Icons such as the stopwatch and the restart arrow are drawn smoothly instead of with a jagged, flattened bottom edge.
- The schedule button fills its row, with Cancel schedule on the pending card.
- The schedule button shows Reschedule while a schedule is pending.
- You can add 15 minutes or 1 hour to a schedule from its pending card.
- The window title shows the action and the time left (for example "Shut down: 0:10:00"), and the taskbar button shows the countdown progress.
- In the last minute, the window comes into view and flashes without taking keyboard focus.
- Windows names Shutdown in its warning for a scheduled shutdown or restart.
- Countdown minutes carry into hours as you step or type, and the target time updates while you type.
- Press Enter to schedule the selected action.
- The preset that matches the countdown stays highlighted.
- Dates shown for the current day and the next day use Today and Tomorrow.
- Action and timing choices have tooltips that explain what they do.
- A badge explains when hibernation is unavailable and can be reached with the keyboard. Turning hibernation or sleep on or off in Windows updates the buttons once the window comes to the front.
- Sleep is available as a fourth action, with a countdown that runs in the app. The four actions sit in a 2×2 grid in a narrower window.
- The command line can schedule or cancel an action, including when Shutdown is already open.
- The taskbar jump list can schedule a shutdown in 30 minutes or 1 hour, or cancel it.
- Minimizing moves Shutdown to the notification area, where its menu can reopen the window, add 15 minutes, cancel a schedule or exit.
- Releases include a setup program for the current user or all users, with an option to copy a portable executable. Its last page offers to start Shutdown and to create a desktop shortcut. Setup updates an installed copy in place and closes a running Shutdown by itself; it asks first only while hibernation or sleep is scheduled.
- The highlight slides to the newly chosen action, timing mode or preset; with Windows animations turned off it moves at once.
- The note for hibernation and sleep puts "Keep this window open" on its own line.
- Uninstalling cancels a shutdown or restart that Shutdown scheduled. Deleting settings on uninstall removes only Shutdown's own files.

## [1.2.2] - 2026-11-21

### Fixed
- If a new time became too close while the old schedule was being cancelled, the app now says that the old schedule is gone and no new one was set.
- A newer version no longer takes over while this window holds a schedule that could not be saved, since the new version would not show it.
- The default time on the date page is one real hour ahead, also on the days the clock changes.
- A settings file that cannot be read is kept as `Shutdown.settings.json.bad` before it is replaced with defaults.
- Number fields: a touchpad swipe steps once per wheel notch instead of jumping, Space is ignored, and pasted numbers with spaces or a line break around them are accepted.
- Keyboard focus stays in the window when the previous-day button or Cancel schedule turns itself off.
- Switching high contrast on or off applies the new colours at once.

### Changed
- `build.bat` only builds and no longer starts the app; `NOSTART` is gone.

## [1.2.1] - 2026-11-14

### Changed
- The window has its own title bar with a larger logo and title; only Minimize and Close remain, the unused Maximize button is gone.
- Starting a newer version while an older one is open closes the older one and opens the new one. Only while a hibernate countdown runs does the open window stay, and it says why.
- The app icon is redrawn: a shorter stem with a clear gap to the ring, sharp at small sizes.
- On the date page, Today sits on the left and Tomorrow on the right at the same width, so the date between the arrows is centred.
- The hibernate note has a clearer info badge and an accent border.
- The power symbol on the buttons is drawn as a vector, so its ring stays round at every display scale.
- The cross on Cancel schedule is larger and level with the text.

### Fixed
- Starting the app while it is already open brings the open window to the front instead of leaving it behind other windows.

## [1.2.0] - 2026-11-07

### Changed
- The right-click menu of the number fields and messages matches the light and dark look and the app language instead of the grey Windows menu.
- In dark mode, buttons and selected options use a deeper accent blue with white text.
- The target time in the middle uses a calm neutral colour instead of blue, and the hibernate note uses the same bright text colour.
- Restart uses a cleaner circular arrow icon.
- English texts say "hibernation" where a noun is meant, such as "Schedule hibernation".
- German texts write days out ("1 Tag", "2 Tage") instead of "Tg.".
- The time left on the scheduled card is shown in the normal text colour, turns yellow in the last 5 minutes and red in the last minute.
- The version and copyright line at the bottom of the window is gone; the window is a little smaller.
- Dates and times follow the Windows regional format, also when it differs from the display language.

### Fixed
- In high contrast mode, a button under the mouse pointer keeps readable text, and a disabled Start button no longer looks selected.
- A hibernate countdown counts on the time since Windows started, so setting the clock can no longer start it early.
- During the repeated hour when summer time ends, a time later in that hour can still be scheduled.
- If shutdown.exe hangs and the schedule cannot be taken back, the card and Cancel stay available.
- A schedule that could not be saved says so instead of disappearing after a restart of the app.
- The close warning disappears once the hibernate countdown has run, and comes to the front when the window is closed from the taskbar while minimized.
- Screen readers announce a new message also the first time it appears.
- The numbers in the time fields sit in the middle between the arrows, and the colon sits level with them.
- The window is no longer pulled onto the main screen when it sits on a screen below it.
- Native Windows libraries are loaded only from the system folder.

## [1.1.0] - 2026-10-29

### Changed
- The target date and time (or the time left, for a date) is shown larger, right above the time fields.
- Shutdown and restart are always forced (`/f`); the Force switch is gone. If you used them with Force off, open apps are now closed without asking to save, so save your work before the time is up. Only hibernate is still timed by the app and needs the window open.
- The countdown quick picks are 15 min, 30 min, 1 h, 2 h and 3 h, and the command line is gone.

### Fixed
- A typed value above a field's maximum (such as 75 minutes) now counts as the maximum at once, so the shown target time no longer lags behind the field.

## [1.0.0] - 2026-10-16

### Changed
- Cancelling no longer shows a confirmation message; the countdown card simply disappears.
- An app-run countdown (Force off, or Hibernate) keeps the PC from going to sleep on its own, so it no longer misses its time while unattended. Sleep started by hand still pauses it.
- A date and time must be at least 1 minute ahead.
- The "in ..." summary rounds up to the next minute.
- Always one window: a second start brings the running one to the front.
- Clearer English and German texts; keyboard focus is visible on the command line and messages, and screen readers announce why scheduling is not possible.

### Fixed
- A schedule handed to Windows stays visible and cancellable after the clock is set, and its time left stays right.
- After a Fast Startup boot, a schedule from before is no longer shown as still pending.
- A settings file from a newer version is no longer overwritten.
- A normal start while a copy runs as administrator exits quietly instead of showing an error.
- Starting the app again right after closing it no longer fails silently while the old copy is still exiting.
- A schedule from before a restart no longer shows up as still pending.
- If `shutdown.exe` hangs while scheduling, it is stopped and the schedule is cancelled, so no hidden forced shutdown remains.
- A shutdown handed to Windows stays cancellable after its time, in case Windows runs it late (for example after sleep).
- Typing a minute above 59 or an hour above 23 no longer wraps around silently.
- The command line can be selected and copied in date mode.
- Displayed times follow a time zone change while the app is open.
- Error messages are announced by screen readers.
- `"Theme"` in the settings file is no longer case sensitive.

## [0.1.0] - 2026-10-16

### Added
- First version: schedule shutdown, restart or hibernate by countdown or by date and time, cancel a scheduled shutdown.
- Force switch; without it, and for hibernate, the app runs the countdown itself and asks before closing.
- English or German picked from the Windows language; light/dark mode and accent colour follow Windows; settings in `%APPDATA%\Shutdown`.
