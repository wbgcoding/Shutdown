using System;

namespace Shutdown.Core
{
    internal enum RunnerOutcome
    {
        /// <summary>No hibernate or sleep schedule is stored (cleared, from before a restart, or another action).</summary>
        NothingPending,
        /// <summary>The window cancelled the schedule or replaced it with another one.</summary>
        Cancelled,
        /// <summary>The target passed while the PC was off or asleep; nothing was run.</summary>
        Missed,
        /// <summary>The action was started.</summary>
        Fired
    }

    /// <summary>The settings file could not be read (locked, not damaged): no statement about whether a schedule is saved.</summary>
    internal sealed class SettingsUnreadableException : System.IO.IOException
    {
        public SettingsUnreadableException() : base("settings file not readable") { }
    }

    /// <summary>
    /// Waits for the stored hibernate or sleep schedule and runs it, without any window. Windows has no timer
    /// for these two actions, so this is what a closed window leaves behind. Everything the outside world
    /// provides comes in through the constructor, so the tests drive it without waiting or powering anything down.
    /// </summary>
    internal sealed class ScheduleRunner
    {
        /// <summary>A run this late (the PC was asleep at the target) is skipped instead of firing on wake.</summary>
        public static readonly TimeSpan MissedGrace = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Longest single wait. A system wait does not count the time the PC slept, so after waking up the
        /// runner compares with the uptime again within this time.
        /// </summary>
        public static readonly TimeSpan WaitStep = TimeSpan.FromSeconds(30);

        /// <summary>How long an unreadable settings file is retried before the schedule the runner holds is acted on.</summary>
        public static readonly TimeSpan UnreadableGrace = TimeSpan.FromSeconds(10);

        static readonly TimeSpan UnreadablePause = TimeSpan.FromSeconds(1);

        readonly Func<StoredSchedule> _load;
        readonly Func<TimeSpan> _uptime;
        readonly Func<TimeSpan, bool> _waitForCancel;
        readonly Action _resetCancel;
        readonly Action<bool> _keepAwake;
        readonly IShutdownRunner _shutdown;
        readonly ISuspendRunner _suspend;
        readonly Action<string> _log;
        readonly Func<StoredSchedule, bool> _clearStored;
        readonly Action _signalCancel;
        readonly Action _settle;
        readonly Action<TimeSpan> _pause;
        volatile StoredSchedule _pending;

        /// <param name="load">Reads the stored schedule; null when there is none; throws <see cref="SettingsUnreadableException"/> when the file could not be read.</param>
        /// <param name="uptime">Time since Windows started.</param>
        /// <param name="waitForCancel">Waits up to the given time; true as soon as the schedule was cancelled.</param>
        /// <param name="resetCancel">Clears a cancel signal that turned out not to mean this schedule.</param>
        /// <param name="keepAwake">Holds or releases the request that keeps the PC from idling to sleep.</param>
        /// <param name="clearStored">Removes the given schedule from the settings when it is still the saved one; true when it is gone.</param>
        /// <param name="signalCancel">Wakes the wait for a cancel; used after the schedule was cleared.</param>
        /// <param name="settle">Called when the run is about to fire or has ended, so a notification can be taken down.</param>
        /// <param name="pause">Sleeps between reads of an unreadable settings file (the thread sleeps when omitted).</param>
        public ScheduleRunner(Func<StoredSchedule> load, Func<TimeSpan> uptime, Func<TimeSpan, bool> waitForCancel,
            Action resetCancel, Action<bool> keepAwake, IShutdownRunner shutdown, ISuspendRunner suspend, Action<string> log,
            Func<StoredSchedule, bool> clearStored = null, Action signalCancel = null, Action settle = null,
            Action<TimeSpan> pause = null)
        {
            _load = load;
            _uptime = uptime;
            _waitForCancel = waitForCancel;
            _resetCancel = resetCancel;
            _keepAwake = keepAwake;
            _shutdown = shutdown;
            _suspend = suspend;
            _log = log;
            _clearStored = clearStored;
            _signalCancel = signalCancel;
            _settle = settle;
            _pause = pause ?? System.Threading.Thread.Sleep;
        }

        /// <summary>The schedule the run is waiting for right now; null before it started and after it ended.</summary>
        public StoredSchedule Pending => _pending;

