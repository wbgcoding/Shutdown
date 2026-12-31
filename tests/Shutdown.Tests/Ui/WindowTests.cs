using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public partial class WindowTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownTests-" + Guid.NewGuid().ToString("N"));
        DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        readonly FakeRunner _runner = new FakeRunner();
        readonly FakeRunnerControl _control = new FakeRunnerControl();
        SettingsStore _store;
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 7, 0, 0, DateTimeKind.Local).ToUniversalTime();
        const string Marker = "boot:42";
        string _marker = Marker;
        // How far the wall clock was set forward after boot; uptime does not follow it.
        TimeSpan _clockSet;

        TimeSpan UptimeNow => _now.ToUniversalTime() - Boot - _clockSet;
        long Due(double minutesFromNow) => (long)(UptimeNow + TimeSpan.FromMinutes(minutesFromNow)).TotalMilliseconds;

        public WindowTests() { Directory.CreateDirectory(_dir); }
        readonly List<MainWindow> _windows = new List<MainWindow>();

        public void Dispose()
        {
            // Windows left open keep their process-wide event subscriptions and stall the test host at exit.
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.CloseWithoutAsking();
                TestEnvironment.RestoreWindowSeams();
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

        MainWindow Make(Settings s = null)
        {
            // Fixed language: "system" would follow the machine running the tests.
            s = s ?? new Settings();
            // Only the close question's own tests ask: elsewhere a close with a schedule must really close.
            if (!_askOnClose) s.ConfirmClose = false;
            Loc.I.Apply("en");
            MainWindow.Uptime = () => UptimeNow;
            MainWindow.BootMarker = () => _marker;
            _store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(_store, s, _runner, _control, () => _now);
            _windows.Add(w);
            return w;
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        static void ShowOffScreen(Window w) => OffScreen.Show(w);

        /// <summary>
        /// Records what the code under test sets <see cref="Window.ShowInTaskbar"/> to. The shown window starts without
        /// a taskbar button, so "still in the taskbar" means: never switched off without being switched on again.
        /// </summary>
        static Func<bool> TaskbarKept(Window w)
        {
            var changes = new List<bool>();
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(Window.ShowInTaskbarProperty, typeof(Window))
                .AddValueChanged(w, (s, e) => changes.Add(w.ShowInTaskbar));
            return () => changes.Count == 0 || changes[changes.Count - 1];
        }

        internal sealed class FakeTray : ITrayIcon
        {
            public Action Restore { get; private set; }
            public Func<ContextMenu> CreateMenu { get; private set; }
            public string Tooltip { get; private set; }
            public bool Visible { get; private set; }
            public bool Disposed { get; private set; }

            public ITrayIcon Create(Action restore, Func<ContextMenu> createMenu)
            {
                Restore = restore;
                CreateMenu = createMenu;
                return this;
            }

            public void Show(string text)
            {
                Tooltip = text;
                Visible = true;
            }

            public void Hide() => Visible = false;

            public void Dispose()
            {
                Hide();
                Disposed = true;
            }
        }

        static void ClickTrayItem(ContextMenu menu, string id)
        {
            foreach (var entry in menu.Items)
            {
                if (entry is MenuItem item && AutomationProperties.GetAutomationId(item) == id)
                {
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                    return;
                }
            }
            Assert.Fail("Missing tray menu item: " + id);
        }

        static void FlushDispatcher() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

        [Theory]
        [InlineData("45", 2700)]
        [InlineData("65", 3900)]
        public void Enter_in_minutes_commits_and_schedules(string minutes, int seconds) => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 0, Minutes = 5 });
            var box = w.DurMinutes.Box;

            // Give the access key a presentation source without showing the window.
            using (var source = new HwndSource(new HwndSourceParameters()))
            {
                box.Text = minutes;

                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                };
                box.RaiseEvent(enter);
                Assert.False(enter.Handled);

                var button = w.StartButton;
                var parent = (Panel)button.Parent;
                int index = parent.Children.IndexOf(button);
                parent.Children.RemoveAt(index);
                try
                {
                    source.RootVisual = button;
                    Assert.True(AccessKeyManager.IsKeyRegistered(source, "\r"));
                    AccessKeyManager.ProcessKey(source, "\r", false);
                }
                finally
                {
                    source.RootVisual = null;
                    parent.Children.Insert(index, button);
                }
            }

            Assert.Equal(new[] { "/a", $"/s /f /t {seconds} /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Fact]
        public void Forced_shutdown_replaces_pending_and_hands_the_timer_to_windows() => Sta.Run(() =>
        {
            var w = Make();
            Assert.True(w.StartButton.IsEnabled);
            // Countdown mode shows the end time.
            Assert.Equal("Today at " + Loc.I.TimeText(_now.AddHours(1)), w.ResultText.Text);
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3600 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("Shutdown scheduled", w.PendingTitle.Text);
            Assert.Equal("1:00:00", w.PendingClock.Text);
            var saved = _store.Load();
            Assert.Equal("Shutdown", saved.PendingAction);
        });

        [Fact]
        public void Postponing_shutdown_replaces_the_windows_timer_and_updates_the_card() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(1d, w.TaskbarItemInfo.ProgressValue);
            _now = _now.AddMinutes(5);
            w.OnTick();
            Assert.Equal(25d / 30, w.TaskbarItemInfo.ProgressValue, 8);
            Click(w.Extend15Button);
            w.CommitAdjust();

            Assert.Equal(new[] { "/a", "/s /f /t 2400 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("0:40:00", w.PendingClock.Text);
            Assert.Equal(40d / 45, w.TaskbarItemInfo.ProgressValue, 8);
            var target = _now.AddMinutes(40);
            Assert.Equal("Today at " + Loc.I.TimeText(target), w.PendingWhen.Text);
            Assert.Equal("Shutdown", s.PendingAction);
            Assert.Equal(Due(40), s.PendingDue);
        });

        [Fact]
        public void Shift_turns_a_postpone_into_a_shorten() => Sta.Run(() =>
        {
            var w = Make(new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker });
            MainWindow.HeldKeys = () => System.Windows.Input.ModifierKeys.Shift;
            try { Click(w.Extend15Button); }
            finally { MainWindow.HeldKeys = () => System.Windows.Input.ModifierKeys.None; }
            Assert.Equal("0:15:00", w.PendingClock.Text);
        });

        [Fact]
        public void Postponing_past_the_windows_limit_keeps_the_old_timer() => Sta.Run(() =>
        {
            var due = Due((Schedule.MaxSeconds - 899) / 60d);
            var s = new Settings { PendingAction = "Shutdown", PendingDue = due, PendingBoot = Marker };
            var w = Make(s);
            var oldTime = w.PendingWhen.Text;
            Click(w.Extend15Button);
            w.CommitAdjust();

            Assert.Empty(_runner.Calls);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(oldTime, w.PendingWhen.Text);
            Assert.Equal(due, s.PendingDue);
            Assert.Equal(Loc.I["ErrTooLong"], w.MessageText.Text);
        });

        [Fact]
        public void Failed_abort_during_postpone_keeps_the_old_timer() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            _runner.Result = a => ShutdownRunner.ErrorAccessDenied;
            Click(w.Extend15Button);
            w.CommitAdjust();

            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            Assert.Equal(Due(30), s.PendingDue);
            Assert.Equal(Loc.I["ErrAccessDenied"], w.MessageText.Text);
        });

        [Fact]
        public void A_clock_set_before_a_failed_postpone_still_counts_for_the_shown_time() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            string before = w.PendingWhen.Text;
            _runner.Result = _ => ShutdownRunner.ErrorAccessDenied;
            Click(w.Extend15Button);
            _now = _now.AddMinutes(-45);
            _clockSet = TimeSpan.FromMinutes(-45);
            w.OnTimeChanged(null, EventArgs.Empty);
            FlushDispatcher();
            w.CommitAdjust();

            Assert.Equal("0:30:00", w.PendingClock.Text);
            var target = _now.AddMinutes(30);
            Assert.Equal(Loc.I.F("SummaryAt", Loc.I.RelativeDateText(target, _now), Loc.I.TimeText(target)), w.PendingWhen.Text);
            Assert.NotEqual(before, w.PendingWhen.Text);
        });

        [Fact]
        public void A_new_start_whose_abort_fails_shows_the_unchanged_target_again() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            // A +15 not handed over yet, then Start: the old timer cannot be taken back, so it still runs as it was.
            Click(w.Extend15Button);
            Assert.Equal("0:45:00", w.PendingClock.Text);
            _runner.Result = a => ShutdownRunner.ErrorAccessDenied;
            Click(w.StartButton);

            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            Assert.Equal(Due(30), s.PendingDue);
        });

        [Fact]
        public void Postponing_hibernate_that_cannot_be_saved_keeps_the_old_target_in_the_settings() => Sta.Run(() =>
        {
            var s = new Settings();
            var w = Make(s);
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            long before = s.PendingDue.Value;
            Click(w.Extend15Button);
            var held = new FileStream(_store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
            try { w.CommitAdjust(); }
            finally { held.Dispose(); }

            // The runner was never told about the later target, so the next save must not write it either.
            Assert.Equal(before, s.PendingDue);
            Assert.Equal("1:00:00", w.PendingClock.Text);
            Assert.Equal(Loc.I["ErrPostponeNotSaved"], w.MessageText.Text);
        });

        [Fact]
        public void Command_abort_with_nothing_scheduled_and_an_unsaveable_file_says_nothing_was_scheduled() => Sta.Run(() =>
        {
            var w = Make();
            // A settings file of a newer version is never overwritten.
            File.WriteAllText(_store.FilePath, "{\"Version\":99}");
            _store.Load();
            w.ApplyCommand(CommandLine.Parse(new[] { "--abort" }));

            Assert.Equal(Loc.I["NothingScheduled"], w.MessageText.Text);
        });

        [Fact]
        public void Time_left_turns_yellow_then_red_near_the_end() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            Assert.Equal("Text", w.PendingClock.Tag);
            _now = _now.AddMinutes(55);
            w.OnTick();
            Assert.Equal("Warn", w.PendingClock.Tag);
            Assert.Same(w.FindResource("Warn"), w.PendingClock.Foreground);
            _now = _now.AddMinutes(4);
            w.OnTick();
            Assert.Equal("Urgent", w.PendingClock.Tag);
            Assert.Same(w.FindResource("Urgent"), w.PendingClock.Foreground);
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Last_minute_warns_once_and_postponing_rearms_it(bool appTimed) => Sta.Run(() =>
        {
            var previousFlash = MainWindow.Flash;
            var previousShow = MainWindow.ShowNoActivate;
            var flashes = new List<Window>();
            var restores = new List<Window>();
            MainWindow.Flash = flashes.Add;
            MainWindow.ShowNoActivate = window =>
            {
                restores.Add(window);
                window.WindowState = WindowState.Normal;
            };

            try
            {
                var w = Make(new Settings { Hours = 0, Minutes = 2 });
                w.ActHibernate.IsChecked = appTimed;
                Click(w.StartButton);
                var due = _now.AddMinutes(2);
                w.WindowState = WindowState.Minimized;
                Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(w.PendingClock));

                _now = due.AddSeconds(-61);
                w.OnTick();
                Assert.Empty(flashes);
                Assert.Empty(restores);
                Assert.False(w.Topmost);

                _now = due.AddSeconds(-59);
                w.OnTick();
                Assert.Same(w, Assert.Single(flashes));
                Assert.Same(w, Assert.Single(restores));
                Assert.True(w.Topmost);
                Assert.Equal("Less than a minute left.", AutomationProperties.GetName(w.PendingClock));

                _now = due.AddSeconds(-58);
                w.OnTick();
                Assert.Single(flashes);
                Assert.Single(restores);
                Assert.True(w.Topmost);
                Assert.Equal(Loc.I.F("PendingRemaining", w.PendingClock.Text), AutomationProperties.GetName(w.PendingClock));

                Click(w.Extend15Button);
                Assert.False(w.Topmost);

                _now = due.AddMinutes(14);
                w.OnTick();
                Assert.Equal(new Window[] { w, w }, flashes);
                Assert.Single(restores);
                Assert.True(w.Topmost);

                Click(w.AbortButton);
                Assert.False(w.Topmost);
                Assert.False(w.IsVisible);
            }
            finally
            {
                MainWindow.Flash = previousFlash;
                MainWindow.ShowNoActivate = previousShow;
            }
        });

        [Fact]
        public void Windows_timed_card_past_its_target_stops_staying_on_top() => Sta.Run(() =>
        {
            var previousFlash = MainWindow.Flash;
            MainWindow.Flash = _ => { };
            try
            {
                var w = Make(new Settings { Hours = 0, Minutes = 2 });
                Click(w.StartButton);
                var due = _now.AddMinutes(2);

                _now = due.AddSeconds(-30);
                w.OnTick();
                Assert.True(w.Topmost);

                // Windows' timer was cancelled elsewhere: the card stays, the window must not cover everything.
                _now = due.AddSeconds(5);
                w.OnTick();
                Assert.False(w.Topmost);
                Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            }
            finally { MainWindow.Flash = previousFlash; }
        });

        [Fact]
        public void Long_command_line_countdown_survives_the_next_start() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 1500, Minutes = 0 });
            Assert.Equal(1500, w.DurHours.Value);
            Assert.NotEqual(Visibility.Visible, w.MessageCard.Visibility);
        });

        [Fact]
        public void Pending_countdown_updates_the_window_title_and_taskbar_until_aborted() => Sta.Run(() =>
        {
            var w = Make();
            var start = _now;
            Click(w.StartButton);

            _now = start.AddMinutes(50);
            w.OnTick();
            Assert.Equal("Shut down: 0:10:00", w.TrayText);
            Assert.Equal("Shutdown", w.Title);
            Assert.Equal(TaskbarItemProgressState.Normal, w.TaskbarItemInfo.ProgressState);
            Assert.Equal(10d / 60, w.TaskbarItemInfo.ProgressValue, 8);

            _now = start.AddMinutes(56);
            w.OnTick();
            Assert.Equal("Shut down: 0:04:00", w.TrayText);
            Assert.Equal(TaskbarItemProgressState.Paused, w.TaskbarItemInfo.ProgressState);
            Assert.Equal(4d / 60, w.TaskbarItemInfo.ProgressValue, 8);

            _now = start.AddSeconds(3570);
            w.OnTick();
            Assert.Equal("Shut down: 0:00:30", w.TrayText);
            Assert.Equal(TaskbarItemProgressState.Error, w.TaskbarItemInfo.ProgressState);
            Assert.Equal(30d / 3600, w.TaskbarItemInfo.ProgressValue, 8);

            Click(w.AbortButton);
            Assert.Equal("Shutdown", w.TrayText);
            Assert.Equal(TaskbarItemProgressState.None, w.TaskbarItemInfo.ProgressState);
            Assert.Equal(0d, w.TaskbarItemInfo.ProgressValue);
        });

        [Fact]
        public void Restored_restart_title_follows_the_active_language() => Sta.Run(() =>
        {
            var w = Make(new Settings { PendingAction = "Restart", PendingDue = Due(10), PendingBoot = Marker });
            Assert.Equal("Restart: 0:10:00", w.TrayText);
            try
            {
                Loc.I.Apply("de");
                Assert.Equal("Neustart: 0:10:00", w.TrayText);
            }
            finally { Loc.I.Apply("en"); }
        });

        [Theory]
        [InlineData(400, "Text")]
        [InlineData(301, "Text")]
        [InlineData(300, "Warn")]
        [InlineData(61, "Warn")]
        [InlineData(60, "Urgent")]
        [InlineData(0, "Urgent")]
        public void Clock_colour_thresholds(int seconds, string key) =>
            Assert.Equal(key, MainWindow.ClockBrushKey(TimeSpan.FromSeconds(seconds)));

        [Fact]
        public void Start_counts_the_time_the_abort_call_took() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            _runner.Result = a => { if (a == "/a") _now = _now.AddSeconds(10); return 0; };
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3590 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Fact]
        public void Replacing_a_schedule_with_a_time_that_became_too_soon_says_the_old_one_is_gone() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            _runner.Result = a => { if (a == "/a") _now = _now.AddSeconds(15); return 0; };
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            // 31 s ahead is still offered; the slow abort call pushes it under the 20 s floor.
            _now = new DateTime(2026, 10, 16, 12, 1, 29, DateTimeKind.Local);
            w.AtHour.Value = 12;
            w.AtMinute.Value = 2;
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3585 /c \"Scheduled with the Shutdown app.\"", "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["MsgOldCancelled"], w.MessageText.Text);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Pending_from_an_earlier_run_is_restored() => Sta.Run(() =>
        {
            var w = Make(new Settings { PendingAction = "Restart", PendingDue = Due(30), PendingBoot = Marker });
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("Restart scheduled", w.PendingTitle.Text);
            Assert.Equal("0:30:00", w.PendingClock.Text);
        });

        [Fact]
        public void Pending_survives_setting_the_clock() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Restart", PendingDue = Due(30), PendingBoot = Marker };
            // The clock jumps two hours ahead after scheduling; Windows' timer still has 30 minutes left.
            _now = _now.AddHours(2);
            _clockSet = TimeSpan.FromHours(2);
            var w = Make(s);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("0:30:00", w.PendingClock.Text);
        });

        [Fact]
        public void Setting_the_clock_while_open_keeps_the_time_left() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            _now = _now.AddMinutes(-45);
            _clockSet = TimeSpan.FromMinutes(-45);
            w.OnTimeChanged(null, EventArgs.Empty);
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            Assert.Equal("1:00:00", w.PendingClock.Text);
        });

        [Fact]
        public void Pending_after_a_fast_startup_is_dropped() => Sta.Run(() =>
        {
            // Fast Startup keeps the uptime counting, but Windows logs a new boot.
            _marker = "boot:43";
            var w = Make(new Settings { PendingAction = "Restart", PendingDue = Due(30), PendingBoot = Marker });
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Fact]
        public void Pending_is_kept_when_the_boot_cannot_be_told() => Sta.Run(() =>
        {
            _marker = null;
            var w = Make(new Settings { PendingAction = "Restart", PendingDue = Due(30), PendingBoot = Marker });
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            _marker = Marker;
            var w2 = Make(new Settings { PendingAction = "Restart", PendingDue = Due(30), PendingBoot = "unknown" });
            Assert.Equal(Visibility.Visible, w2.PendingCard.Visibility);
        });

        [Fact]
        public void Pending_from_another_boot_is_dropped() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Restart", PendingDue = Due(30), PendingBoot = "boot:41" };
            var w = Make(s);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(s.PendingAction);
            Assert.Null(s.PendingDue);
            Assert.Null(s.PendingBoot);
        });

        [Fact]
        public void Pending_without_a_boot_marker_is_dropped() => Sta.Run(() =>
        {
            var w = Make(new Settings { PendingAction = "Restart", PendingDue = Due(30) });
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Fact]
        public void Started_schedule_stores_the_boot_marker_and_due_uptime() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            Assert.Equal(Marker, _store.Load().PendingBoot);
            Assert.Equal(Due(60), _store.Load().PendingDue);
        });

        [Fact]
        public void Expired_pending_is_not_restored_and_leaves_the_settings() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Restart", PendingDue = Due(-1), PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(s.PendingAction);
            Assert.Null(s.PendingDue);
        });

        [Fact]
        public void Invalid_pending_due_is_not_restored() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Restart", PendingDue = long.MaxValue, PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(s.PendingAction);
            Assert.Null(s.PendingDue);
        });

        [Fact]
        public void Abort_clears_pending_without_a_message() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            _runner.Calls.Clear();
            Click(w.AbortButton);
            // The second /a checks that no timer is left.
            Assert.Equal(new[] { "/a", "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Abort_falls_back_to_the_api_when_shutdown_exe_fails() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            _runner.Result = a => a == "/a" ? ShutdownRunner.ErrorAccessDenied : 0;
            Click(w.AbortButton);
            Assert.Equal(2, _runner.ApiCalls);
            Assert.False(_runner.TimerPending);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void Abort_that_fails_every_way_keeps_the_card_and_offers_a_retry() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            _runner.Result = a => a == "/a" ? ShutdownRunner.ErrorAccessDenied : 0;
            _runner.ApiResult = () => ShutdownRunner.ErrorAccessDenied;
            Click(w.AbortButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
            Assert.Equal("AbortSystemShutdown: exit code 5", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
            Assert.Equal("Shutdown", _store.Load().PendingAction);

            _runner.ApiResult = null;
            Click(w.RetryButton);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Abort_that_fails_after_a_plus_click_shows_the_target_windows_still_holds() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            Click(w.Extend15Button);
            Assert.Equal("0:45:00", w.PendingClock.Text);
            _runner.Result = a => a == "/a" ? ShutdownRunner.ErrorAccessDenied : 0;
            _runner.ApiResult = () => ShutdownRunner.ErrorAccessDenied;
            Click(w.AbortButton);

            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            Assert.Equal(Due(30), s.PendingDue);
            // The dropped +15 is not handed over later either.
            _runner.Calls.Clear();
            w.CommitAdjust();
            Assert.Empty(_runner.Calls);
        });

        [Fact]
        public void Abort_of_a_hibernate_schedule_also_stops_a_windows_timer() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _runner.TimerPending = true;
            Click(w.AbortButton);
            Assert.False(_runner.TimerPending);
            Assert.False(_control.Alive);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Fact]
        public void Abort_ends_a_runner_that_ignores_the_signal() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.CancelWorks = false;
            Click(w.AbortButton);
            Assert.Equal(1, _control.Ends);
            Assert.False(_control.Alive);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Abort_keeps_the_card_of_a_runner_that_cannot_be_ended() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.CancelWorks = false;
            _control.EndWorks = false;
            Click(w.AbortButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
            Assert.Equal("Shutdown.exe --runner: exit code 5", w.MessageDetail.Text);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
            // The card stays without a restart attempt: the runner still lives.
            w.OnTick();
            Assert.Equal(1, _control.Starts);
        });

        [Fact]
        public void Start_stops_when_the_old_schedule_cannot_be_cancelled() => Sta.Run(() =>
        {
            var w = Make();
            _runner.Result = a => ShutdownRunner.ErrorAccessDenied;
            Click(w.StartButton);
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal("shutdown /a: exit code 5", w.MessageDetail.Text);
        });

        [Fact]
        public void Timed_out_scheduling_call_is_cancelled_again() => Sta.Run(() =>
        {
            var w = Make();
            _runner.Result = a => a == "/a" ? ShutdownRunner.ErrorNoShutdownInProgress : ShutdownRunner.TimeoutCode;
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3600 /c \"Scheduled with the Shutdown app.\"", "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrTimeout"], w.MessageText.Text);
            Assert.Equal("shutdown /s /f /t 3600 /c \"Scheduled with the Shutdown app.\"", w.MessageDetail.Text);
        });

        [Fact]
        public void Error_detail_follows_the_language() => Sta.Run(() =>
        {
            var w = Make();
            _runner.Result = a => ShutdownRunner.ErrorAccessDenied;
            Loc.I.Apply("de");
            try
            {
                Click(w.StartButton);
                Assert.Equal("shutdown /a: Rückgabecode 5", w.MessageDetail.Text);
            }
            finally { Loc.I.Apply("en"); }
        });

        [Fact]
        public void German_days_are_written_out() => Sta.Run(() =>
        {
            Loc.I.Apply("de");
            try
            {
                Assert.Equal("1 Tag 02:00:00", Loc.I.Clock(TimeSpan.FromHours(26)));
                Assert.Equal("2 Tage 00:00:00", Loc.I.Clock(TimeSpan.FromDays(2)));
                Assert.Equal("1 Tag", Loc.I.ClockDayCount(TimeSpan.FromHours(26)));
                Assert.Equal("02:00:00", Loc.I.ClockTime(TimeSpan.FromHours(26)));
                Assert.Null(Loc.I.ClockDayCount(TimeSpan.FromHours(23)));
                Assert.Equal("23:00:00", Loc.I.ClockTime(TimeSpan.FromHours(23)));
                Assert.Equal("in 1 Tag 3 Std.", Loc.I.F("SummaryIn", Loc.I.Span(TimeSpan.FromHours(27))));
                Assert.Equal("in 2 Tagen", Loc.I.F("SummaryIn", Loc.I.Span(TimeSpan.FromDays(2))));
            }
            finally { Loc.I.Apply("en"); }
        });

        [Fact]
        public void Closed_window_no_longer_follows_language_changes() => Sta.Run(() =>
        {
            var w = Make();
            w.Close();
            Loc.I.Apply("de");
            try { Assert.Equal("Schedule shutdown", w.StartText.Text); }
            finally { Loc.I.Apply("en"); }
        });

        [Fact]
        public void Abort_of_app_countdown_stops_it_silently() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _runner.Calls.Clear();
            _runner.Result = a => ShutdownRunner.ErrorAccessDenied;
            Click(w.AbortButton);
            // shutdown.exe refused, the API found no Windows timer: nothing is left.
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(1, _runner.ApiCalls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            _now = _now.AddHours(2);
            w.OnTick();
            Assert.DoesNotContain("/h /f", _runner.Calls);
        });

        [Fact]
        public void Abort_of_a_schedule_cancelled_elsewhere_just_clears_it() => Sta.Run(() =>
        {
            var w = Make(new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker });
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            _runner.Result = a => ShutdownRunner.ErrorNoShutdownInProgress;
            Click(w.AbortButton);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void Refused_command_shows_error_with_detail_and_no_pending() => Sta.Run(() =>
        {
            var w = Make();
            _runner.Result = a => a == "/a" ? ShutdownRunner.ErrorNoShutdownInProgress : ShutdownRunner.ErrorAccessDenied;
            Click(w.StartButton);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrAccessDenied"], w.MessageText.Text);
            Assert.Equal("shutdown /s /f /t 3600 /c \"Scheduled with the Shutdown app.\": exit code 5", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.CopyButton.Visibility);
        });

        [Fact]
        public void Hibernate_is_handed_to_the_background_runner() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(1, _control.Starts);
            Assert.Equal("Hibernation scheduled", w.PendingTitle.Text);
            var saved = _store.Load();
            Assert.Equal("Hibernate", saved.PendingAction);
            Assert.Equal(Due(60), saved.PendingDue);
            Assert.Equal(Marker, saved.PendingBoot);

            // At the target the runner acts; the window only drops the card and runs nothing.
            _now = _now.AddHours(1).AddSeconds(1);
            w.OnTick();
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
        });

        [Fact]
        public void Sleep_is_handed_to_the_background_runner_and_the_window_may_close() => Sta.Run(() =>
        {
            var w = Make();
            w.ActSleep.IsEnabled = true;
            w.ActSleep.IsChecked = true;
            Click(w.StartButton);
            Assert.Equal("Sleep scheduled", w.PendingTitle.Text);
            Assert.Equal("Sleep: 1:00:00", w.TrayText);
            var saved = _store.Load();
            Assert.Equal("Sleep", saved.Action);
            Assert.Equal("Sleep", saved.PendingAction);
            Assert.Equal(1, _control.Starts);

            // Nothing holds the window open and nothing ends the runner with it.
            Assert.True(w.CloseForNewerBuild());
            Assert.Equal(0, _control.Cancels);
            Assert.True(_control.Alive);
            Assert.Equal("Sleep", _store.Load().PendingAction);
        });

        Settings WindowsPending(double minutes) =>
            new Settings { PendingAction = "Shutdown", PendingDue = Due(minutes), PendingBoot = Marker };

        static string TimerArgs(int seconds) => $"/s /f /t {seconds} /c \"Scheduled with the Shutdown app.\"";

        static void RightClick(Button b) =>
            b.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.MouseRightButtonUpEvent });

        [Fact]
        public void Several_extend_clicks_show_at_once_and_hand_over_one_replacement_with_the_summed_time() => Sta.Run(() =>
        {
            var s = WindowsPending(30);
            var w = Make(s);
            Click(w.Extend15Button);
            Click(w.Extend15Button);
            Click(w.Extend60Button);

            // The card follows every click; Windows and the settings are not touched yet.
            Assert.Equal("2:00:00", w.PendingClock.Text);
            Assert.Equal("Today at " + Loc.I.TimeText(_now.AddHours(2)), w.PendingWhen.Text);
            Assert.Empty(_runner.Calls);
            Assert.Equal(Due(30), s.PendingDue);

            w.CommitAdjust();
            Assert.Equal(new[] { "/a", TimerArgs(7200) }, _runner.Calls);
            Assert.Equal("2:00:00", w.PendingClock.Text);
            Assert.Equal(Due(120), s.PendingDue);

            // Nothing is left to hand over.
            w.CommitAdjust();
            Assert.Equal(2, _runner.Calls.Count);
        });

        [Theory]
        [InlineData(false, 30, "0:15:00", 900)]
        [InlineData(true, 30, "0:05:00", 300)]
        [InlineData(false, 7, "0:05:00", 300)]
        [InlineData(false, 5, "0:05:00", 0)]
        [InlineData(true, 4, "0:04:00", 0)]
        public void Right_click_takes_time_off_but_never_below_five_minutes_left(bool hour, double minutesLeft, string clock, int seconds) => Sta.Run(() =>
        {
            var s = WindowsPending(minutesLeft);
            var w = Make(s);
            RightClick(hour ? w.Extend60Button : w.Extend15Button);

            Assert.Equal(clock, w.PendingClock.Text);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            w.CommitAdjust();
            if (seconds == 0)
            {
                // Already at or below the floor: nothing changes and nothing is sent.
                Assert.Empty(_runner.Calls);
                Assert.Equal(Due(minutesLeft), s.PendingDue);
            }
            else
            {
                Assert.Equal(new[] { "/a", TimerArgs(seconds) }, _runner.Calls);
                Assert.Equal(Due(seconds / 60d), s.PendingDue);
            }
        });

        [Fact]
        public void Repeated_right_clicks_stop_at_five_minutes_and_send_one_replacement() => Sta.Run(() =>
        {
            var w = Make(WindowsPending(90));
            RightClick(w.Extend60Button);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            RightClick(w.Extend60Button);
            Assert.Equal("0:05:00", w.PendingClock.Text);
            RightClick(w.Extend15Button);
            RightClick(w.Extend60Button);
            Assert.Equal("0:05:00", w.PendingClock.Text);

            w.CommitAdjust();
            Assert.Equal(new[] { "/a", TimerArgs(300) }, _runner.Calls);
        });

        [Fact]
        public void Left_and_right_clicks_that_cancel_out_hand_nothing_over() => Sta.Run(() =>
        {
            var s = WindowsPending(30);
            var w = Make(s);
            Click(w.Extend15Button);
            RightClick(w.Extend15Button);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            w.CommitAdjust();
            Assert.Empty(_runner.Calls);
            Assert.Equal(Due(30), s.PendingDue);
        });

        [Fact]
        public void An_extend_click_shows_the_new_title_and_progress_before_it_is_handed_over() => Sta.Run(() =>
        {
            var w = Make(WindowsPending(30));
            Click(w.Extend60Button);
            Assert.Equal("1:30:00", w.PendingClock.Text);
            Assert.Equal("Shut down: 1:30:00", w.TrayText);
            Assert.Equal(1d, w.TaskbarItemInfo.ProgressValue, 8);
            Assert.Empty(_runner.Calls);
        });

        [Fact]
        public void A_target_within_fifteen_seconds_is_handed_over_without_waiting() => Sta.Run(() =>
        {
            var w = Make(WindowsPending(0.2));
            Click(w.Extend15Button);
            Assert.Equal(new[] { "/a", TimerArgs(912) }, _runner.Calls);
            w.CommitAdjust();
            Assert.Equal(2, _runner.Calls.Count);
        });

        [Fact]
        public void Abort_drops_an_unsent_change() => Sta.Run(() =>
        {
            var w = Make(WindowsPending(30));
            Click(w.Extend15Button);
            Click(w.AbortButton);
            w.CommitAdjust();

            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_new_start_drops_an_unsent_change() => Sta.Run(() =>
        {
            var w = Make(WindowsPending(30));
            Click(w.Extend15Button);
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", TimerArgs(3600) }, _runner.Calls);
            w.CommitAdjust();
            Assert.Equal(2, _runner.Calls.Count);
            Assert.Equal("1:00:00", w.PendingClock.Text);
        });

        [Fact]
        public void Closing_the_window_hands_over_an_unsent_change() => Sta.Run(() =>
        {
            var s = WindowsPending(30);
            var w = Make(s);
            Click(w.Extend15Button);
            Assert.Empty(_runner.Calls);
            w.Close();
            Assert.Equal(new[] { "/a", TimerArgs(2700) }, _runner.Calls);
            Assert.Equal(Due(45), _store.Load().PendingDue);
        });

        [Fact]
        public void Hibernate_extended_by_several_clicks_only_rewrites_the_stored_due() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _runner.Calls.Clear();

            Click(w.Extend15Button);
            Click(w.Extend60Button);
            Assert.Equal("2:15:00", w.PendingClock.Text);
            // Net later than what the runner holds, even after a right click in between.
            RightClick(w.Extend15Button);
            Assert.Equal("2:00:00", w.PendingClock.Text);
            Assert.Equal(Due(60), _store.Load().PendingDue);

            w.CommitAdjust();
            Assert.Empty(_runner.Calls);
            Assert.Equal(1, _control.Starts);
            Assert.Equal(0, _control.Cancels);
            Assert.Equal(Due(120), _store.Load().PendingDue);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
        });

        [Fact]
        public void Hibernate_shortened_restarts_the_runner_with_the_new_due() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _runner.Calls.Clear();

            RightClick(w.Extend15Button);
            Assert.Equal("0:45:00", w.PendingClock.Text);
            // The runner waits for the old, later target and would only see the new one too late.
            Assert.Equal(Due(60), _store.Load().PendingDue);
            Assert.Equal(0, _control.Cancels);

            w.CommitAdjust();
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(1, _control.Cancels);
            Assert.Equal(2, _control.Starts);
            Assert.True(_control.Alive);
            var saved = _store.Load();
            Assert.Equal("Hibernate", saved.PendingAction);
            Assert.Equal(Due(45), saved.PendingDue);
            Assert.Equal("0:45:00", w.PendingClock.Text);
        });

        [Fact]
        public void Extend_buttons_carry_the_click_hints_in_every_language() => Sta.Run(() =>
        {
            var w = Make();
            void Check(string key15, string key60)
            {
                Assert.Equal(Loc.I[key15], w.Extend15Button.ToolTip);
                Assert.Equal(Loc.I[key15], AutomationProperties.GetHelpText(w.Extend15Button));
                Assert.Equal(Loc.I[key60], w.Extend60Button.ToolTip);
                Assert.Equal(Loc.I[key60], AutomationProperties.GetHelpText(w.Extend60Button));
            }

            Check("TipExtend15", "TipExtend60");
            Assert.Equal("Click: 15 minutes later. Right-click or Shift+click: 15 minutes earlier, up to 5 minutes before the end.", w.Extend15Button.ToolTip);
            Assert.Equal("Click: 1 hour later. Right-click or Shift+click: 1 hour earlier, up to 5 minutes before the end.", w.Extend60Button.ToolTip);
            Loc.I.Apply("de");
            Check("TipExtend15", "TipExtend60");
            Assert.Equal("Klick: 15 Minuten später. Rechtsklick oder Umschalt+Klick: 15 Minuten früher, bis 5 Minuten vor Ablauf.", w.Extend15Button.ToolTip);
            Assert.Equal("Klick: 1 Stunde später. Rechtsklick oder Umschalt+Klick: 1 Stunde früher, bis 5 Minuten vor Ablauf.", w.Extend60Button.ToolTip);
            Loc.I.Apply("en");
        });

        [Fact]
        public void Postponing_hibernate_moves_the_stored_due_without_a_second_runner() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _runner.Calls.Clear();
            Click(w.Extend60Button);
            w.CommitAdjust();

            Assert.Empty(_runner.Calls);
            Assert.Equal(1, _control.Starts);
            Assert.Equal(0, _control.Cancels);
            Assert.Equal("2:00:00", w.PendingClock.Text);
            Assert.Equal("Hibernate: 2:00:00", w.TrayText);
            Assert.Equal(Due(120), _store.Load().PendingDue);

            _now = _now.AddHours(1);
            w.OnTick();
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(0.5, w.TaskbarItemInfo.ProgressValue, 8);

            _now = _now.AddHours(1);
            w.OnTick();
            Assert.Empty(_runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void App_timed_run_missed_during_sleep_is_reported(bool sleep) => Sta.Run(() =>
        {
            var w = Make();
            var action = sleep ? w.ActSleep : w.ActHibernate;
            action.IsEnabled = true;
            action.IsChecked = true;
            Click(w.StartButton);
            _now = _now.AddHours(1).AddMinutes(10);
            w.OnTick();
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Loc.I["MsgMissed"], w.MessageText.Text);
        });

        [Fact]
        public void App_timed_run_that_woke_the_pc_late_is_not_reported_as_missed() => Sta.Run(() =>
        {
            var w = Make();
            w.ActSleep.IsEnabled = true;
            w.ActSleep.IsChecked = true;
            Click(w.StartButton);
            // The window ticked until the target, then the PC slept for ten minutes.
            _now = _now.AddHours(1).AddSeconds(-1);
            w.OnTick();
            _now = _now.AddMinutes(10);
            w.OnTick();
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void Aborting_an_app_timed_schedule_clears_it_and_stops_the_runner() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _runner.Calls.Clear();
            Click(w.AbortButton);

            Assert.Equal(1, _control.Cancels);
            Assert.Equal(0, _control.Ends);
            Assert.False(_control.Alive);
            // A Windows timer is checked too; none was pending.
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void Replacing_an_app_timed_schedule_stops_the_old_runner_first() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            w.ActShutdown.IsChecked = true;
            Click(w.StartButton);

            Assert.Equal(1, _control.Cancels);
            Assert.Equal(1, _control.Starts);
            Assert.False(_control.Alive);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
        });

        [Fact]
        public void Failing_to_start_the_runner_leaves_nothing_scheduled() => Sta.Run(() =>
        {
            var w = Make();
            _control.StartWorks = false;
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);

            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrRunnerStart"], w.MessageText.Text);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_runner_that_disappears_is_started_again_for_the_saved_schedule() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.Alive = false;
            _now = _now.AddMinutes(1);
            w.OnTick();

            Assert.Equal(2, _control.Starts);
            Assert.True(_control.Alive);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
        });

        [Fact]
        public void A_runner_that_ends_again_right_after_its_restart_drops_the_card_and_says_so() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.Alive = false;
            _now = _now.AddMinutes(1);
            w.OnTick();
            _control.Alive = false;
            _now = _now.AddSeconds(20);
            w.OnTick();

            Assert.Equal(2, _control.Starts);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["MsgRunnerGone"], w.MessageText.Text);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_runner_that_will_not_start_again_drops_the_card_and_says_so() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.Alive = false;
            _control.StartWorks = false;
            _now = _now.AddMinutes(1);
            w.OnTick();

            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["MsgRunnerGone"], w.MessageText.Text);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Opening_shows_a_saved_app_timed_schedule_and_keeps_its_runner() => Sta.Run(() =>
        {
            _control.Alive = true;
            var s = new Settings { PendingAction = "Sleep", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("Sleep scheduled", w.PendingTitle.Text);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            Assert.Equal(0, _control.Cancels);
            Assert.Equal(0, _control.Starts);
        });

        [Fact]
        public void Opening_starts_the_runner_again_when_it_ended_while_the_schedule_is_saved() => Sta.Run(() =>
        {
            _control.Alive = false;
            var s = new Settings { PendingAction = "Hibernate", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(1, _control.Starts);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("0:30:00", w.PendingClock.Text);
            Assert.Equal(30 * 60 * 1000 + (long)UptimeNow.TotalMilliseconds, s.PendingDue);
        });

        [Fact]
        public void Opening_drops_a_saved_schedule_whose_runner_will_not_start_and_says_so() => Sta.Run(() =>
        {
            _control.Alive = false;
            _control.StartWorks = false;
            var s = new Settings { PendingAction = "Sleep", PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(s.PendingDue);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Loc.I["MsgRunnerGone"], w.MessageText.Text);
        });

        [Fact]
        public void Closing_the_window_leaves_the_runner_alone() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            w.Close();

            Assert.Equal(0, _control.Cancels);
            Assert.True(_control.Alive);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
        });

        [Fact]
        public void Windows_timed_pending_stays_after_its_target_until_aborted() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            _now = _now.AddHours(1).AddMinutes(5);
            w.OnTick();
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("0:00:00", w.PendingClock.Text);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
            Click(w.AbortButton);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Fact]
        public void Restart_is_handed_to_windows_forced_without_a_runner() => Sta.Run(() =>
        {
            var w = Make();
            w.ActRestart.IsChecked = true;
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/r /f /t 3600 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
            Assert.Equal(0, _control.Starts);
        });

        [Fact]
        public void Command_applies_restart_and_normalizes_90_minutes() => Sta.Run(() =>
        {
            var w = Make(new Settings { Mode = "At" });
            w.ApplyCommand(CommandLine.Parse(new[] { "--restart", "--in", "90" }));

            Assert.True(w.ActRestart.IsChecked);
            Assert.True(w.ModeCountdown.IsChecked);
            Assert.Equal(1, w.DurHours.Value);
            Assert.Equal(30, w.DurMinutes.Value);
            Assert.Equal(new[] { "/a", "/r /f /t 5400 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        [Fact]
        public void Command_countdown_uses_the_saved_action_and_supports_the_windows_limit() => Sta.Run(() =>
        {
            var w = Make(new Settings { Action = "Restart" });
            w.ApplyCommand(CommandLine.Parse(new[] { "--in", "87600:00" }));

            Assert.True(w.ActRestart.IsChecked);
            Assert.Equal(87600, w.DurHours.Value);
            Assert.Equal(0, w.DurMinutes.Value);
            Assert.Equal(new[] { "/a", $"/r /f /t {Schedule.MaxSeconds} /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Theory]
        [InlineData("13:00", 13, 0, 3600)]
        [InlineData("11:00", 11, 1, 82800)]
        public void Command_at_sets_the_date_and_schedules_immediately(string time, int hour, int days, int seconds) => Sta.Run(() =>
        {
            var w = Make();
            w.ApplyCommand(CommandLine.Parse(new[] { "--at", time }));

            Assert.True(w.ModeAt.IsChecked);
            Assert.Equal(hour, w.AtHour.Value);
            Assert.Equal(0, w.AtMinute.Value);
            Assert.Equal(Loc.I.DateText(_now.Date.AddDays(days)), w.DateLabel.Text);
            Assert.Equal(new[] { "/a", $"/s /f /t {seconds} /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Fact]
        public void Command_at_a_few_seconds_ahead_is_refused_and_changes_nothing() => Sta.Run(() =>
        {
            _now = _now.AddSeconds(45);
            var w = Make();
            int hour = w.AtHour.Value, minute = w.AtMinute.Value;
            w.ApplyCommand(CommandLine.Parse(new[] { "--restart", "--at", "12:01" }));

            Assert.Empty(_runner.Calls);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Loc.I["ErrTooSoon"], w.MessageText.Text);
            Assert.True(w.ActShutdown.IsChecked);
            Assert.True(w.ModeCountdown.IsChecked);
            Assert.Equal(hour, w.AtHour.Value);
            Assert.Equal(minute, w.AtMinute.Value);
        });

        [Theory]
        [InlineData(40, 20)]
        [InlineData(35, 25)]
        [InlineData(20, 40)]
        public void Command_at_keeps_the_asked_minute_down_to_the_shortest_lead(int second, int seconds) => Sta.Run(() =>
        {
            _now = _now.AddSeconds(second);
            var w = Make();
            w.ApplyCommand(CommandLine.Parse(new[] { "--at", "12:01" }));

            Assert.Equal(new[] { "/a", $"/s /f /t {seconds} /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Fact]
        public void Command_action_without_a_time_only_selects_the_action() => Sta.Run(() =>
        {
            var w = Make();
            w.ApplyCommand(CommandLine.Parse(new[] { "--restart" }));

            Assert.True(w.ActRestart.IsChecked);
            Assert.Empty(_runner.Calls);
        });

        [Fact]
        public void Command_abort_without_a_card_still_stops_a_lost_timer_and_runner() => Sta.Run(() =>
        {
            var w = Make();
            _runner.TimerPending = true;
            _control.Alive = true;
            w.ApplyCommand(CommandLine.Parse(new[] { "--abort" }));

            Assert.False(_runner.TimerPending);
            Assert.False(_control.Alive);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void Command_abort_calls_the_runner_and_clears_pending() => Sta.Run(() =>
        {
            var w = Make(new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker });
            w.ApplyCommand(CommandLine.Parse(new[] { "--abort" }));

            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Fact]
        public void Command_abort_without_pending_checks_windows_and_says_nothing_is_scheduled() => Sta.Run(() =>
        {
            var w = Make();
            w.ApplyCommand(CommandLine.Parse(new[] { "--abort" }));

            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.CopyButton.Visibility);
            Assert.Equal("Nothing is scheduled.", w.MessageText.Text);
            Loc.I.Apply("de");
            Assert.Equal("Es ist nichts geplant.", w.MessageText.Text);
        });

        [Fact]
        public void A_command_acknowledgement_wins_when_the_owner_has_also_released_the_mutex()
        {
            using var mutex = new Mutex();
            using var ack = new AutoResetEvent(true);
            Assert.Equal(App.Reply.Acknowledged, App.WaitForReply(mutex, ack, TimeSpan.Zero));
            Assert.False(ack.WaitOne(0));
            Assert.Throws<ApplicationException>(() => mutex.ReleaseMutex());
        }

        [Fact]
        public void A_failing_jump_list_is_only_logged()
        {
            bool attempted = false;
            var thread = App.RegisterJumpList(() =>
            {
                attempted = true;
                throw new COMException("Shell unavailable");
            });
            Assert.True(thread.Join(5000));
            Assert.True(attempted);
        }

        [Fact]
        public void A_taskbar_that_does_not_answer_does_not_hold_up_the_start()
        {
            using (var answer = new ManualResetEventSlim())
            {
                var apartment = ApartmentState.Unknown;
                var thread = App.RegisterJumpList(() =>
                {
                    apartment = Thread.CurrentThread.GetApartmentState();
                    answer.Wait(10000);
                });
                Assert.True(thread.IsAlive);
                Assert.True(thread.IsBackground);
                answer.Set();
                Assert.True(thread.Join(5000));
                Assert.Equal(ApartmentState.STA, apartment);
            }
        }

        [Theory]
        [InlineData("--hibernate", "HibernateUnavailable")]
        [InlineData("--sleep", "SleepUnavailable")]
        public void Unavailable_command_shows_the_action_error_without_scheduling(string option, string error) => Sta.Run(() =>
        {
            var hibernateAllowed = MainWindow.HibernateAllowed;
            var sleepAllowed = MainWindow.SleepAllowed;
            try
            {
                MainWindow.HibernateAllowed = () => false;
                MainWindow.SleepAllowed = () => false;
                var w = Make();
                w.ApplyCommand(CommandLine.Parse(new[] { option, "--in", "30" }));

                Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
                Assert.Equal(Loc.I[error], w.MessageText.Text);
                Assert.True(w.ActShutdown.IsChecked);
                Assert.Empty(_runner.Calls);
            }
            finally
            {
                MainWindow.HibernateAllowed = hibernateAllowed;
                MainWindow.SleepAllowed = sleepAllowed;
            }
        });

        [Theory]
        [InlineData("--hibernate", false)]
        [InlineData("--hibernate", true)]
        [InlineData("--sleep", false)]
        [InlineData("--sleep", true)]
        public void Command_checks_hibernate_and_sleep_availability_when_it_arrives(string option, bool allowedNow) => Sta.Run(() =>
        {
            bool sleep = option == "--sleep";
            var hibernateAllowed = MainWindow.HibernateAllowed;
            var sleepAllowed = MainWindow.SleepAllowed;
            try
            {
                MainWindow.HibernateAllowed = () => !allowedNow;
                MainWindow.SleepAllowed = () => !allowedNow;
                var w = Make();
                var segment = sleep ? w.ActSleep : w.ActHibernate;
                Assert.Equal(!allowedNow, segment.IsEnabled);

                // The PC setting changed after the window last looked; no activation happened since.
                MainWindow.HibernateAllowed = () => allowedNow;
                MainWindow.SleepAllowed = () => allowedNow;
                w.ApplyCommand(CommandLine.Parse(new[] { option }));

                Assert.Equal(allowedNow ? Visibility.Visible : Visibility.Collapsed, segment.Visibility);
                Assert.Equal(allowedNow, segment.IsEnabled);
                Assert.Equal(allowedNow, segment.IsChecked == true);
                Assert.Equal(allowedNow ? Visibility.Collapsed : Visibility.Visible, w.MessageCard.Visibility);
                if (!allowedNow) Assert.Equal(Loc.I[sleep ? "SleepUnavailable" : "HibernateUnavailable"], w.MessageText.Text);
                Assert.Empty(_runner.Calls);
            }
            finally
            {
                MainWindow.HibernateAllowed = hibernateAllowed;
                MainWindow.SleepAllowed = sleepAllowed;
            }
        });

        [Fact]
        public void A_time_alone_does_not_schedule_a_selected_action_the_PC_no_longer_offers() => Sta.Run(() =>
        {
            var hibernateAllowed = MainWindow.HibernateAllowed;
            try
            {
                MainWindow.HibernateAllowed = () => true;
                var w = Make(new Settings { Action = "Hibernate" });
                Assert.True(w.ActHibernate.IsChecked);

                MainWindow.HibernateAllowed = () => false;
                w.ApplyCommand(CommandLine.Parse(new[] { "--in", "30" }));

                Assert.Equal(Loc.I["HibernateUnavailable"], w.MessageText.Text);
                Assert.True(w.ActShutdown.IsChecked);
                Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
                Assert.Empty(_runner.Calls);
            }
            finally { MainWindow.HibernateAllowed = hibernateAllowed; }
        });

        [Fact]
        public void Invalid_command_shows_the_localized_error_and_usage() => Sta.Run(() =>
        {
            var w = Make();
            w.ApplyCommand(CommandLine.Parse(new[] { "--other" }));

            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal("The command line contains invalid arguments.", w.MessageText.Text);
            Assert.Equal(CommandLine.Usage, w.MessageDetail.Text);
            Assert.Equal(Visibility.Collapsed, w.OpenLogButton.Visibility);
            Assert.Empty(_runner.Calls);
        });

        [Fact]
        public void Closing_with_an_app_timed_schedule_does_not_ask() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            bool closed = false;
            w.Closed += (o, e) => closed = true;
            Click(w.CloseButton);
            Assert.True(closed);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void Minimize_creates_the_tray_icon_and_either_open_action_restores_the_window() => Sta.Run(() =>
        {
            var w = Make();
            var tray = new FakeTray();
            w.CreateTrayIcon = tray.Create;
            w.ShowActivated = false;
            Assert.True(w.ShowInTaskbar);
            ShowOffScreen(w);
            var taskbarKept = TaskbarKept(w);
            FlushDispatcher();
            Assert.Null(tray.Restore);

            Click(w.MinimizeButton);
            FlushDispatcher();
            Assert.True(w.IsLoaded);
            Assert.False(w.IsVisible);
            Assert.True(w.IsInTray);
            Assert.True(tray.Visible);
            Assert.Equal("Shutdown", tray.Tooltip);

            var menu = tray.CreateMenu();
            Assert.Equal("TrayMenu", AutomationProperties.GetAutomationId(menu));
            Assert.Equal(4, menu.Items.Count);
            Assert.Equal("Open", Assert.IsType<MenuItem>(menu.Items[0]).Header);
            Assert.IsType<Separator>(menu.Items[1]);
            Assert.Equal("Ask before quitting", Assert.IsType<MenuItem>(menu.Items[2]).Header);
            Assert.Equal("Quit app", Assert.IsType<MenuItem>(menu.Items[3]).Header);

            tray.Restore();
            Assert.Equal(WindowState.Normal, w.WindowState);
            Assert.True(w.IsVisible);
            Assert.True(taskbarKept());
            Assert.False(w.IsInTray);
            Assert.False(tray.Visible);

            w.WindowState = WindowState.Minimized;
            Assert.True(tray.Visible);
            Loc.I.Apply("de");
            var germanMenu = tray.CreateMenu();
            Assert.Equal("Öffnen", Assert.IsType<MenuItem>(germanMenu.Items[0]).Header);
            Assert.Equal("Vor dem Beenden fragen", Assert.IsType<MenuItem>(germanMenu.Items[2]).Header);
            Assert.Equal("Programm beenden", Assert.IsType<MenuItem>(germanMenu.Items[3]).Header);
            ClickTrayItem(germanMenu, "TrayOpen");
            Assert.True(w.IsVisible);
            Assert.False(tray.Visible);
        });

        [Fact]
        public void Tray_menu_extends_and_aborts_a_hibernate_and_exit_closes_at_once() => Sta.Run(() =>
        {
            var w = Make(new Settings { Action = "Hibernate" });
            var tray = new FakeTray();
            w.CreateTrayIcon = tray.Create;
            w.ShowActivated = false;
            ShowOffScreen(w);
            Click(w.StartButton);
            w.WindowState = WindowState.Minimized;
            Assert.Equal("Hibernate: 1:00:00", tray.Tooltip);

            _now = _now.AddMinutes(5);
            w.OnTick();
            Assert.Equal("Hibernate: 0:55:00", tray.Tooltip);
            var menu = tray.CreateMenu();
            Assert.Equal(w.Extend15Button.Content, Assert.IsType<MenuItem>(menu.Items[1]).Header);
            Assert.Equal(Loc.I["Abort"], Assert.IsType<MenuItem>(menu.Items[2]).Header);
            ClickTrayItem(menu, "TrayExtend15");
            Assert.True(w.IsInTray);
            Assert.Equal("Hibernate: 1:10:00", tray.Tooltip);

            ClickTrayItem(menu, "TrayAbort");
            Assert.Equal("Shutdown", tray.Tooltip);
            Assert.Equal(1, _control.Cancels);
            Assert.Null(_store.Load().PendingAction);
            ClickTrayItem(tray.CreateMenu(), "TrayExit");
            Assert.True(tray.Disposed);
            Assert.False(tray.Visible);
            Assert.False(w.IsInTray);
        });

        [Fact]
        public void Tray_exit_with_a_hibernate_pending_closes_the_window_and_keeps_the_runner() => Sta.Run(() =>
        {
            var w = Make(new Settings { Action = "Hibernate" });
            var tray = new FakeTray();
            w.CreateTrayIcon = tray.Create;
            w.ShowActivated = false;
            ShowOffScreen(w);
            Click(w.StartButton);
            w.WindowState = WindowState.Minimized;

            ClickTrayItem(tray.CreateMenu(), "TrayExit");
            Assert.True(tray.Disposed);
            Assert.Equal(0, _control.Cancels);
            Assert.True(_control.Alive);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
        });

        [Fact]
        public void Last_minute_restores_the_window_from_the_tray_without_activation() => Sta.Run(() =>
        {
            var previousShow = MainWindow.ShowNoActivate;
            MainWindow.ShowNoActivate = MainWindow.ShowWithoutFocus;
            try
            {
                var w = Make(new Settings { Action = "Hibernate", Hours = 0, Minutes = 2 });
                var tray = new FakeTray();
                w.CreateTrayIcon = tray.Create;
                w.ShowActivated = false;
                ShowOffScreen(w);
                var taskbarKept = TaskbarKept(w);
                w.ShowActivated = true;
                Click(w.StartButton);
                w.WindowState = WindowState.Minimized;
                Assert.True(tray.Visible);

                _now = _now.AddMinutes(1);
                w.OnTick();
                Assert.True(w.IsVisible);
                Assert.Equal(WindowState.Normal, w.WindowState);
                Assert.False(w.IsActive);
                Assert.True(w.ShowActivated);
                Assert.True(taskbarKept());
                Assert.False(w.IsInTray);
                Assert.False(tray.Visible);
            }
            finally
            {
                MainWindow.ShowNoActivate = previousShow;
            }
        });

        [Theory]
        [InlineData(false, "ErrAbortFailed")]
        [InlineData(true, "MsgMissed")]
        public void Tray_errors_and_missed_actions_restore_without_focus_and_flash(bool missed, string message) => Sta.Run(() =>
        {
            var previousShow = MainWindow.ShowNoActivate;
            var previousFlash = MainWindow.Flash;
            var flashes = new List<Window>();
            MainWindow.ShowNoActivate = MainWindow.ShowWithoutFocus;
            MainWindow.Flash = flashes.Add;
            try
            {
                var w = missed ? Make(new Settings { Hours = 0, Minutes = 2 }) :
                    Make(new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = Marker });
                var tray = new FakeTray();
                w.CreateTrayIcon = tray.Create;
                w.ShowActivated = false;
                ShowOffScreen(w);
                w.ShowActivated = true;
                if (missed)
                {
                    w.ActSleep.IsEnabled = true;
                    w.ActSleep.IsChecked = true;
                    Click(w.StartButton);
                }
                w.WindowState = WindowState.Minimized;
                Assert.True(tray.Visible);

                if (missed)
                {
                    _now = _now.AddMinutes(10);
                    w.OnTick();
                }
                else
                {
                    _runner.Result = _ => ShutdownRunner.ErrorAccessDenied;
                    _runner.ApiResult = () => ShutdownRunner.ErrorAccessDenied;
                    ClickTrayItem(tray.CreateMenu(), "TrayAbort");
                }

                Assert.Equal(Loc.I[message], w.MessageText.Text);
                Assert.Same(w, Assert.Single(flashes));
                Assert.True(w.IsVisible);
                Assert.Equal(WindowState.Normal, w.WindowState);
                Assert.False(w.IsActive);
                Assert.False(w.IsInTray);
                Assert.False(tray.Visible);
            }
            finally
            {
                MainWindow.ShowNoActivate = previousShow;
                MainWindow.Flash = previousFlash;
            }
        });

        [Fact]
        public void A_newer_build_takes_over_while_a_hibernate_waits_in_the_runner() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            Assert.True(w.CloseForNewerBuild());
            Assert.True(closed);
            Assert.Equal(0, _control.Cancels);
            Assert.True(_control.Alive);
        });

        [Fact]
        public void A_newer_build_is_refused_while_an_unsaved_schedule_exists() => Sta.Run(() =>
        {
            var w = Make();
            // A settings file of a newer version is never overwritten, so nothing gets saved.
            File.WriteAllText(_store.FilePath, "{\"Version\":99}");
            _store.Load();
            Click(w.StartButton);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            Assert.False(w.CloseForNewerBuild());
            Assert.Equal(Loc.I["NewerBuildWaitsUnsaved"], w.MessageText.Text);
            Assert.False(closed);
            // Once the schedule is cancelled, nothing is lost by the takeover.
            Click(w.AbortButton);
            Assert.True(w.CloseForNewerBuild());
            Assert.True(closed);
        });

        [Fact]
        public void A_newer_build_closes_the_window_otherwise() => Sta.Run(() =>
        {
            var w = Make();
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            Assert.True(w.CloseForNewerBuild());
            Assert.True(closed);
        });

        [Fact]
        public void Title_bar_buttons_carry_ids_and_names_but_stay_out_of_the_tab_order() => Sta.Run(() =>
        {
            var w = Make();
            Loc.I.Apply("de");
            Assert.Equal("TitleMinimize", AutomationProperties.GetAutomationId(w.MinimizeButton));
            Assert.Equal("TitleClose", AutomationProperties.GetAutomationId(w.CloseButton));
            Assert.Equal("Minimieren", AutomationProperties.GetName(w.MinimizeButton));
            Assert.Equal("Schließen", AutomationProperties.GetName(w.CloseButton));
            Assert.False(w.MinimizeButton.IsTabStop);
            Assert.False(w.CloseButton.IsTabStop);
            Assert.Null(w.CloseButton.ToolTip);
        });

        [Fact]
        public void App_timed_run_ignores_a_clock_jump_not_yet_reported() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            // The clock is set two hours ahead; the tick comes before the TimeChanged event.
            _now = _now.AddHours(2);
            _clockSet = TimeSpan.FromHours(2);
            w.OnTick();
            Assert.Equal(new[] { "/a" }, _runner.Calls);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        [Fact]
        public void Timed_out_call_that_cannot_be_taken_back_keeps_the_card() => Sta.Run(() =>
        {
            var w = Make();
            int aborts = 0;
            // The first /a (before scheduling) finds nothing; the take-back /a fails.
            _runner.Result = a => a != "/a" ? ShutdownRunner.TimeoutCode : aborts++ == 0 ? ShutdownRunner.ErrorNoShutdownInProgress : 1;
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3600 /c \"Scheduled with the Shutdown app.\"", "/a" }, _runner.Calls);
            Assert.Equal(Loc.I["ErrTimeout"], w.MessageText.Text);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal("Shutdown", _store.Load().PendingAction);
        });

        [Fact]
        public void Schedule_that_cannot_be_saved_says_so() => Sta.Run(() =>
        {
            var w = Make();
            // A settings file of a newer version is never overwritten, so nothing gets saved.
            File.WriteAllText(_store.FilePath, "{\"Version\":99}");
            _store.Load();
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["MsgNotSaved"], w.MessageText.Text);
        });

        [Fact]
        public void Abort_whose_settings_cannot_be_saved_says_so_and_retries_the_save() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            // Held open without sharing, as a backup tool or virus scanner might.
            var held = new FileStream(_store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
            try { Click(w.AbortButton); }
            finally { held.Dispose(); }
            // The runner would ignore the signal while the file still holds its schedule, so its process is ended.
            Assert.Equal(1, _control.Ends);
            Assert.False(_control.Alive);
            // Still saved, the schedule would come back with the next window: the card says so until a retry works.
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
            Assert.Equal("Shutdown.settings.json: not saved", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);

            Click(w.RetryButton);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        // Held open without sharing, as a backup tool or virus scanner might.
        FileStream HoldSettings() => new FileStream(_store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);

        [Fact]
        public void A_repeated_cancel_still_says_that_the_schedule_is_left_in_the_file() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            using (HoldSettings())
            {
                Click(w.AbortButton);
                Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
                Click(w.RetryButton);
                Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
                Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            }
            Click(w.RetryButton);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void Inputs_that_cannot_be_saved_do_not_make_a_saved_schedule_unsaved() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            using (HoldSettings()) Assert.False(w.CloseForNewerBuild(() => { w.DurHours.Value = 5; return true; }));
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.True(w.CloseForNewerBuild());
        });

        [Fact]
        public void A_schedule_whose_runner_did_not_start_and_stays_in_the_file_can_be_cleared_with_retry() => Sta.Run(() =>
        {
            var w = Make();
            FileStream held = null;
            _control.StartWorks = false;
            _control.OnStart = () => held = HoldSettings();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            try
            {
                Assert.Equal(Loc.I["ErrRunnerStart"], w.MessageText.Text);
                Assert.Equal("Shutdown.settings.json: not saved", w.MessageDetail.Text);
                Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
                Click(w.RetryButton);
                Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
            }
            finally { held.Dispose(); }
            Click(w.RetryButton);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_schedule_whose_runner_is_gone_and_stays_in_the_file_can_be_cleared_with_retry() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.Alive = false;
            _control.StartWorks = false;
            _now = _now.AddMinutes(1);
            using (HoldSettings()) w.OnTick();
            AssertRunnerGoneClearsWithRetry(w);
        });

        [Fact]
        public void A_schedule_dropped_at_opening_that_stays_in_the_file_can_be_cleared_with_retry() => Sta.Run(() =>
        {
            _control.Alive = false;
            _control.StartWorks = false;
            var s = new Settings { PendingAction = "Sleep", PendingDue = Due(30), PendingBoot = Marker };
            _store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            Assert.True(_store.Save(s));
            MainWindow w;
            using (HoldSettings()) w = Make(s);
            AssertRunnerGoneClearsWithRetry(w);
        });

        void AssertRunnerGoneClearsWithRetry(MainWindow w)
        {
            Assert.Equal(Loc.I["MsgRunnerGone"], w.MessageText.Text);
            Assert.Equal("Shutdown.settings.json: not saved", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
            Assert.NotNull(_store.Load().PendingAction);
            Click(w.RetryButton);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Null(_store.Load().PendingAction);
        }

        [Fact]
        public void A_replaced_schedule_that_stays_in_the_file_is_reported() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            FileStream held = null;
            bool hold = false;
            _runner.Result = a =>
            {
                if (a == "/a") _now = _now.AddSeconds(15);
                if (a == "/a" && hold) held = HoldSettings();
                return 0;
            };
            Click(w.StartButton);
            _now = new DateTime(2026, 10, 16, 12, 1, 29, DateTimeKind.Local);
            w.AtHour.Value = 12;
            w.AtMinute.Value = 2;
            hold = true;
            try { Click(w.StartButton); }
            finally { held.Dispose(); }
            Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
            Assert.Equal("Shutdown.settings.json: not saved", w.MessageDetail.Text);
            hold = false;
            Click(w.RetryButton);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_replaced_schedule_that_stays_in_the_file_is_reported_when_the_new_one_fails() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            FileStream held = null;
            _runner.Result = a =>
            {
                if (a == "/a") return 0;
                held = HoldSettings();
                return 87;
            };
            w.ActShutdown.IsChecked = true;
            try { Click(w.StartButton); }
            finally { held.Dispose(); }
            Assert.Equal(Loc.I["ErrRunFailed"], w.MessageText.Text);
            Assert.Contains("87", w.MessageDetail.Text);
            Assert.Contains("Shutdown.settings.json: not saved", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.RetryButton.Visibility);
            Assert.Equal("Hibernate", _store.Load().PendingAction);
            _runner.Result = a => ShutdownRunner.ErrorNoShutdownInProgress;
            Click(w.RetryButton);
            Assert.Equal(Loc.I["MsgOldCancelled"], w.MessageText.Text);
            Assert.Equal(Visibility.Collapsed, w.RetryButton.Visibility);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_schedule_dropped_at_the_start_that_stays_in_the_file_is_reported_by_a_cancel() => Sta.Run(() =>
        {
            _control.Alive = false;
            _control.StartWorks = false;
            var s = new Settings { PendingAction = "Sleep", PendingDue = Due(30), PendingBoot = Marker };
            _store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            Assert.True(_store.Save(s));
            MainWindow w;
            // Held from the opening on, which would otherwise clear the file itself.
            using (HoldSettings())
            {
                w = Make(s);
                w.ApplyCommand(CommandLine.Parse(new[] { "--abort" }));
            }
            Assert.Equal(Loc.I["ErrAbortFailed"], w.MessageText.Text);
            Click(w.RetryButton);
            Assert.Null(_store.Load().PendingAction);
        });

        [Fact]
        public void A_new_schedule_gets_its_own_restart_of_the_runner() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _control.Alive = false;
            _now = _now.AddMinutes(1);
            w.OnTick();
            Assert.Equal(2, _control.Starts);
            Click(w.AbortButton);
            Click(w.StartButton);
            Assert.Equal(3, _control.Starts);
            _control.Alive = false;
            _now = _now.AddSeconds(20);
            w.OnTick();
            Assert.Equal(4, _control.Starts);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        [Fact]
        public void Moving_a_past_time_along_never_reports_an_error_in_between() => Sta.Run(() =>
        {
            var w = Make();
            _now = new DateTime(2026, 10, 16, 15, 30, 0, DateTimeKind.Local);
            w.ModeAt.IsChecked = true;
            Click(w.TomorrowChip);
            w.AtHour.Value = 10;
            w.AtMinute.Value = 0;
            var reported = new List<string>();
            DependencyPropertyDescriptor.FromProperty(AutomationProperties.HelpTextProperty, typeof(Button))
                .AddValueChanged(w.StartButton, (s, e) => reported.Add(AutomationProperties.GetHelpText(w.StartButton)));
            Click(w.TodayChip);
            Assert.Equal(15, w.AtHour.Value);
            Assert.InRange(w.AtMinute.Value, 31, 32);
            Assert.DoesNotContain(reported, t => !string.IsNullOrEmpty(t));
        });

        [Fact]
        public void Damaged_pending_action_is_not_restored() => Sta.Run(() =>
        {
            foreach (var action in new[] { "99", "-1" })
            {
                var s = new Settings { PendingAction = action, PendingDue = Due(30), PendingBoot = Marker, Action = "7" };
                var w = Make(s);
                Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
                Assert.Null(s.PendingAction);
                Assert.True(w.ActShutdown.IsChecked);
            }
        });

        [Fact]
        public void Only_the_preset_that_matches_the_countdown_is_checked() => Sta.Run(() =>
        {
            var w = Make();
            w.DurHours.Value = 0;
            w.DurMinutes.Value = 30;
            foreach (ToggleButton chip in w.Chips.Children)
                Assert.Equal(System.Windows.Automation.AutomationProperties.GetAutomationId(chip) == "Chip30", chip.IsChecked);

            w.DurHours.Value = 1;
            foreach (ToggleButton chip in w.Chips.Children)
                Assert.False(chip.IsChecked);
        });

        [Fact]
        public void Activating_a_preset_sets_its_duration_even_when_it_is_checked_already() => Sta.Run(() =>
        {
            var w = Make();
            foreach (ToggleButton chip in w.Chips.Children)
            {
                int minutes = int.Parse(System.Windows.Automation.AutomationProperties.GetAutomationId(chip).Substring("Chip".Length));
                w.DurHours.Value = 0;
                w.DurMinutes.Value = 45;
                var toggle = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(chip);
                toggle.Toggle();
                Assert.Equal(minutes, w.DurHours.Value * 60 + w.DurMinutes.Value);
                Assert.True(chip.IsChecked);
                // A second activation of the checked chip changes nothing and does not uncheck it.
                toggle.Toggle();
                Assert.Equal(minutes, w.DurHours.Value * 60 + w.DurMinutes.Value);
                Assert.True(chip.IsChecked);
            }
        });

        [Fact]
        public void Date_mode_moves_a_past_time_ahead_and_steps_days() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            Assert.Equal(Visibility.Visible, w.AtPanel.Visibility);
            Assert.Equal(Visibility.Visible, w.DateRow.Visibility);
            Assert.Equal(Visibility.Collapsed, w.CountdownPanel.Visibility);
            // Default is the next full 5 minutes one hour ahead.
            Assert.Equal(13, w.AtHour.Value);
            Assert.Equal(0, w.AtMinute.Value);
            Assert.False(w.PrevDay.IsEnabled);

            Click(w.NextDay);
            w.AtHour.Value = 11;
            Assert.True(w.StartButton.IsEnabled);
            // Date mode shows the time left; the countdown chips are hidden.
            Assert.Equal("in 23 h", w.ResultText.Text);
            Assert.Equal(Visibility.Collapsed, w.Chips.Visibility);
            Assert.True(w.PrevDay.IsEnabled);
            // Back to today, 11:00 has passed: the time moves up to the earliest valid minute instead.
            Click(w.PrevDay);
            Assert.True(w.StartButton.IsEnabled);
            Assert.NotEqual(Loc.I["ErrPast"], w.ResultText.Text);
            Assert.True(w.AtHour.Value * 60 + w.AtMinute.Value > _now.Hour * 60 + _now.Minute);
        });

        static void LoseFocus(NumberSpinner sp) =>
            sp.Box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, sp.Box, null)
            {
                RoutedEvent = Keyboard.LostKeyboardFocusEvent
            });

        [Fact]
        public void Typing_an_hour_that_is_past_today_waits_for_the_next_digit() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            // "1" alone is 01:00, long past; the "8" of "18" has to find the box as typed.
            w.AtHour.Box.Text = "1";
            Assert.Equal("1", w.AtHour.Box.Text);
            // The summary and Start already show where a commit lands, and the 1 s tick leaves the box alone.
            Assert.True(w.StartButton.IsEnabled);
            Assert.NotEqual(Loc.I["ErrPast"], w.ResultText.Text);
            w.OnTick();
            Assert.Equal("1", w.AtHour.Box.Text);
            w.AtHour.Box.Text = "18";
            Assert.Equal(18, w.AtHour.Value);
            Assert.Equal("18", w.AtHour.Box.Text);
            LoseFocus(w.AtHour);
            Assert.Equal(18, w.AtHour.Value);
            Assert.Equal(0, w.AtMinute.Value);
            Assert.Equal("in 6 h", w.ResultText.Text);
        });

        [Fact]
        public void Typing_minutes_inside_the_current_hour_waits_for_the_next_digit() => Sta.Run(() =>
        {
            _now = _now.AddMinutes(30);
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Value = 12;
            w.AtMinute.Box.Text = "4";
            Assert.Equal("4", w.AtMinute.Box.Text);
            w.AtMinute.Box.Text = "45";
            LoseFocus(w.AtMinute);
            Assert.Equal(12, w.AtHour.Value);
            Assert.Equal(45, w.AtMinute.Value);
            Assert.Equal("in 15 min", w.ResultText.Text);
        });

        [Fact]
        public void A_typed_past_time_snaps_when_it_is_committed() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Box.Text = "1";
            LoseFocus(w.AtHour);
            Assert.Equal(12, w.AtHour.Value);
            Assert.Equal(1, w.AtMinute.Value);
            Assert.Equal("12", w.AtHour.Box.Text);
            Assert.Equal("in 1 min", w.ResultText.Text);
            Assert.True(w.StartButton.IsEnabled);
        });

        [Fact]
        public void Start_with_a_typed_past_time_commits_it_first() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Box.Text = "1";
            Click(w.StartButton);
            Assert.Equal(12, w.AtHour.Value);
            Assert.Equal(1, w.AtMinute.Value);
            Assert.Equal(new[] { "/a", "/s /f /t 60 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Fact]
        public void Wheel_and_arrows_still_snap_a_past_time_at_once() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Box.Text = "18";
            LoseFocus(w.AtHour);
            for (int i = 0; i < 8; i++) Click(w.AtHour.DownButton);
            Assert.Equal(12, w.AtHour.Value);
            Assert.True(w.AtHour.Value * 60 + w.AtMinute.Value > _now.Hour * 60 + _now.Minute);
        });

        [Fact]
        public void Date_mode_summary_reads_the_time_left_in_whole_minutes() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            _now = _now.AddMilliseconds(400);
            w.OnTick();
            Assert.Equal("in 1 h", w.ResultText.Text);
            _now = _now.AddMinutes(30);
            w.OnTick();
            Assert.Equal("in 30 min", w.ResultText.Text);
        });

        static void CommitMinutes(MainWindow w, string text)
        {
            var box = w.DurMinutes.Box;
            box.Text = text;
            box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null)
            {
                RoutedEvent = Keyboard.LostKeyboardFocusEvent
            });
        }

        [Theory]
        [InlineData("90", 1, 30, "30", true)]
        [InlineData("5999", 99, 59, "59", false)]
        public void Typed_minutes_carry_into_hours_on_commit(string text, int hours, int minutes, string display, bool today) => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 0 });
            Assert.Equal(4, w.DurMinutes.Box.MaxLength);
            Assert.Equal(3, w.DurHours.Box.MaxLength);
            Assert.Equal(2, w.AtHour.Box.MaxLength);
            Assert.Equal(2, w.AtMinute.Box.MaxLength);
            CommitMinutes(w, text);
            Assert.Equal(hours, w.DurHours.Value);
            Assert.Equal(minutes, w.DurMinutes.Value);
            Assert.Equal(display, w.DurMinutes.Box.Text);
            var end = _now.AddHours(hours).AddMinutes(minutes);
            Assert.Equal((today ? "Today" : Loc.I.DateText(end)) + " at " + Loc.I.TimeText(end), w.ResultText.Text);
            var saved = _store.Load();
            Assert.Equal(hours, saved.Hours);
            Assert.Equal(minutes, saved.Minutes);
        });

        [Fact]
        public void Countdown_summary_previews_the_full_uncommitted_minutes() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 0, Minutes = 0 });
            // A stored 0 min loads as the shortest countdown.
            Assert.Equal(1, w.DurMinutes.Value);
            w.DurMinutes.Box.Text = "9";
            Assert.Equal("Today at " + Loc.I.TimeText(_now.AddMinutes(9)), w.ResultText.Text);
            w.DurMinutes.Box.Text = "90";
            Assert.Equal("Today at " + Loc.I.TimeText(_now.AddMinutes(90)), w.ResultText.Text);
            Assert.True(w.StartButton.IsEnabled);
            Assert.Equal("90", w.DurMinutes.Box.Text);
            Assert.Equal(0, w.DurHours.Value);
            Assert.Equal(9, w.DurMinutes.Value);
        });

        [Fact]
        public void Closing_commits_and_saves_minutes_without_a_focus_change() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 0, Minutes = 9 });
            w.DurMinutes.Box.Text = "90";
            w.Close();
            _windows.Remove(w);

            var saved = _store.Load();
            Assert.Equal(1, saved.Hours);
            Assert.Equal(30, saved.Minutes);
        });

        [Fact]
        public void Starting_commits_pending_minutes_without_a_focus_change() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 0, Minutes = 0 });
            w.DurMinutes.Box.Text = "90";
            Assert.True(w.StartButton.IsEnabled);
            Click(w.StartButton);

            Assert.Equal(1, w.DurHours.Value);
            Assert.Equal(30, w.DurMinutes.Value);
            Assert.Equal(new[] { "/a", "/s /f /t 5400 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
        });

        [Theory]
        [InlineData(0, 59, true, 1, 0)]
        [InlineData(1, 0, false, 0, 59)]
        [InlineData(0, 1, false, 0, 1)]
        public void Minute_arrows_carry_or_borrow_hours(int hours, int minutes, bool up, int expectedHours, int expectedMinutes) => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = hours, Minutes = minutes });
            Click(up ? w.DurMinutes.UpButton : w.DurMinutes.DownButton);
            Assert.Equal(expectedHours, w.DurHours.Value);
            Assert.Equal(expectedMinutes, w.DurMinutes.Value);
        });

        [Theory]
        [InlineData(0, 55, Key.PageUp, 1, 5)]
        [InlineData(0, 59, Key.PageUp, 1, 9)]
        [InlineData(1, 0, Key.PageDown, 0, 50)]
        [InlineData(0, 5, Key.PageDown, 0, 1)]
        public void Minute_page_keys_carry_or_borrow_the_full_step(int hours, int minutes, Key key, int expectedHours, int expectedMinutes) => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = hours, Minutes = minutes });
            using (var source = new HwndSource(new HwndSourceParameters()))
            {
                var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                w.DurMinutes.Box.RaiseEvent(e);
                Assert.True(e.Handled);
            }
            Assert.Equal(expectedHours, w.DurHours.Value);
            Assert.Equal(expectedMinutes, w.DurMinutes.Value);
        });

        [Theory]
        [InlineData(null)]
        [InlineData("90")]
        public void Minute_carry_past_the_hour_limit_keeps_the_duration_and_shows_info(string text) => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 999, Minutes = 59 });
            string summary = w.ResultText.Text;
            if (text == null) Click(w.DurMinutes.UpButton);
            else
            {
                w.DurMinutes.Box.Text = text;
                Assert.False(w.StartButton.IsEnabled);
                Assert.Equal(Loc.I["ErrTooLong"], w.ResultText.Text);
                using (var source = new HwndSource(new HwndSourceParameters()))
                {
                    var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    w.DurMinutes.Box.RaiseEvent(enter);
                    Assert.True(enter.Handled);
                }
            }

            Assert.Equal(999, w.DurHours.Value);
            Assert.Equal(59, w.DurMinutes.Value);
            Assert.Equal("59", w.DurMinutes.Box.Text);
            Assert.Equal(summary, w.ResultText.Text);
            Assert.True(w.StartButton.IsEnabled);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Loc.I["ErrTooLong"], w.MessageText.Text);
            Assert.Equal(Visibility.Collapsed, w.CopyButton.Visibility);
            Assert.Empty(_runner.Calls);

            Click(w.DismissButton);
            w.OnTick();
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            w.Close();
            _windows.Remove(w);
            var saved = _store.Load();
            Assert.Equal(999, saved.Hours);
            Assert.Equal(59, saved.Minutes);
        });

        [Fact]
        public void Time_change_refreshes_the_ui_on_the_dispatcher() => Sta.Run(() =>
        {
            var w = Make();
            w.ResultText.Text = "stale";
            w.OnTimeChanged(null, EventArgs.Empty);
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            Assert.NotEqual("stale", w.ResultText.Text);
        });

        [Fact]
        public void Start_is_the_default_button_and_the_result_line_is_a_polite_live_region() => Sta.Run(() =>
        {
            var w = Make();
            Assert.True(w.StartButton.IsDefault);
            Assert.Equal(System.Windows.Automation.AutomationLiveSetting.Polite,
                System.Windows.Automation.AutomationProperties.GetLiveSetting(w.ResultText));
        });

        [Fact]
        public void Messages_are_an_assertive_live_region() => Sta.Run(() =>
        {
            var w = Make();
            Assert.Equal(System.Windows.Automation.AutomationLiveSetting.Assertive,
                System.Windows.Automation.AutomationProperties.GetLiveSetting(w.MessageText));
            w.ShowError("ErrStart", "x", false);
            Assert.Equal("x", w.MessageDetail.Text);
        });

        [Fact]
        public void Theme_override_ignores_case() => Sta.Run(() =>
        {
            var before = Theme.Override;
            try
            {
                Theme.Override = "DARK";
                Theme.Apply(new ResourceDictionary());
                Assert.True(Theme.IsDark);
                Theme.Override = "Light";
                Theme.Apply(new ResourceDictionary());
                Assert.False(Theme.IsDark);
            }
            finally { Theme.Override = before; Theme.Apply(Application.Current.Resources); }
        });

        [Fact]
        public void Accent_fill_carries_white_text_in_both_themes() => Sta.Run(() =>
        {
            var before = Theme.Override;
            try
            {
                foreach (var t in new[] { "dark", "light" })
                {
                    Theme.Override = t;
                    var res = new ResourceDictionary();
                    Theme.Apply(res);
                    Assert.Equal(System.Windows.Media.Colors.White, ((System.Windows.Media.SolidColorBrush)res["AccentText"]).Color);
                    Assert.Equal(Theme.AccentPalette()[4], ((System.Windows.Media.SolidColorBrush)res["Accent"]).Color);
                }
            }
            finally { Theme.Override = before; Theme.Apply(Application.Current.Resources); }
        });

        [Fact]
        public void Target_summary_is_neutral_text_not_accent() => Sta.Run(() =>
        {
            var w = Make();
            Assert.Same(Application.Current.Resources["Text"], w.ResultText.Foreground);
        });

        [Fact]
        public void Language_change_rerenders_live() => Sta.Run(() =>
        {
            var w = Make();
            Assert.Equal("Schedule shutdown", w.StartText.Text);
            Assert.Equal("Extend15", AutomationProperties.GetAutomationId(w.Extend15Button));
            Assert.Equal("Extend60", AutomationProperties.GetAutomationId(w.Extend60Button));
            Assert.Equal("+15 min", w.Extend15Button.Content);
            Assert.Equal("+1 h", w.Extend60Button.Content);
            Assert.Equal("Postpone by 15 minutes", AutomationProperties.GetName(w.Extend15Button));
            Assert.Equal("Postpone by 1 hour", AutomationProperties.GetName(w.Extend60Button));
            Loc.I.Apply("de");
            Assert.Equal("Herunterfahren planen", w.StartText.Text);
            Assert.Equal("Stunden", w.DurHours.CaptionText.Text);
            Assert.Equal("+15 Min.", w.Extend15Button.Content);
            Assert.Equal("+1 Std.", w.Extend60Button.Content);
            Assert.Equal("Um 15 Minuten verschieben", AutomationProperties.GetName(w.Extend15Button));
            Assert.Equal("Um 1 Stunde verschieben", AutomationProperties.GetName(w.Extend60Button));
            Loc.I.Apply("en");
            Assert.Equal("Schedule shutdown", w.StartText.Text);
        });

        [Fact]
        public void System_language_follows_the_ui_culture()
        {
            Assert.Equal("de", Loc.Resolve(System.Globalization.CultureInfo.GetCultureInfo("de-AT")));
            Assert.Equal("en", Loc.Resolve(System.Globalization.CultureInfo.GetCultureInfo("fr-FR")));
            Assert.Equal("en", Loc.Resolve(System.Globalization.CultureInfo.GetCultureInfo("en-GB")));
        }

        [Fact]
        public void Spinner_clamps_and_wraps() => Sta.Run(() =>
        {
            var w = Make();
            w.DurMinutes.Value = 75;
            Assert.Equal(59, w.DurMinutes.Value);
            w.AtHour.Value = 24;
            Assert.Equal(23, w.AtHour.Value);
            w.AtMinute.Value = -1;
            Assert.Equal(0, w.AtMinute.Value);
        });

        [Fact]
        public void Spinner_wraps_only_when_stepping() => Sta.Run(() =>
        {
            var w = Make();
            w.AtMinute.Value = 59;
            Click(w.AtMinute.UpButton);
            Assert.Equal(0, w.AtMinute.Value);
            Click(w.AtMinute.DownButton);
            Assert.Equal(59, w.AtMinute.Value);
        });

        [Fact]
        public void Text_fields_open_the_app_styled_menu() => Sta.Run(() =>
        {
            var w = Make();
            var res = Application.Current.Resources;
            Assert.IsType<Style>(res[typeof(ContextMenu)]);
            Assert.IsType<Style>(res[typeof(MenuItem)]);
            Assert.IsType<Style>(res[MenuItem.SeparatorStyleKey]);

            var readOnly = (ContextMenu)res["ReadOnlyTextMenu"];
            Assert.Same(readOnly, w.MessageText.ContextMenu);
            Assert.Same(readOnly, w.MessageDetail.ContextMenu);
            foreach (var sp in new[] { w.DurHours, w.DurMinutes, w.AtHour, w.AtMinute })
                Assert.Same(res["EditTextMenu"], sp.Box.ContextMenu);

            var copy = (MenuItem)readOnly.Items[0];
            var selectAll = (MenuItem)readOnly.Items[1];
            Assert.Equal("Copy", copy.Header);
            Assert.Equal("Select all", selectAll.Header);
            Loc.I.Apply("de");
            Assert.Equal("Alles auswählen", selectAll.Header);
            Loc.I.Apply("en");

            // The entries act on the field that was right-clicked.
            w.ShowError("ErrStart", "detail text", false);
            readOnly.PlacementTarget = w.MessageDetail;
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
            Assert.Same(w.MessageDetail, selectAll.CommandTarget);
            ((RoutedCommand)selectAll.Command).Execute(null, selectAll.CommandTarget);
            Assert.Equal("detail text", w.MessageDetail.SelectedText);
            Assert.True(((RoutedCommand)copy.Command).CanExecute(null, copy.CommandTarget));
        });

        [Fact]
        public void Real_runner_is_blocked_in_tests()
        {
            Sta.Run(() => { });
            Assert.Throws<InvalidOperationException>(() => new ShutdownRunner().Run("/a"));
        }

        [Fact]
        public void Due_app_timed_schedule_leaves_a_tray_window_alone() => Sta.Run(() =>
        {
            var previousShow = MainWindow.ShowNoActivate;
            var previousFlash = MainWindow.Flash;
            var flashes = new List<Window>();
            MainWindow.ShowNoActivate = MainWindow.ShowWithoutFocus;
            MainWindow.Flash = flashes.Add;
            try
            {
                var w = Make();
                var tray = new FakeTray();
                w.CreateTrayIcon = tray.Create;
                w.ShowActivated = false;
                ShowOffScreen(w);
                w.ActSleep.IsEnabled = true;
                w.ActSleep.IsChecked = true;
                Click(w.StartButton);
                w.WindowState = WindowState.Minimized;
                Assert.True(w.IsInTray);

                // The runner process suspends the PC; the window has nothing to run or report.
                _now = _now.AddHours(1);
                w.OnTick();

                Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
                Assert.True(w.IsInTray);
                Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
                Assert.Empty(flashes);
            }
            finally
            {
                MainWindow.ShowNoActivate = previousShow;
                MainWindow.Flash = previousFlash;
            }
        });
    }
}
