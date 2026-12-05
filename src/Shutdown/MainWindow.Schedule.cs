using System;
using System.Windows;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        void ReplaceSchedule(PowerAction action, Func<ScheduleResult> compute, TimeSpan? total = null)
        {
            DropAdjust();
            HideMessage();
            if (TryOverride(action, compute, total)) return;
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
        /// A pending Windows timer is moved to the new time in one call, without the abort that makes Windows show
        /// a "cancelled" notice. Only shutdown or restart onto shutdown or restart; anything else, or a failed call,
        /// returns false and the caller aborts and schedules anew.
        /// </summary>
        bool TryOverride(PowerAction action, Func<ScheduleResult> compute, TimeSpan? total)
        {
            if (_pending == null || _pending.AppTimed || Schedule.IsAppTimed(action) || !(_runner is IShutdownOverride over)) return false;
            var result = compute();
            if (!result.Ok) return false;
            int code;
            try { code = over.Override(action, result.Seconds, Loc.I["ShutdownComment"]); }
            catch (Exception ex) when (!(ex is InvalidOperationException) || !ShutdownRunner.BlockedForTests)
            {
                Log.Write("shutdown override failed", ex);
                return false;
            }
            Log.Write("shutdown override " + action + " " + result.Seconds + " -> " + code);
            if (code != 0) return false;

            var remaining = result.TargetUtc - NowUtc();
            _pending = new Pending
            {
                Action = action,
                TargetUtc = result.TargetUtc,
                Due = Uptime() + remaining,
                Total = total ?? remaining,
                AppTimed = false
            };
            StoredSchedule.Store(_settings, action, _pending.Due, BootMarker());
            if (!Persist() && _msgKind == MessageKind.None) ShowInfo("MsgNotSaved");
            UpdateUi();
            return true;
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
            if (stored == null)
            {
                // Every silent way a saved schedule can vanish leaves a line, so a missing card can be traced.
                if (settings?.PendingDue != null)
                    Log.Write("pending " + settings.PendingAction + " not restored: boot " + settings.PendingBoot + " now " + BootMarker());
                return null;
            }

            var uptime = Uptime();
            double remainingMs = stored.Due.TotalMilliseconds - uptime.TotalMilliseconds;
            if (remainingMs <= 0 || remainingMs > Schedule.MaxSeconds * 1000d)
            {
                Log.Write("pending " + stored.Action + " not restored: " + (long)remainingMs + " ms left");
                return null;
            }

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
