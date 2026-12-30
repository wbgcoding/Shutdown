using System;
using System.Threading.Tasks;
using System.Windows;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        // Hands schedules to Windows and the runner, one after the other.
        readonly WorkLane _lane;

        internal bool IsHandingOver => _lane.IsBusy;

        // Until a hand-over is done the window already shows what it leads to (null: no schedule).
        bool _showsAhead;
        Pending _ahead;

        /// <summary>The schedule the window shows: the one on its way, else the one Windows or the runner holds.</summary>
        Pending Shown => _showsAhead ? _ahead : _pending;

        /// <summary>
        /// Shows the outcome at once and does the work behind it. Starting a process takes a good part of a second,
        /// and a card that came only then felt stuck. Work that fails puts the true state back beside its error.
        /// </summary>
        void Hand(Pending ahead, Func<Task> work)
        {
            // A +/- still waiting for the clicks to stop belongs to the work now: handed over on its own meanwhile, it
            // would take the place of a cancel that waits for its turn.
            _adjustTimer?.Stop();
            _showsAhead = true;
            _ahead = ahead;
            UpdateUi();
            _lane.Run(async () =>
            {
                try { await work(); }
                finally
                {
                    // Newer work that waits has already shown its own outcome.
                    if (!_lane.HasWaiting)
                    {
                        _showsAhead = false;
                        _ahead = null;
                        // The final target can lie a moment later than the one shown so far; that is no change to roll.
                        if (_shownDue != null && _pending != null) _shownDue = _pending.Due;
                        UpdateUi();
                    }
                }
            });
        }

        Pending Planned(PowerAction action, ScheduleResult result, TimeSpan? total)
        {
            var remaining = result.TargetUtc - NowUtc();
            return new Pending
            {
                Action = action,
                TargetUtc = result.TargetUtc,
                Due = Uptime() + remaining,
                Total = total ?? remaining,
                AppTimed = Schedule.IsAppTimed(action)
            };
        }

        void ReplaceSchedule(PowerAction action, Func<ScheduleResult> compute)
        {
            var result = compute();
            Hand(result.Ok ? Planned(action, result, null) : Shown, () => Replace(action, compute, null));
        }

        async Task Replace(PowerAction action, Func<ScheduleResult> compute, TimeSpan? total)
        {
            // A +/- not handed over yet: if the old schedule cannot be taken back, the card shows its real target again.
            var handed = _handed;
            var adjusted = _pending;
            DropAdjust();
            HideMessage();
            if (await TryOverride(action, compute, total)) return;
            if (!(await TryRun(Schedule.AbortArgs) is int abortCode))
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
                bool cleared = await PersistAway(3);
                // Left in the file, the old schedule would come back with the next window.
                if (!cleared && _fileAction != null) ShowError(AbortFailedKey, FileNotSaved, true);
                if (stopRunner) await StopRunner(cleared);
                return;
            }

            bool appTimed = Schedule.IsAppTimed(action);
            if (appTimed || await Execute(Schedule.ArgsFor(action, result.Seconds, Loc.I["ShutdownComment"])))
            {
                _pending = Planned(action, result, total);
                StoredSchedule.Store(_settings, action, _pending.Due, await WorkLane.Slow(() => BootMarker()));
            }
            bool saved = await PersistAway(_pending == null ? 3 : 1);
            // The old runner goes only now: the settings no longer hold its schedule. One that stays would hold the
            // lock, so a new runner could not take over; its error stays on screen instead.
            bool oldGone = !stopRunner || await StopRunner(saved);
            if (_pending?.AppTimed == true && oldGone) await StartRunner(saved);
            else if (!saved && _pending != null && _msgKind == MessageKind.None) ShowInfo("MsgNotSaved");
            // The new one failed and the old one is still in the file, so it would come back with the next window.
            else if (!saved && _pending == null && _fileAction != null)
                ShowError(_msgKey ?? AbortFailedKey, _msgDetail == null ? FileNotSaved : _msgDetail + Environment.NewLine + FileNotSaved, true, retry: true);
        }

        /// <summary>
        /// A pending Windows timer is moved to the new time in one call, without the abort that makes Windows show
        /// a "cancelled" notice. Only shutdown or restart onto shutdown or restart; anything else, or a failed call,
        /// returns false and the caller aborts and schedules anew.
        /// </summary>
        async Task<bool> TryOverride(PowerAction action, Func<ScheduleResult> compute, TimeSpan? total)
        {
            if (_pending == null || _pending.AppTimed || Schedule.IsAppTimed(action) || !(_runner is IShutdownOverride over)) return false;
            var result = compute();
            if (!result.Ok) return false;
            int code;
            string comment = Loc.I["ShutdownComment"];
            try { code = await WorkLane.Slow(() => over.Override(action, result.Seconds, comment)); }
            catch (Exception ex) when (!(ex is InvalidOperationException) || !ShutdownRunner.BlockedForTests)
            {
                Log.Write("shutdown override failed", ex);
                return false;
            }
            Log.Write("shutdown override " + action + " " + result.Seconds + " -> " + code);
            if (code != 0) return false;

            // The last-minute warning belonged to the old time; staying on top would last until the new one.
            ResetLastMinuteWarning();
            _pending = Planned(action, result, total);
            StoredSchedule.Store(_settings, action, _pending.Due, await WorkLane.Slow(() => BootMarker()));
            if (!await PersistAway() && _msgKind == MessageKind.None) ShowInfo("MsgNotSaved");
            return true;
        }

        /// <summary>
        /// Starts the runner for the schedule just stored. Without a saved schedule or a runner nothing would run it,
        /// so the schedule is dropped again and the error says so.
        /// </summary>
        async Task StartRunner(bool saved)
        {
            bool started = false;
            if (saved)
            {
                try { started = await WorkLane.Slow(() => _control.Start()); }
                catch (InvalidOperationException ex) { Log.Write("runner start failed", ex); }
            }
            if (started)
            {
                // An earlier schedule's restart says nothing about this runner.
                _revivedAt = null;
                return;
            }
            _pending = null;
            _settings.ClearPending();
            bool cleared = await PersistAway(3);
            // Left in the file, the schedule would come back with the next window; Retry clears it.
            bool left = !cleared && _fileAction != null;
            ShowError("ErrRunnerStart", left ? FileNotSaved : null, true, retry: left);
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
