using System;
using System.Windows;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        void OnExtend15(object sender, RoutedEventArgs e) => Extend(TimeSpan.FromMinutes(15));

        void OnExtend60(object sender, RoutedEventArgs e) => Extend(TimeSpan.FromHours(1));

        void Extend(TimeSpan span)
        {
            var pending = _pending;
            if (pending == null) return;

            var targetUtc = pending.TargetUtc + span;
            ScheduleResult ComputeExtension()
            {
                double seconds = (targetUtc - NowUtc()).TotalSeconds;
                if (seconds > Schedule.MaxSeconds) return ScheduleResult.Invalid("ErrTooLong");
                // Windows can leave a pending card visible past its target.
                if (!pending.AppTimed && seconds <= 0) return ScheduleResult.Invalid("ErrPast");
                return ScheduleResult.Valid(targetUtc, (int)Math.Ceiling(seconds));
            }

            var result = ComputeExtension();
            if (!result.Ok)
            {
                ShowError(result.ErrorKey, null, false);
                return;
            }

            if (pending.AppTimed)
            {
                // The runner reads the new target from the settings when the old one comes up.
                HideMessage();
                var oldDue = _settings.PendingDue;
                _settings.PendingDue = (long)(pending.Due + span).TotalMilliseconds;
                if (!Persist())
                {
                    _settings.PendingDue = oldDue;
                    ShowError("ErrRunnerStart", null, true);
                    return;
                }
                pending.TargetUtc = targetUtc;
                pending.Due += span;
                pending.Total += span;
                ResetLastMinuteWarning();
                UpdateUi();
                return;
            }

            ReplaceSchedule(pending.Action, ComputeExtension, pending.Total + span);
        }

        void ReplaceSchedule(PowerAction action, Func<ScheduleResult> compute, TimeSpan? total = null)
        {
            HideMessage();
            if (!TryRun(Schedule.AbortArgs, out int abortCode)) return;
            if (!AbortSucceeded(abortCode))
            {
                ShowRunError(Schedule.AbortArgs, abortCode);
                return;
            }
            bool replaced = _pending != null;
            bool stopRunner = _pending?.AppTimed == true;
            ClearPending(persist: false);

            // Recompute after the abort so its runtime does not count toward the new timer.
            var result = compute();
            if (!result.Ok)
            {
                if (replaced) ShowInfo("MsgOldCancelled");
                Persist();
                if (stopRunner) StopRunner();
                UpdateUi();
                return;
            }

            bool appTimed = Schedule.IsAppTimed(action);
            if (appTimed || Execute(Schedule.ArgsFor(action, result.Seconds, Loc.I["ShutdownComment"]), out bool maybeScheduled) || maybeScheduled)
            {
                var uptime = Uptime();
                var remaining = result.TargetUtc - NowUtc();
                _pending = new Pending
                {
                    Action = action,
                    TargetUtc = result.TargetUtc,
                    Due = uptime + remaining,
                    Total = total ?? remaining,
                    AppTimed = appTimed
                };
                StoredSchedule.Store(_settings, action, _pending.Due, BootMarker());
            }
            bool saved = Persist();
            // The old runner goes only now: the settings no longer hold its schedule.
            if (stopRunner) StopRunner();
            if (_pending?.AppTimed == true) StartRunner(saved);
            else if (!saved && _pending != null && _msgKind == MessageKind.None) ShowInfo("MsgNotSaved");
            UpdateUi();
        }

        /// <summary>
        /// Starts the runner for the schedule just stored. Without a saved schedule or a runner nothing would run it,
        /// so the schedule is dropped again and the error says so.
        /// </summary>
        void StartRunner(bool saved)
        {
            bool started = false;
            if (saved)
            {
                try { started = _control.Start(); }
                catch (InvalidOperationException ex) { Log.Write("runner start failed", ex); }
            }
            if (started) return;
            _pending = null;
            _settings.ClearPending();
            Persist();
            ShowError("ErrRunnerStart", null, true);
        }

        Pending RestorePending(Settings settings)
        {
            var stored = StoredSchedule.Read(settings, BootMarker);
            if (stored == null) return null;

            var uptime = Uptime();
            double remainingMs = stored.Due.TotalMilliseconds - uptime.TotalMilliseconds;
            if (remainingMs <= 0 || remainingMs > Schedule.MaxSeconds * 1000d) return null;

            // Hibernate and sleep only count while their runner process waits for them.
            bool appTimed = Schedule.IsAppTimed(stored.Action);
            if (appTimed && !_control.IsAlive())
            {
                Log.Write("pending " + stored.Action + " dropped: no runner");
                return null;
            }

            var remaining = stored.Due - uptime;
            return new Pending
            {
                Action = stored.Action, Due = stored.Due, Total = remaining, TargetUtc = NowUtc() + remaining, AppTimed = appTimed
            };
        }
    }
}
