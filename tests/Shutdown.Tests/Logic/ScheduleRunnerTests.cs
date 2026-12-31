using System;
using System.Collections.Generic;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class ScheduleRunnerTests
    {
        const string Marker = "boot:42";

        /// <summary>A runner on a fake clock: waiting moves the clock, nothing really waits.</summary>
        sealed class Rig
        {
            public TimeSpan Now = TimeSpan.FromHours(10);
            public StoredSchedule Stored;
            public readonly FakeRunner Shutdown = new FakeRunner();
            public readonly FakeSuspendRunner Suspend = new FakeSuspendRunner();
            public readonly List<bool> Awake = new List<bool>();
            public readonly List<string> Log = new List<string>();
            public readonly List<TimeSpan> Waits = new List<TimeSpan>();
            /// <summary>Runs after each wait: the window cancelling or postponing, or the PC sleeping.</summary>
            public Action<int> AfterWait = n => { };
            /// <summary>Set to cancel from the Nth wait on (1-based); 0 never. Like the window, the cancel clears the stored schedule first.</summary>
            public int CancelAtWait;
            /// <summary>The signal arrives while the schedule stays saved (a stray signal, not the window's cancel).</summary>
            public bool StraySignal;
            public int Resets;
            /// <summary>The notification's cancel button is pressed during this wait (1-based); 0 never.</summary>
            public int NotificationCancelAtWait;
            public bool NotificationResult;
            /// <summary>The settings cannot be cleared (the saved schedule changed, or the save failed).</summary>
            public bool ClearFails;
            public int Signals, Settles;
            public ScheduleRunner Runner;
            /// <summary>Time the clock moves on at each wait, beyond the wait itself (sleep time).</summary>
            public TimeSpan ExtraPerWait;
            int _waits;

            public Rig(PowerAction action, TimeSpan fromNow) { Store(action, fromNow); }

            public void Store(PowerAction action, TimeSpan fromNow)
            {
                var settings = new Settings();
                StoredSchedule.Store(settings, action, Now + fromNow, Marker);
                Stored = StoredSchedule.Read(settings, () => Marker);
            }

            public RunnerOutcome Run()
            {
                Runner = new ScheduleRunner(
                () => Stored, () => Now,
                wait =>
                {
                    _waits++;
                    Waits.Add(wait);
                    if (NotificationCancelAtWait == _waits)
                    {
                        NotificationResult = Runner.CancelFromNotification(Runner.Pending);
                        if (Signals > 0) return true;
                    }
                    if (CancelAtWait != 0 && _waits >= CancelAtWait)
                    {
                        if (!StraySignal) Stored = null;
                        return true;
                    }
                    Now += wait + ExtraPerWait;
                    AfterWait(_waits);
                    return false;
                },
                () => { Resets++; CancelAtWait = 0; },
                Awake.Add, Shutdown, Suspend, Log.Add,
                expected =>
                {
                    if (ClearFails) return false;
                    Stored = null;
                    return true;
                },
                () => Signals++, () => Settles++);
                return Runner.Run();
            }
        }

        [Fact]
        public void A_due_hibernate_runs_shutdown_exe_once_and_exits()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(5));
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Equal(new[] { "/h /f" }, rig.Shutdown.Calls);
            Assert.Equal(0, rig.Suspend.Calls);
        }

        [Fact]
        public void A_due_sleep_goes_through_the_suspend_runner_only()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(5));
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Equal(1, rig.Suspend.Calls);
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void Waiting_is_cut_into_steps_and_ends_exactly_at_the_target()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromSeconds(75));
            rig.Run();
            Assert.Equal(new[] { ScheduleRunner.WaitStep, ScheduleRunner.WaitStep, TimeSpan.FromSeconds(15) }, rig.Waits);
        }

        [Fact]
        public void A_cancel_during_the_wait_stops_without_running_anything()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(5)) { CancelAtWait = 3 };
            Assert.Equal(RunnerOutcome.Cancelled, rig.Run());
            Assert.Equal(0, rig.Suspend.Calls);
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void The_notifications_cancel_clears_the_schedule_and_the_run_ends_cancelled_without_firing()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(5)) { NotificationCancelAtWait = 2 };
            Assert.Equal(RunnerOutcome.Cancelled, rig.Run());
            Assert.True(rig.NotificationResult);
            Assert.Null(rig.Stored);
            Assert.Equal(1, rig.Signals);
            Assert.Equal(0, rig.Suspend.Calls);
            Assert.Empty(rig.Shutdown.Calls);
            Assert.Contains("cancelled from notification", rig.Log);
            Assert.Equal(1, rig.Settles);
            Assert.Null(rig.Runner.Pending);
        }

        [Fact]
        public void A_cancel_that_cannot_clear_the_settings_signals_nothing_and_the_schedule_still_runs()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(5)) { NotificationCancelAtWait = 2, ClearFails = true };
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.False(rig.NotificationResult);
            Assert.Equal(0, rig.Signals);
            Assert.NotNull(rig.Stored);
            Assert.Equal(new[] { "/h /f" }, rig.Shutdown.Calls);
        }

        [Fact]
        public void The_notification_is_taken_down_before_the_action_fires_and_when_the_run_ends()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(1));
            int settlesAtFire = -1;
            var suspend = new HookSuspend(() => settlesAtFire = rig.Settles);
            var runner = new ScheduleRunner(() => rig.Stored, () => rig.Now, wait => { rig.Now += wait; return false; }, () => { },
                on => { }, rig.Shutdown, suspend, rig.Log.Add, null, null, () => rig.Settles++);
            Assert.Equal(RunnerOutcome.Fired, runner.Run());
            Assert.Equal(1, settlesAtFire);
            Assert.Equal(2, rig.Settles);
        }

        [Fact]
        public void Pending_names_the_schedule_the_run_waits_for_and_follows_a_replacement()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(5));
            var seen = new List<PowerAction?>();
            rig.AfterWait = n =>
            {
                seen.Add(rig.Runner.Pending?.Action);
                if (n == 1) rig.Store(PowerAction.Sleep, TimeSpan.FromMinutes(30));
            };
            rig.Run();
            Assert.Equal(PowerAction.Hibernate, seen[0]);
            Assert.Equal(PowerAction.Sleep, seen[seen.Count - 1]);
        }

        [Fact]
        public void A_signal_while_the_same_schedule_is_still_saved_is_ignored_and_the_schedule_runs()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(5)) { CancelAtWait = 2, StraySignal = true };
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Equal(new[] { "/h /f" }, rig.Shutdown.Calls);
            Assert.Equal(1, rig.Resets);
            Assert.Contains("cancel signal ignored, the schedule is still saved", rig.Log);
        }

        [Fact]
        public void A_signal_after_the_schedule_was_replaced_stops_this_runner()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(5)) { CancelAtWait = 2, StraySignal = true };
            rig.AfterWait = n => { if (n == 1) rig.Store(PowerAction.Sleep, TimeSpan.FromMinutes(30)); };
            Assert.Equal(RunnerOutcome.Cancelled, rig.Run());
            Assert.Empty(rig.Shutdown.Calls);
            Assert.Equal(0, rig.Suspend.Calls);
            // The signal is cleared before every check of the file; the runner ends all the same.
            Assert.Equal(1, rig.Resets);
        }

        [Fact]
        public void A_schedule_cleared_before_the_target_counts_as_cancelled()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            rig.AfterWait = n => { if (n == 1) rig.Stored = null; };
            Assert.Equal(RunnerOutcome.Cancelled, rig.Run());
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void Nothing_stored_exits_at_once()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1)) { Stored = null };
            Assert.Equal(RunnerOutcome.NothingPending, rig.Run());
            Assert.Empty(rig.Waits);
            Assert.Empty(rig.Awake);
        }

        [Fact]
        public void Settings_that_never_read_run_nothing_and_say_why()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(5));
            var start = rig.Now;
            var runner = new ScheduleRunner(() => throw new SettingsUnreadableException(), () => rig.Now,
                wait => false, () => { }, rig.Awake.Add, rig.Shutdown, rig.Suspend, rig.Log.Add,
                pause: wait => rig.Now += wait);
            Assert.Equal(RunnerOutcome.NothingPending, runner.Run());
            Assert.True(rig.Now > start, "gave up without a second try");
            Assert.Contains("settings unreadable, no schedule known, nothing run", rig.Log);
            Assert.Empty(rig.Awake);
            Assert.Equal(0, rig.Suspend.Calls);
        }

        [Fact]
        public void A_notification_cancel_without_a_schedule_or_a_way_to_clear_it_does_nothing()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(5));
            int cleared = 0, signals = 0;
            Func<StoredSchedule, bool> clear = s => { cleared++; return true; };
            Action signal = () => signals++;
            ScheduleRunner With(Func<StoredSchedule, bool> c, Action s) => new ScheduleRunner(() => rig.Stored, () => rig.Now,
                wait => false, () => { }, rig.Awake.Add, rig.Shutdown, rig.Suspend, rig.Log.Add, c, s);
            Assert.False(With(clear, signal).CancelFromNotification(null));
            Assert.False(With(null, signal).CancelFromNotification(rig.Stored));
            Assert.False(With(clear, null).CancelFromNotification(rig.Stored));
            Assert.Equal(0, cleared);
            Assert.Equal(0, signals);
        }

        /// <summary>A runner whose settings read fails from the target on, for the given number of reads (null: always).</summary>
        static RunnerOutcome RunWithLockedSettings(Rig rig, int? failedReads, Func<StoredSchedule> afterLock, out int pauses)
        {
            var due = rig.Stored.Due;
            int failed = 0, paused = 0;
            var runner = new ScheduleRunner(
                () =>
                {
                    if (rig.Now < due) return rig.Stored;
                    if (failedReads == null || failed < failedReads) { failed++; throw new SettingsUnreadableException(); }
                    return afterLock();
                },
                () => rig.Now, wait => { rig.Now += wait; return false; }, () => { },
                rig.Awake.Add, rig.Shutdown, rig.Suspend, rig.Log.Add, null, null, () => rig.Settles++,
                pause: wait => { paused++; rig.Now += wait; });
            var outcome = runner.Run();
            pauses = paused;
            return outcome;
        }

        [Fact]
        public void A_settings_file_locked_at_the_target_is_read_again_and_the_schedule_runs()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            var stored = rig.Stored;
            Assert.Equal(RunnerOutcome.Fired, RunWithLockedSettings(rig, 3, () => stored, out int pauses));
            Assert.True(pauses >= 3);
            Assert.Equal(new[] { "/h /f" }, rig.Shutdown.Calls);
            Assert.Contains(rig.Log, l => l.StartsWith("settings unreadable, "));
        }

        [Fact]
        public void A_settings_file_that_stays_locked_runs_the_schedule_the_runner_holds()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(1));
            Assert.Equal(RunnerOutcome.Fired, RunWithLockedSettings(rig, null, null, out int pauses));
            Assert.Equal(1, rig.Suspend.Calls);
            // Gives up after about the grace time, not at once and not endlessly.
            Assert.InRange(pauses, 5, 15);
            Assert.Contains(rig.Log, l => l.StartsWith("settings unreadable, "));
        }

        [Fact]
        public void A_schedule_cleared_while_the_file_was_locked_still_cancels()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            Assert.Equal(RunnerOutcome.Cancelled, RunWithLockedSettings(rig, 2, () => null, out _));
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void A_schedule_postponed_while_the_file_was_locked_waits_for_the_new_target()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            var later = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(11)).Stored;
            Assert.Equal(RunnerOutcome.Fired, RunWithLockedSettings(rig, 2, () => later, out _));
            Assert.True(rig.Now >= later.Due);
        }

        [Fact]
        public void A_schedule_from_another_boot_is_not_read()
        {
            var settings = new Settings();
            StoredSchedule.Store(settings, PowerAction.Hibernate, TimeSpan.FromHours(11), "boot:41");
            Assert.Null(StoredSchedule.Read(settings, () => Marker));
        }

        [Fact]
        public void An_unverifiable_boot_marker_keeps_the_schedule()
        {
            var settings = new Settings();
            StoredSchedule.Store(settings, PowerAction.Hibernate, TimeSpan.FromHours(11), null);
            Assert.NotNull(StoredSchedule.Read(settings, () => Marker));
            StoredSchedule.Store(settings, PowerAction.Hibernate, TimeSpan.FromHours(11), Marker);
            Assert.NotNull(StoredSchedule.Read(settings, () => null));
        }

        [Theory]
        [InlineData(null, 1000L, Marker)]
        [InlineData("Hibernate", null, Marker)]
        [InlineData("Hibernate", 1000L, null)]
        [InlineData("Hibernate", 1000L, "")]
        [InlineData("Nonsense", 1000L, Marker)]
        [InlineData("99", 1000L, Marker)]
        [InlineData("Hibernate", long.MaxValue, Marker)]
        // The largest whole number of milliseconds a TimeSpan holds still overflows once FromMilliseconds rounds it.
        [InlineData("Hibernate", 922337203685477L, Marker)]
        [InlineData("Hibernate", -5L, Marker)]
        public void An_incomplete_or_unknown_stored_schedule_is_not_read(string action, long? due, string boot)
        {
            var settings = new Settings { PendingAction = action, PendingDue = due, PendingBoot = boot };
            Assert.Null(StoredSchedule.Read(settings, () => Marker));
        }

        [Theory]
        [InlineData(999999L, false)]
        [InlineData(1000000L, false)]
        [InlineData(1000001L, true)]
        // Ten years ahead of an uptime of 1000 s, and one millisecond more.
        [InlineData(315361000000L, true)]
        [InlineData(315361000001L, false)]
        public void A_stored_target_is_ahead_only_within_the_longest_schedule(long dueMs, bool ahead)
        {
            var settings = new Settings { PendingAction = "Hibernate", PendingDue = dueMs, PendingBoot = Marker };
            var read = StoredSchedule.Read(settings, () => Marker);
            Assert.Equal(ahead, read.IsAhead(TimeSpan.FromSeconds(1000)));
        }

        [Fact]
        public void Store_and_read_round_trip_the_action_and_the_due_uptime()
        {
            var settings = new Settings();
            StoredSchedule.Store(settings, PowerAction.Sleep, TimeSpan.FromMilliseconds(123456), Marker);
            var read = StoredSchedule.Read(settings, () => Marker);
            Assert.Equal(PowerAction.Sleep, read.Action);
            Assert.Equal(TimeSpan.FromMilliseconds(123456), read.Due);
        }

        [Theory]
        [InlineData(PowerAction.Shutdown)]
        [InlineData(PowerAction.Restart)]
        public void Windows_timed_actions_are_not_the_runners_to_run(PowerAction action)
        {
            var rig = new Rig(action, TimeSpan.FromMinutes(1));
            Assert.Equal(RunnerOutcome.NothingPending, rig.Run());
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void A_target_beyond_the_timer_limit_is_ignored()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromSeconds(Schedule.MaxSeconds + 60));
            Assert.Equal(RunnerOutcome.NothingPending, rig.Run());
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void The_pc_is_kept_awake_while_waiting_and_released_before_the_action()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(1));
            bool awakeAtFire = true;
            rig.Awake.Clear();
            var runner = new ScheduleRunner(() => rig.Stored, () => rig.Now,
                wait => { rig.Now += wait; return false; }, () => { },
                on => rig.Awake.Add(on), rig.Shutdown, new HookSuspend(() => awakeAtFire = rig.Awake[rig.Awake.Count - 1]), rig.Log.Add);
            Assert.Equal(RunnerOutcome.Fired, runner.Run());
            Assert.Equal(new[] { true, false }, rig.Awake);
            Assert.False(awakeAtFire);
        }

        [Fact]
        public void A_cancelled_wait_releases_the_awake_request()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(5)) { CancelAtWait = 2 };
            rig.Run();
            Assert.Equal(new[] { true, false }, rig.Awake);
        }

        [Fact]
        public void Nothing_to_wait_for_never_asks_for_the_awake_request()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1)) { Stored = null };
            rig.Run();
            Assert.Empty(rig.Awake);
        }

        [Fact]
        public void A_postponed_target_is_waited_for_and_run_once()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            // The window moves the target by an hour while the first minute runs.
            rig.AfterWait = n => { if (n == 1) rig.Store(PowerAction.Hibernate, TimeSpan.FromMinutes(61) - TimeSpan.FromSeconds(30)); };
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Equal(new[] { "/h /f" }, rig.Shutdown.Calls);
            Assert.True(rig.Now >= TimeSpan.FromHours(11));
            // One request for the whole wait, not one per postponement.
            Assert.Equal(new[] { true, false }, rig.Awake);
        }

        [Theory]
        [InlineData(30, 0)]
        [InlineData(1, 1)]
        public void A_target_moved_earlier_without_a_signal_is_not_run_long_after_it(int minutesEarlier, int runs)
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(60));
            var saved = rig.Now;
            rig.AfterWait = n => { if (n == 1) rig.Store(PowerAction.Hibernate, saved + TimeSpan.FromMinutes(60 - minutesEarlier) - rig.Now); };
            Assert.Equal(runs == 1 ? RunnerOutcome.Fired : RunnerOutcome.Missed, rig.Run());
            Assert.Equal(runs, rig.Shutdown.Calls.Count);
        }

        [Fact]
        public void A_changed_action_at_the_target_runs_the_new_one_at_its_target()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            rig.AfterWait = n => { if (n == 1) rig.Store(PowerAction.Sleep, TimeSpan.FromMinutes(2)); };
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Equal(1, rig.Suspend.Calls);
            Assert.Empty(rig.Shutdown.Calls);
        }

        [Fact]
        public void A_target_that_passed_during_sleep_is_skipped()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(10));
            // The PC slept through the target: the first wait returns long after it.
            rig.ExtraPerWait = TimeSpan.FromMinutes(30);
            Assert.Equal(RunnerOutcome.Missed, rig.Run());
            Assert.Empty(rig.Shutdown.Calls);
            Assert.Contains(rig.Log, line => line.Contains("nothing run"));
            Assert.Equal(new[] { true, false }, rig.Awake);
        }

        [Fact]
        public void A_target_just_missed_within_the_grace_still_runs()
        {
            var rig = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(1));
            rig.ExtraPerWait = TimeSpan.FromMinutes(1);
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Equal(1, rig.Suspend.Calls);
        }

        [Fact]
        public void A_failing_action_is_logged_and_the_runner_still_ends()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            rig.Shutdown.Result = a => 1;
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Contains(rig.Log, line => line.Contains("-> 1"));

            var sleep = new Rig(PowerAction.Sleep, TimeSpan.FromMinutes(1));
            sleep.Suspend.Result = "ErrSleepFailed";
            Assert.Equal(RunnerOutcome.Fired, sleep.Run());
            Assert.Contains(sleep.Log, line => line.Contains("sleep failed"));
        }

        [Fact]
        public void An_exception_from_the_action_does_not_escape()
        {
            var rig = new Rig(PowerAction.Hibernate, TimeSpan.FromMinutes(1));
            rig.Shutdown.Result = a => throw new InvalidOperationException("blocked");
            Assert.Equal(RunnerOutcome.Fired, rig.Run());
            Assert.Contains(rig.Log, line => line.Contains("blocked"));
        }

        sealed class HookSuspend : ISuspendRunner
        {
            readonly Action _onRun;
            public HookSuspend(Action onRun) { _onRun = onRun; }
            public string Run() { _onRun(); return null; }
        }
    }
}
