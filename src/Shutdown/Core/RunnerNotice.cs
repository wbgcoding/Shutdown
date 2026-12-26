using System;
using System.Collections.Generic;
using System.Threading;

namespace Shutdown.Core
{
    /// <summary>The texts of the "window was killed" notification.</summary>
    internal sealed class NoticeTexts
    {
        public string Title { get; set; }
        public string Body { get; set; }
        public string CancelLabel { get; set; }
        public string OpenLabel { get; set; }

        /// <summary>
        /// The texts in the language the given Loc has applied; the body names the action and when it is due. The body
        /// already says "at", so the time stands alone for today and carries its date on any other day.
        /// </summary>
        public static NoticeTexts From(Loc loc, PowerAction action, DateTime target, DateTime now)
        {
            string when = target.Date == now.Date ? loc.TimeText(target) : loc.DateText(target) + " " + loc.TimeText(target);
            return new NoticeTexts
            {
                Title = loc["NotifyTitle"],
                Body = loc.F("NotifyBody", loc["Act" + action], when),
                CancelLabel = loc["NotifyCancel"],
                OpenLabel = loc["NotifyOpen"]
            };
        }
    }

    /// <summary>
    /// The runner's notification for a killed window: the timer still runs, with a button to end it and one to open
    /// the window again. At most one notification is up; it goes away when a window is back or the run ends.
    /// </summary>
    internal sealed class RunnerNotice
    {
        public const string CancelArgument = "cancel";
        public const string OpenArgument = "open";

        /// <summary>How long Stop waits for a notification that is still being shown, in milliseconds.</summary>
        internal const int StopWait = 500;

        readonly IToast _toast;
        readonly Func<StoredSchedule> _pending;
        readonly Func<TimeSpan> _uptime;
        readonly Func<DateTime> _now;
        readonly Func<StoredSchedule, DateTime, DateTime, NoticeTexts> _texts;
        readonly Func<StoredSchedule, bool> _cancel;
        readonly Action _openWindow;
        readonly Action<string> _log;
        readonly object _gate = new object();
        bool _up;
        StoredSchedule _shown;
        volatile bool _stopped;

        /// <param name="pending">The schedule to report when the window was killed; null when none.</param>
        /// <param name="texts">The texts for a schedule, its target time and the time now.</param>
        /// <param name="cancel">Ends the timer for the schedule the notification showed (its cancel button); runs on the notification's thread.</param>
        /// <param name="openWindow">Starts the window again.</param>
        public RunnerNotice(IToast toast, Func<StoredSchedule> pending, Func<TimeSpan> uptime, Func<DateTime> now,
            Func<StoredSchedule, DateTime, DateTime, NoticeTexts> texts, Func<StoredSchedule, bool> cancel, Action openWindow, Action<string> log)
        {
            _toast = toast;
            _pending = pending;
            _uptime = uptime;
            _now = now;
            _texts = texts;
            _cancel = cancel;
            _openWindow = openWindow;
            _log = log;
        }

        /// <summary>The window was killed: shows the notification, unless there is no schedule left to report.</summary>
        public void WindowKilled()
        {
            if (Show()) _log("window was closed unexpectedly, notification shown");
        }

        bool Show()
        {
            lock (_gate)
            {
                var schedule = _pending();
                if (_stopped || schedule == null) return false;
                DateTime now = _now();
                // Added in UTC: the clock may change between now and the target.
                DateTime target = now.ToUniversalTime().Add(schedule.Due - _uptime()).ToLocalTime();
                var texts = _texts(schedule, target, now);
                // Reading the settings for the texts can outlast the wait in Stop, so the end is checked again.
                if (_stopped) return false;
                _toast.Show(texts.Title, texts.Body,
                    new List<ToastButton> { new ToastButton(texts.CancelLabel, CancelArgument), new ToastButton(texts.OpenLabel, OpenArgument) },
                    OnButton);
                _shown = schedule;
                _up = true;
                if (!_stopped) return true;
                Hide();
                return false;
            }
        }

        /// <summary>A window owns its lock again: the notification has done its job.</summary>
        public void WindowPresent() => Hide();

        /// <summary>The run fires or ends: no notification may stay behind, and none comes later.</summary>
        public void Stop()
        {
            _stopped = true;
            // The gate is held while the notification is being shown; a Show that hangs must not hold the run back.
            Hide(StopWait);
        }

        void Hide(int waitMs = Timeout.Infinite)
        {
            if (!Monitor.TryEnter(_gate, waitMs)) return;
            try
            {
                if (!_up) return;
                _up = false;
                _toast.Hide();
            }
            finally { Monitor.Exit(_gate); }
        }

        void OnButton(string argument)
        {
            if (argument == CancelArgument)
            {
                Hide();
                if (_cancel(_shown)) return;
                _log("the timer could not be cancelled from the notification");
                // The timer still runs, and a notification that is gone says it does not.
                try { Show(); }
                catch (Exception ex) { _log("notification could not be shown again: " + ex.Message); }
            }
            else if (argument == OpenArgument)
            {
                Hide();
                try { _openWindow(); }
                catch (Exception ex) { _log("window could not be opened from the notification: " + ex.Message); }
            }
        }
    }
}
