using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    // The question shown when the window closes while a schedule is pending.
    public partial class WindowTests
    {
        bool _askOnClose;

        MainWindow ScheduledAndShown(out bool[] closed, int hours = -1)
        {
            _askOnClose = true;
            var w = Make();
            ShowOffScreen(w);
            if (hours >= 0) w.DurHours.Value = hours;
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            var flag = new bool[1];
            w.Closed += (s, e) => flag[0] = true;
            closed = flag;
            return w;
        }

        [Fact]
        public void Closing_with_a_schedule_asks_first_and_stays_open() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            _runner.Calls.Clear();
            w.Close();

            Assert.False(closed[0]);
            Assert.True(w.IsCloseConfirmOpen);
            Assert.Equal(Loc.I["ActShutdown"], w.CloseTitle.Text);
            Assert.Equal(w.PendingWhen.Text, w.CloseWhen.Text);
            Assert.Equal(w.StartIcon.Text, w.CloseIcon.Text);
            Assert.Equal(w.PendingClock.Text, w.CloseClock.Text);
            Assert.Equal(Visibility.Collapsed, w.CloseDays.Visibility);
            Assert.False(w.MainContent.IsEnabled);
            Assert.True(w.CloseQuitButton.IsKeyboardFocused);
            Assert.Empty(_runner.Calls);
            // A second close (Alt+F4 again) keeps the one question.
            w.Close();
            Assert.False(closed[0]);
            Assert.True(w.IsCloseConfirmOpen);
        });

        [Fact]
        public void Coming_back_to_the_window_with_the_question_open_keeps_the_selected_action() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _);
            w.ActHibernate.IsChecked = true;
            w.Close();
            Assert.True(w.IsCloseConfirmOpen);

            w.RefreshActionAvailability();

            Assert.True(w.ActHibernate.IsChecked);
        });

        [Theory]
        [InlineData("--restart")]
        [InlineData("--hibernate")]
        public void A_command_with_the_question_open_is_applied_and_takes_the_question_away(string option) => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            Assert.True(w.IsCloseConfirmOpen);

            w.ApplyCommand(CommandLine.Parse(new[] { option }));

            Assert.False(closed[0]);
            Assert.False(w.IsCloseConfirmOpen);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.True((option == "--restart" ? w.ActRestart : w.ActHibernate).IsChecked);
        });

        [Fact]
        public void The_question_has_no_dark_edge_and_dims_the_window_lightly() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _);
            w.Close();
            w.UpdateLayout();

            Assert.Equal(0.6, ((Border)w.CloseConfirm.Children[0]).Opacity);
            // GhostButton and AccentButton keep an invisible 1 px: only a visible brush counts.
            var edges = Descendants(w.CloseConfirm).OfType<Border>()
                .Where(b => b.BorderThickness != new Thickness(0) && b.BorderBrush is System.Windows.Media.SolidColorBrush brush && brush.Color.A != 0)
                .ToList();
            Assert.Empty(edges);
        });

        static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var d in Descendants(child)) yield return d;
            }
        }

        [Fact]
        public void Quit_with_the_timer_on_closes_and_leaves_the_schedule_running() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            _runner.Calls.Clear();
            w.Close();
            Assert.True(w.CloseTimerToggle.IsChecked);
            Assert.Equal(1.0, w.CloseTile.Opacity);
            Click(w.CloseQuitButton);

            Assert.True(closed[0]);
            Assert.Empty(_runner.Calls);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
            Assert.True(_store.Load().ConfirmClose);
        });

        [Fact]
        public void Quit_with_the_timer_off_stops_it_and_closes() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            _runner.Calls.Clear();
            w.Close();
            // The window goes before the cancel starts, so it never sits there frozen while shutdown.exe runs.
            int callsWhenHidden = -1;
            w.IsVisibleChanged += (s, e) => { if (!w.IsVisible && callsWhenHidden < 0) callsWhenHidden = _runner.Calls.Count; };
            w.CloseTimerToggle.IsChecked = false;
            Assert.Equal(0.5, w.CloseTile.Opacity);
            Click(w.CloseQuitButton);

            Assert.True(closed[0]);
            Assert.Equal(0, callsWhenHidden);
            Assert.Equal(new[] { "/a", "/a" }, _runner.Calls);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Quit_with_the_timer_off_that_fails_keeps_the_window_with_the_error() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            _runner.Result = a => a == "/a" ? Core.ShutdownRunner.ErrorAccessDenied : 0;
            _runner.ApiResult = () => Core.ShutdownRunner.ErrorAccessDenied;
            w.CloseTimerToggle.IsChecked = false;
            Click(w.CloseQuitButton);

            Assert.False(closed[0]);
            Assert.True(w.IsVisible, "the window must come back with the error");
            Assert.False(w.IsCloseConfirmOpen);
            Assert.True(w.MainContent.IsEnabled);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
            _runner.Result = null;
            _runner.ApiResult = null;
        });

        [Fact]
        public void Go_back_hides_the_question_and_keeps_everything() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            _runner.Calls.Clear();
            w.Close();
            // Esc is the cancel button, Enter the default one.
            Assert.True(w.CloseBackButton.IsCancel);
            Assert.True(w.CloseQuitButton.IsDefault);
            // Even with the timer switched off, going back cancels nothing.
            w.CloseTimerToggle.IsChecked = false;
            Click(w.CloseBackButton);

            Assert.False(closed[0]);
            Assert.False(w.IsCloseConfirmOpen);
            Assert.True(w.MainContent.IsEnabled);
            Assert.Empty(_runner.Calls);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        [Fact]
        public void Dont_ask_again_is_saved_and_the_next_close_does_not_ask() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            w.CloseDontAsk.IsChecked = true;
            Click(w.CloseQuitButton);
            Assert.True(closed[0]);
            Assert.False(_store.Load().ConfirmClose);

            var next = Make(_store.Load());
            ShowOffScreen(next);
            bool nextClosed = false;
            next.Closed += (s, e) => nextClosed = true;
            next.Close();
            Assert.True(nextClosed);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
        });

        [Fact]
        public void The_countdown_in_the_question_keeps_running() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _);
            w.Close();
            string before = w.CloseClock.Text;
            _now = _now.AddMinutes(5);
            w.OnTick();

            Assert.NotEqual(before, w.CloseClock.Text);
            Assert.Equal(w.PendingClock.Text, w.CloseClock.Text);
            Assert.Equal(AutomationProperties.GetName(w.PendingClock), AutomationProperties.GetName(w.CloseClockBox));
            Assert.Equal(w.PendingClock.Foreground, w.CloseClock.Foreground);
        });

        [Fact]
        public void Days_sit_above_the_time_so_the_row_stays_two_lines_high() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _, hours: 50);
            // German: the longest day word and date line.
            Loc.I.Apply("de");
            try
            {
                w.OnTick();
                w.Close();
                w.UpdateLayout();

                Assert.Equal(Visibility.Visible, w.CloseDays.Visibility);
                Assert.Equal("2 Tage", w.CloseDays.Text);
                Assert.Matches(@"^\d\d:\d\d:\d\d$", w.CloseClock.Text);
                Assert.Equal(w.PendingClock.Text, w.CloseDays.Text + " " + w.CloseClock.Text);
                Assert.Equal(w.PendingClock.Foreground, w.CloseDays.Foreground);
                // Both lines together are no taller than the title and date beside them.
                var text = (FrameworkElement)w.CloseTitle.Parent;
                Assert.True(OnOneLine(w.CloseTitle), $"\"{w.CloseTitle.Text}\" wraps beside the countdown.");
                Assert.True(OnOneLine(w.CloseWhen), $"\"{w.CloseWhen.Text}\" wraps beside the countdown.");
                Assert.True(w.CloseClockBox.ActualHeight <= text.ActualHeight + 1,
                    $"{w.CloseClockBox.ActualHeight:F1} > {text.ActualHeight:F1}");
                double underDays = w.CloseClock.FontSize;

                // Under a day the time stands alone and gets bigger.
                _now = _now.AddHours(27);
                w.OnTick();
                w.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, w.CloseDays.Visibility);
                Assert.Equal(w.PendingClock.Text, w.CloseClock.Text);
                Assert.True(w.CloseClock.FontSize > underDays, $"{w.CloseClock.FontSize} <= {underDays}");
                Assert.True(w.CloseClockBox.ActualHeight <= text.ActualHeight + 1,
                    $"{w.CloseClockBox.ActualHeight:F1} > {text.ActualHeight:F1}");
            }
            finally { Loc.I.Apply("en"); }
        });

        /// <summary>True when the text block is laid out on a single line (its wrapped height equals one line).</summary>
        static bool OnOneLine(TextBlock block)
        {
            double laidOut = block.ActualHeight;
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return laidOut <= block.DesiredSize.Height + 0.5;
        }

        [Fact]
        public void The_countdown_column_never_shrinks_while_the_question_is_open() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _);
            w.Close();
            w.UpdateLayout();
            double wide = w.CloseClock.ActualWidth;
            // 1:00:00 to 0:59:59 drops a digit; the text beside it must not get the room back.
            _now = _now.AddSeconds(1);
            w.OnTick();
            w.UpdateLayout();
            Assert.True(w.CloseClock.ActualWidth >= wide, $"{w.CloseClock.ActualWidth:F1} < {wide:F1}");
            // Nor does it grow tick by tick: same text width, same column.
            for (int i = 0; i < 10; i++)
            {
                _now = _now.AddSeconds(1);
                w.OnTick();
            }
            w.UpdateLayout();
            Assert.Equal(wide, w.CloseClock.ActualWidth, 1);
            Assert.True(w.CloseTitle.ActualWidth > w.CloseClock.ActualWidth, "the title column was squeezed");
        });

        [Fact]
        public void Dont_ask_again_with_the_timer_off_makes_every_later_close_cancel() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            w.CloseDontAsk.IsChecked = true;
            w.CloseTimerToggle.IsChecked = false;
            Click(w.CloseQuitButton);
            Assert.True(closed[0]);
            Assert.False(_store.Load().ConfirmClose);
            Assert.True(_store.Load().CloseCancelsPlan);

            var next = Make(_store.Load());
            ShowOffScreen(next);
            Click(next.StartButton);
            bool nextClosed = false;
            next.Closed += (s, e) => nextClosed = true;
            _runner.Calls.Clear();
            next.Close();
            // The cancel runs one dispatcher turn later, with the window hidden first.
            Assert.Empty(_runner.Calls);
            FlushDispatcher();

            Assert.True(nextClosed);
            Assert.False(next.IsCloseConfirmOpen);
            Assert.Equal(new[] { "/a", "/a" }, _runner.Calls);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_remembered_cancel_runs_once_for_a_double_close() => Sta.Run(() =>
        {
            var w = Make(new Settings { ConfirmClose = false, CloseCancelsPlan = true });
            ShowOffScreen(w);
            Click(w.StartButton);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            _runner.Calls.Clear();
            w.Close();
            w.Close();
            FlushDispatcher();

            Assert.True(closed);
            Assert.Equal(new[] { "/a", "/a" }, _runner.Calls);
        });

        [Fact]
        public void A_close_without_asking_before_the_remembered_cancel_keeps_the_schedule() => Sta.Run(() =>
        {
            var w = Make(new Settings { ConfirmClose = false, CloseCancelsPlan = true });
            ShowOffScreen(w);
            Click(w.StartButton);
            _runner.Calls.Clear();
            w.Close();
            // A newer build takes over before the queued cancel runs.
            w.CloseWithoutAsking();
            FlushDispatcher();

            Assert.Empty(_runner.Calls);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
        });

        [Fact]
        public void A_remembered_cancel_that_fails_keeps_the_window_with_the_error() => Sta.Run(() =>
        {
            var w = Make(new Settings { ConfirmClose = false, CloseCancelsPlan = true });
            ShowOffScreen(w);
            Click(w.StartButton);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            _runner.Result = a => a == "/a" ? Core.ShutdownRunner.ErrorAccessDenied : 0;
            _runner.ApiResult = () => Core.ShutdownRunner.ErrorAccessDenied;
            w.Close();
            FlushDispatcher();

            Assert.False(closed);
            Assert.True(w.IsVisible, "the window must come back with the error");
            Assert.False(w.IsCloseConfirmOpen);
            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
            _runner.Result = null;
            _runner.ApiResult = null;
        });

        [Fact]
        public void Dont_ask_again_with_the_timer_on_leaves_later_schedules_running() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            w.CloseDontAsk.IsChecked = true;
            Click(w.CloseQuitButton);
            Assert.False(_store.Load().CloseCancelsPlan);
        });

        [Fact]
        public void The_timer_switch_is_on_again_whenever_the_question_reopens() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _);
            w.Close();
            w.CloseTimerToggle.IsChecked = false;
            Click(w.CloseBackButton);
            w.Close();

            Assert.True(w.IsCloseConfirmOpen);
            Assert.True(w.CloseTimerToggle.IsChecked);
            Assert.Equal(1.0, w.CloseTile.Opacity);
        });

        [Fact]
        public void The_timer_switch_has_a_name_and_an_id_and_the_knob_rests_at_its_end() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out _);
            w.Close();
            w.UpdateLayout();

            Assert.Equal("CloseTimerToggle", AutomationProperties.GetAutomationId(w.CloseTimerToggle));
            Assert.Equal(Loc.I["CloseTimerActive"], AutomationProperties.GetName(w.CloseTimerToggle));
            var knob = (FrameworkElement)w.CloseTimerToggle.Template.FindName("Knob", w.CloseTimerToggle);
            double onLeft = knob.TranslatePoint(new Point(), w.CloseTimerToggle).X;
            w.CloseTimerToggle.IsChecked = false;
            w.UpdateLayout();
            double offLeft = knob.TranslatePoint(new Point(), w.CloseTimerToggle).X;
            Assert.Equal(Ui.ToggleSwitch.Travel, onLeft - offLeft, 1);
        });

        [Fact]
        public void The_knob_slides_when_motion_is_on_and_jumps_when_it_is_off() => Sta.Run(() =>
        {
            bool animations = Ui.Motion.Animations;
            var allows = Ui.Motion.SystemAllows;
            try
            {
                var w = ScheduledAndShown(out _);
                w.Close();
                FlushDispatcher();
                w.UpdateLayout();
                var knob = (FrameworkElement)w.CloseTimerToggle.Template.FindName("Knob", w.CloseTimerToggle);

                Ui.Motion.Animations = true;
                Ui.Motion.SystemAllows = () => true;
                w.CloseTimerToggle.IsChecked = false;
                var shift = Assert.IsType<System.Windows.Media.TransformGroup>(knob.RenderTransform).Children[1];
                Assert.True(shift.HasAnimatedProperties, "the knob should slide");

                Ui.Motion.SystemAllows = () => false;
                w.CloseTimerToggle.IsChecked = true;
                Assert.False(shift.HasAnimatedProperties);
                Assert.Equal(0, ((System.Windows.Media.TranslateTransform)shift).X);
            }
            finally
            {
                Ui.Motion.Animations = animations;
                Ui.Motion.SystemAllows = allows;
            }
        });

        [Fact]
        public void Dont_ask_again_counts_only_with_a_close() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            w.CloseDontAsk.IsChecked = true;
            Click(w.CloseBackButton);
            w.Close();

            Assert.True(w.IsCloseConfirmOpen);
            Assert.False(w.CloseDontAsk.IsChecked == true);
            Assert.True(_store.Load().ConfirmClose);
        });

        [Fact]
        public void Without_a_schedule_the_window_closes_at_once() => Sta.Run(() =>
        {
            _askOnClose = true;
            var w = Make();
            ShowOffScreen(w);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            w.Close();
            Assert.True(closed);
        });

        [Fact]
        public void A_newer_build_closes_without_asking() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            Assert.True(w.CloseForNewerBuild());
            Assert.True(closed[0]);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
        });

        [Fact]
        public void Windows_ending_the_session_closes_without_asking() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            typeof(MainWindow).GetMethod("OnSessionEnding", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(w, new object[] { null, null });
            w.Close();

            Assert.True(closed[0]);
            Assert.False(w.IsCloseConfirmOpen);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
        });

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [Fact]
        public void A_stopped_sign_out_keeps_the_window_and_its_question() => Sta.Run(() =>
        {
            const uint query = 0x0011, end = 0x0016;
            var w = ScheduledAndShown(out var closed);
            int reachedWpf = 0;
            using (var source = new System.Windows.Interop.HwndSource(0, 0, 0, 0, 0, "", IntPtr.Zero))
            {
                source.AddHook((IntPtr h, int msg, IntPtr a, IntPtr b, ref bool handled) =>
                {
                    if (msg == query) reachedWpf++;
                    return IntPtr.Zero;
                });
                Assert.True(Shutdown.Ui.SessionEnd.Watch(source.Handle, w.EndSession));

                Assert.Equal(new IntPtr(1), SendMessage(source.Handle, query, IntPtr.Zero, IntPtr.Zero));
                SendMessage(source.Handle, end, IntPtr.Zero, IntPtr.Zero);
                Assert.Equal(0, reachedWpf);
                Assert.False(closed[0]);
                w.Close();
                Assert.False(closed[0]);
                Assert.True(w.IsCloseConfirmOpen);

                // Now the session really ends, with the question still open; a repeated message does no harm.
                SendMessage(source.Handle, query, IntPtr.Zero, IntPtr.Zero);
                SendMessage(source.Handle, end, new IntPtr(1), IntPtr.Zero);
                Assert.True(closed[0]);
                SendMessage(source.Handle, end, new IntPtr(1), IntPtr.Zero);
                Assert.Equal("Shutdown", _store.Load().PendingAction);
            }
        });

        [Fact]
        public void A_schedule_that_ends_while_asking_takes_the_question_with_it() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            w.Close();
            Click(w.AbortButton);

            Assert.False(w.IsCloseConfirmOpen);
            Assert.True(w.MainContent.IsEnabled);
            Assert.False(closed[0]);
        });

        [Fact]
        public void The_tray_menu_turns_the_question_off_and_on_again() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            var tray = new FakeTray();
            w.CreateTrayIcon = tray.Create;
            w.WindowState = WindowState.Minimized;
            MenuItem Ask(ContextMenu menu) =>
                menu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i) == "TrayAskOnClose");

            var first = tray.CreateMenu();
            Assert.True(Ask(first).IsCheckable);
            Assert.True(Ask(first).IsChecked);
            ClickTrayItem(first, "TrayAskOnClose");
            Assert.False(_store.Load().ConfirmClose);
            Assert.False(Ask(tray.CreateMenu()).IsChecked);

            ClickTrayItem(tray.CreateMenu(), "TrayAskOnClose");
            Assert.True(_store.Load().ConfirmClose);
            Assert.True(Ask(tray.CreateMenu()).IsChecked);
            // Exit from the tray: the window comes back with the question once the close is cancelled.
            ClickTrayItem(tray.CreateMenu(), "TrayExit");
            FlushDispatcher();
            Assert.False(closed[0]);
            Assert.True(w.IsVisible);
            Assert.False(w.IsInTray);
            Assert.True(w.IsCloseConfirmOpen);
        });

        [Fact]
        public void Exit_from_the_tray_closes_when_the_schedule_ended_before_the_question() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            var tray = new FakeTray();
            w.CreateTrayIcon = tray.Create;
            w.WindowState = WindowState.Minimized;
            Assert.True(w.IsInTray);

            ClickTrayItem(tray.CreateMenu(), "TrayExit");
            // The cancel from the tray menu lands before the question would show.
            ClickTrayItem(tray.CreateMenu(), "TrayAbort");
            FlushDispatcher();
            Assert.True(closed[0]);
        });

        [Fact]
        public void Exit_from_the_tray_brings_back_a_question_left_open() => Sta.Run(() =>
        {
            var w = ScheduledAndShown(out var closed);
            var tray = new FakeTray();
            w.CreateTrayIcon = tray.Create;
            w.Close();
            Assert.True(w.IsCloseConfirmOpen);
            w.WindowState = WindowState.Minimized;
            Assert.True(w.IsInTray);

            ClickTrayItem(tray.CreateMenu(), "TrayExit");
            FlushDispatcher();
            Assert.False(closed[0]);
            Assert.True(w.IsVisible);
            Assert.False(w.IsInTray);
            Assert.True(w.IsCloseConfirmOpen);
            Assert.True(w.CloseQuitButton.IsKeyboardFocused);
        });
    }
}
