using System;
using System.Windows;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        void ReplaceSchedule(PowerAction action, Func<ScheduleResult> compute, TimeSpan? total = null)
        {
            // A +/- not handed over yet: if the old schedule cannot be taken back, the card shows its real target again.
            var handed = _handed;
            var adjusted = _pending;
            DropAdjust();
            HideMessage();
            if (TryOverride(action, compute, total)) return;
            if (!TryRun(Schedule.AbortArgs, out int abortCode))
            {
                RevertDropped(adjusted, handed);
                return;
            }
            if (!AbortSucceeded(abortCode))
            {
                RevertDropped(adjusted, handed);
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
                bool cleared = Persist();
                if (stopRunner) StopRunner(cleared);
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
            // The old runner goes only now: the settings no longer hold its schedule. One that stays would hold the
            // lock, so a new runner could not take over; its error stays on screen instead.
            bool oldGone = !stopRunner || StopRunner(saved);
            if (_pending?.AppTimed == true && oldGone) StartRunner(saved);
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
            // The last-minute warning belonged to the old time; staying on top would last until the new one.
            ResetLastMinuteWarning();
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

        /// <summary>Set when a saved hibernate or sleep schedule had to be dropped at startup because no runner would start.</summary>
        bool _restoreFailed;

        /// <summary>Uptime of the last restart of a runner that had ended on its own.</summary>
        TimeSpan? _revivedAt;

        /// <summary>A runner that ends again this soon after a restart is not started a third time.</summary>
        internal static readonly TimeSpan ReviveQuiet = TimeSpan.FromMinutes(1);

        /// <summary>Starts the runner again for the schedule that is still saved; false when it does not come up.</summary>
        bool ReviveRunner(PowerAction action)
        {
            bool started;
            try { started = _control.Start(); }
            catch (InvalidOperationException ex) { Log.Write("runner restart failed", ex); started = false; }
            Log.Write(started ? "runner restarted for the saved " + action : "runner restart failed for the saved " + action);
            if (started) _revivedAt = Uptime();
            return started;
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

            // The saved schedule is what counts; its runner only carries it out. A runner that ended while the
            // schedule is still saved (ended from outside, replaced by an update) is simply started again.
            bool appTimed = Schedule.IsAppTimed(stored.Action);
            if (appTimed && !_control.IsAlive() &&
                (!StoredSchedule.BootVerified(settings, BootMarker) || !ReviveRunner(stored.Action)))
            {
                Log.Write("pending " + stored.Action + " dropped: no runner");
                _restoreFailed = true;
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
