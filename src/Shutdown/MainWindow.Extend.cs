using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Shutdown.Core;

namespace Shutdown
{
    /// <summary>
    /// The +15 min and +1 h buttons on the pending card: a left click adds, a right click (or Shift+click) takes
    /// off. The card shows each click at once; the schedule itself changes once the clicks stop, so a run of clicks
    /// costs one replacement and one Windows notice instead of one per click.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The step of the short (+15 min) and the long (+1 h) button on the pending card.</summary>
        internal static readonly TimeSpan ExtendShort = TimeSpan.FromMinutes(15), ExtendLong = TimeSpan.FromHours(1);

        /// <summary>Taking time off stops this far before the target, so a click never makes it fire at once.</summary>
        internal static readonly TimeSpan ShortenFloor = TimeSpan.FromMinutes(5);

        /// <summary>Quiet time after the last click before the change is handed over.</summary>
        internal static readonly TimeSpan AdjustSettle = TimeSpan.FromSeconds(1.5);

        // Too close to the target to wait: the old timer would fire before the new one is set.
        static readonly TimeSpan AdjustNoWaitLeft = TimeSpan.FromSeconds(15);

        sealed class Handed
        {
            public TimeSpan Due, Total;
        }

        DispatcherTimer _adjustTimer;
        // What Windows or the runner holds while the card already shows a changed target; null when both agree.
        Handed _handed;

        void OnExtend15(object sender, RoutedEventArgs e) => Adjust(Signed(ExtendShort));

        void OnExtend60(object sender, RoutedEventArgs e) => Adjust(Signed(ExtendLong));

        internal static Func<ModifierKeys> HeldKeys = () => Keyboard.Modifiers;

        static TimeSpan Signed(TimeSpan span) => (HeldKeys() & ModifierKeys.Shift) != 0 ? -span : span;

        void OnShorten(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Adjust(-(sender == Extend60Button ? ExtendLong : ExtendShort));
        }

        /// <summary>Moves the shown target by span (negative: earlier, not past <see cref="ShortenFloor"/>).</summary>
        internal void Adjust(TimeSpan span)
        {
            _lane.Finish();
            var pending = _pending;
            if (pending == null) return;

            var left = pending.Due - Uptime();
            var newLeft = left + span;
            if (span < TimeSpan.Zero && newLeft < ShortenFloor) newLeft = left > ShortenFloor ? ShortenFloor : left;
            var change = newLeft - left;
            if (change == TimeSpan.Zero) return;
            if (newLeft.TotalSeconds > Schedule.MaxSeconds)
            {
                ShowError("ErrTooLong", null, false);
                return;
            }

            HideMessage();
            if (_handed == null) _handed = new Handed { Due = pending.Due, Total = pending.Total };
            pending.Due += change;
            pending.TargetUtc += change;
            pending.Total += change;
            ResetLastMinuteWarning();
            UpdateUi();

            if (_handed.Due - Uptime() <= AdjustNoWaitLeft)
            {
                CommitAdjust();
                return;
            }
            if (_adjustTimer == null)
            {
                _adjustTimer = new DispatcherTimer { Interval = AdjustSettle };
                _adjustTimer.Tick += (s, e) => CommitAdjust();
            }
            _adjustTimer.Stop();
            _adjustTimer.Start();
        }

        /// <summary>Hands the shown target to Windows or the runner. Runs when the clicks stop and before the window closes.</summary>
        internal void CommitAdjust()
        {
            _adjustTimer?.Stop();
            var handed = _handed;
            var pending = _pending;
            _handed = null;
            if (handed == null || pending == null || pending.Due == handed.Due) return;

            if (pending.AppTimed && pending.Due > handed.Due)
            {
                // The runner reads the settings again when the old target comes up and then waits for the new one.
                _settings.PendingDue = (long)pending.Due.TotalMilliseconds;
                if (Persist()) return;
                // The next save would otherwise write the target the runner was never told about.
                _settings.PendingDue = (long)handed.Due.TotalMilliseconds;
                Revert(pending, handed);
                ShowError("ErrPostponeNotSaved", null, true);
                return;
            }

            // Windows' timer, or an earlier target the waiting runner would only see too late: replace it.
            // From the uptime target: a clock change not yet seen by OnTimeChanged must not move it.
            var due = pending.Due;
            ScheduleResult Compute()
            {
                var left = due - Uptime();
                double seconds = left.TotalSeconds;
                if (seconds > Schedule.MaxSeconds) return ScheduleResult.Invalid("ErrTooLong");
                if (seconds <= 0) return ScheduleResult.Invalid("ErrPast");
                return ScheduleResult.Valid(NowUtc() + left, (int)Math.Ceiling(seconds));
            }
            Hand(pending, async () =>
            {
                await Replace(pending.Action, Compute, pending.Total);
                // The old schedule could not be taken back, so it still runs as it was.
                if (_pending == pending) Revert(pending, handed);
            });
        }

        /// <summary>Forgets a changed target that was not handed over yet (the schedule is replaced or cancelled anyway).</summary>
        void DropAdjust()
        {
            _adjustTimer?.Stop();
            _handed = null;
        }

        /// <summary>Puts back the target of a +/- that DropAdjust forgot, when that schedule is still the one shown.</summary>
        void RevertDropped(Pending pending, Handed handed)
        {
            if (pending != null && handed != null && _pending == pending) Revert(pending, handed);
        }

        void Revert(Pending pending, Handed handed)
        {
            // By the difference: the clock may have been set since, and the shown time with it.
            pending.TargetUtc += handed.Due - pending.Due;
            pending.Due = handed.Due;
            pending.Total = handed.Total;
            UpdateUi();
        }
    }
}