        /// <summary>
        /// The cancel button of the notification, on another thread than <see cref="Run"/>: clears the schedule the
        /// notification showed from the settings (the window is gone, so the runner does it) and wakes the wait, which
        /// then ends as cancelled because nothing is saved any more. The shown schedule can be a later one than the run
        /// waits for (the window postponed it); False when it was already replaced or removed.
        /// </summary>
        public bool CancelFromNotification(StoredSchedule shown)
        {
            if (shown == null || _clearStored == null || _signalCancel == null) return false;
            if (!_clearStored(shown))
            {
                _log("cancel from notification failed, the saved schedule changed or could not be saved");
                return false;
            }
            _log("cancelled from notification");
            _signalCancel();
            return true;
        }

        public RunnerOutcome Run()
        {
            var schedule = ReadPatiently(out bool unreadable);
            if (schedule == null)
            {
                if (unreadable) _log("settings unreadable, no schedule known, nothing run");
                return RunnerOutcome.NothingPending;
            }

            bool awake = false;
            _pending = schedule;
            try
            {
                while (true)
                {
                    var left = schedule.Due - _uptime();
                    if (left > TimeSpan.Zero)
                    {
                        if (!awake)
                        {
                            // Idle sleep would swallow the run, so the PC stays awake until the target.
                            _keepAwake(true);
                            awake = true;
                        }
                        if (_waitForCancel(left < WaitStep ? left : WaitStep) && !StillStored(schedule))
                            return RunnerOutcome.Cancelled;
                        continue;
                    }

                    // At the target: read again, the window may have cancelled or postponed it in the meantime.
                    // A file that cannot be read says nothing: it was never seen without this schedule, so it stays.
                    var current = ReadPatiently(out unreadable);
                    if (unreadable)
                    {
                        _log("settings unreadable, running the schedule held");
                        current = schedule;
                    }
                    if (current == null) return RunnerOutcome.Cancelled;
                    left = schedule.Due - _uptime();
                    if (current.Due != schedule.Due || current.Action != schedule.Action)
                    {
                        schedule = current;
                        _pending = schedule;
                        continue;
                    }

                    if (-left > MissedGrace)
                    {
                        _log("target passed while the PC was off or asleep, nothing run");
                        return RunnerOutcome.Missed;
                    }

                    if (awake) _keepAwake(false);
                    awake = false;
                    _pending = null;
                    _settle?.Invoke();
                    Fire(schedule.Action);
                    return RunnerOutcome.Fired;
                }
            }
            finally
            {
                _pending = null;
                if (awake) _keepAwake(false);
                _settle?.Invoke();
            }
        }

        /// <summary>
        /// The settings file decides, not the signal: the window clears the schedule before it signals, so a signal
        /// while the very same schedule is still saved came from somewhere else (a stray signal, an older copy)
        /// and must not drop a schedule the user still sees. The signal is cleared and the wait goes on.
        /// </summary>
        bool StillStored(StoredSchedule schedule)
        {
            // Cleared before the file is read: a window that saves and signals in between is then either seen in
            // the file or leaves its signal set for the next wait.
            _resetCancel();
            var current = Read(out _);
            if (current == null || current.Action != schedule.Action || current.Due != schedule.Due) return false;
            _log("cancel signal ignored, the schedule is still saved");
            return true;
        }

        StoredSchedule Read(out bool unreadable)
        {
            try
            {
                unreadable = false;
                return Usable(_load());
            }
            catch (SettingsUnreadableException)
            {
                unreadable = true;
                return null;
            }
        }

        // A read that hits a lock is repeated for a while: a missing answer must not look like a cancel.
        StoredSchedule ReadPatiently(out bool unreadable)
        {
            var schedule = Read(out unreadable);
            if (!unreadable) return schedule;
            _log("settings unreadable, trying again");
            var giveUp = _uptime() + UnreadableGrace;
            while (unreadable && _uptime() < giveUp)
            {
                _pause(UnreadablePause);
                schedule = Read(out unreadable);
            }
            return schedule;
        }

        // Windows-timed actions are not this runner's; a target beyond the Windows timer limit is garbage.
        StoredSchedule Usable(StoredSchedule schedule) =>
            schedule != null && Schedule.IsAppTimed(schedule.Action) &&
            (schedule.Due - _uptime()).TotalSeconds <= Schedule.MaxSeconds ? schedule : null;

        void Fire(PowerAction action)
        {
            try
            {
                if (action == PowerAction.Sleep)
                {
                    string error = _suspend.Run();
                    _log(error == null ? "sleep started" : "sleep failed: " + error);
                }
                else
                {
                    string args = Schedule.ArgsFor(action, 0, null);
                    int code = _shutdown.Run(args);
                    _log("shutdown " + args + " -> " + code);
                }
            }
            catch (Exception ex)
            {
                _log("running the schedule failed: " + ex.Message);
            }
        }
    }
}
