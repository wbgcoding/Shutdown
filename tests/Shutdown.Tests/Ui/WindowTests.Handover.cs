using System;
using System.Threading;
using System.Windows;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    // The card answers a click at once; Windows and the background runner are told while it already shows.
    public partial class WindowTests
    {
        [Fact]
        public void The_card_is_there_before_the_runner_is_started() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            var seen = Visibility.Collapsed;
            _control.OnStart = () => seen = w.PendingCard.Visibility;
            Click(w.StartButton);
            Assert.Equal(1, _control.Starts);
            Assert.Equal(Visibility.Visible, seen);
        });

        [Fact]
        public void The_card_is_there_before_Windows_gets_its_timer() => Sta.Run(() =>
        {
            var w = Make();
            var seen = Visibility.Collapsed;
            _runner.Result = args =>
            {
                seen = w.PendingCard.Visibility;
                return args == Schedule.AbortArgs ? ShutdownRunner.ErrorNoShutdownInProgress : 0;
            };
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, seen);
        });

        /// <summary>Slow calls really leave the window's thread, as in the app; the runner waits at the gate.</summary>
        void WithGate(Action<MainWindow, ManualResetEventSlim> test) => Sta.Run(() =>
        {
            using (var gate = new ManualResetEventSlim())
            {
                WorkLane.Inline = false;
                try
                {
                    var w = Make();
                    w.ActHibernate.IsChecked = true;
                    _control.OnStart = () => gate.Wait(TimeSpan.FromSeconds(10));
                    test(w, gate);
                    gate.Set();
                    w.CloseWithoutAsking();
                }
                finally
                {
                    gate.Set();
                    WorkLane.Inline = true;
                }
            }
        });

        static void PumpUntil(Func<bool> done)
        {
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!done())
            {
                Assert.True(DateTime.UtcNow < end, "never got there");
                FlushDispatcher();
                Thread.Yield();
            }
        }

        [Fact]
        public void A_click_does_not_wait_for_the_runner() => WithGate((w, gate) =>
        {
            Click(w.StartButton);
            Assert.True(w.IsHandingOver);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["StartReschedule"], w.StartText.Text);
            PumpUntil(() => _control.Starts == 1);
            // The runner is not up yet: a tick must neither take the card away nor start a second one.
            w.OnTick();
            Assert.Equal(1, _control.Starts);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            gate.Set();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(nameof(PowerAction.Hibernate), _store.Load().PendingAction);
        });

        [Fact]
        public void A_runner_that_does_not_start_takes_the_card_back_with_an_error() => WithGate((w, gate) =>
        {
            _control.StartWorks = false;
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            gate.Set();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrRunnerStart"], w.MessageText.Text);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_cancel_right_after_the_start_waits_its_turn_and_wins() => WithGate((w, gate) =>
        {
            Click(w.StartButton);
            Click(w.AbortButton);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            gate.Set();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.False(_control.Alive);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Closing_waits_until_the_runner_has_the_schedule() => WithGate((w, gate) =>
        {
            Click(w.StartButton);
            var opener = new Timer(_ => gate.Set(), null, 100, Timeout.Infinite);
            w.CloseWithoutAsking();
            opener.Dispose();
            Assert.True(_control.Alive);
            Assert.Equal(nameof(PowerAction.Hibernate), _store.Load().PendingAction);
        });

        [Fact]
        public void A_start_that_fails_while_the_window_closes_keeps_it_open_with_the_error() => WithGate((w, gate) =>
        {
            ShowOffScreen(w);
            _control.StartWorks = false;
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            Click(w.StartButton);
            var opener = new Timer(_ => gate.Set(), null, 100, Timeout.Infinite);
            w.Close();
            opener.Dispose();
            Assert.False(closed);
            Assert.Equal(Loc.I["ErrRunnerStart"], w.MessageText.Text);
            // The error has been seen: the next close goes through.
            w.Close();
            Assert.True(closed);
        });

        [Fact]
        public void A_start_that_fails_does_not_keep_a_close_that_needs_no_answer() => WithGate((w, gate) =>
        {
            ShowOffScreen(w);
            _control.StartWorks = false;
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            Click(w.StartButton);
            var opener = new Timer(_ => gate.Set(), null, 100, Timeout.Infinite);
            w.CloseWithoutAsking();
            opener.Dispose();
            Assert.True(closed);
        });

        [Fact]
        public void A_start_that_fails_while_closing_from_the_tray_brings_the_window_back() => WithGate((w, gate) =>
        {
            ShowOffScreen(w);
            _control.StartWorks = false;
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            Click(w.StartButton);
            w.CreateTrayIcon = new FakeTray().Create;
            w.WindowState = WindowState.Minimized;
            PumpUntil(() => w.IsInTray);
            var opener = new Timer(_ => gate.Set(), null, 100, Timeout.Infinite);
            w.Close();
            opener.Dispose();
            Assert.False(closed);
            PumpUntil(() => w.IsVisible && !w.IsInTray);
            Assert.Equal(Loc.I["ErrRunnerStart"], w.MessageText.Text);
        });

        [Fact]
        public void A_newer_build_that_gave_up_during_the_wait_leaves_the_window_open() => WithGate((w, gate) =>
        {
            Click(w.StartButton);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            var opener = new Timer(_ => gate.Set(), null, 100, Timeout.Infinite);
            // Still fresh when asked for, stale once the runner has answered.
            Assert.False(w.CloseForNewerBuild(() => gate.IsSet));
            opener.Dispose();
            Assert.False(closed);
            Assert.True(_control.Alive);
        });

        [Fact]
        public void A_changed_target_is_handed_over_before_the_newer_build_is_asked_for() => WithGate((w, gate) =>
        {
            gate.Set();
            w.DurHours.Value = 2;
            w.DurMinutes.Value = 0;
            Click(w.StartButton);
            PumpUntil(() => !w.IsHandingOver);
            gate.Reset();
            // An earlier target starts the runner anew, which waits at the gate.
            w.Adjust(-MainWindow.ExtendShort);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            var opener = new Timer(_ => gate.Set(), null, 100, Timeout.Infinite);
            Assert.False(w.CloseForNewerBuild(() => gate.IsSet));
            opener.Dispose();
            Assert.False(closed);
            Assert.True(_control.Alive);
            Assert.Equal(Due(105), _store.Load().PendingDue);
        });

        [Fact]
        public void The_schedule_keeps_the_inputs_of_the_click() => WithGate((w, gate) =>
        {
            w.DurHours.Value = 2;
            w.DurMinutes.Value = 0;
            Click(w.StartButton);
            w.DurHours.Value = 5;
            gate.Set();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(Due(120), _store.Load().PendingDue);
        });

        [Fact]
        public void Restarting_a_lost_runner_does_not_hold_up_the_window() => WithGate((w, gate) =>
        {
            gate.Set();
            Click(w.StartButton);
            PumpUntil(() => !w.IsHandingOver);
            gate.Reset();
            _control.Alive = false;
            w.OnTick();
            Assert.True(w.IsHandingOver);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            gate.Set();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(2, _control.Starts);
            Assert.True(_control.Alive);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        [Fact]
        public void A_cancel_that_waits_is_not_replaced_by_time_taken_off_before() => WithGate((w, gate) =>
        {
            gate.Set();
            w.DurHours.Value = 2;
            w.DurMinutes.Value = 0;
            Click(w.StartButton);
            PumpUntil(() => !w.IsHandingOver);
            gate.Reset();
            w.Adjust(-MainWindow.ExtendShort);
            // The lost runner is started again, so the cancel has to wait until after the clicks have settled.
            _control.Alive = false;
            w.OnTick();
            Click(w.AbortButton);
            var settled = DateTime.UtcNow + MainWindow.AdjustSettle + TimeSpan.FromMilliseconds(500);
            PumpUntil(() => DateTime.UtcNow > settled);
            gate.Set();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.False(_control.Alive);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Time_added_right_after_the_start_counts_from_the_new_schedule() => WithGate((w, gate) =>
        {
            gate.Set();
            w.DurHours.Value = 1;
            w.DurMinutes.Value = 0;
            Click(w.StartButton);
            Click(w.Extend15Button);
            w.CommitAdjust();
            PumpUntil(() => !w.IsHandingOver);
            Assert.Equal(Due(75), _store.Load().PendingDue);
            Assert.Equal("1:15:00", w.PendingClock.Text);
        });
    }
}
