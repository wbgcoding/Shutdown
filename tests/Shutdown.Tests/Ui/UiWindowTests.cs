using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>Window behaviour beyond WindowTests: restore, persistence, texts, messages, input errors.</summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class UiWindowTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownUiTests-" + Guid.NewGuid().ToString("N"));
        DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        readonly FakeRunner _runner = new FakeRunner();
        SettingsStore _store;
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 7, 0, 0, DateTimeKind.Local).ToUniversalTime();
        const string Marker = "boot:7";
        string _marker = Marker;
        readonly List<MainWindow> _windows = new List<MainWindow>();

        TimeSpan UptimeNow => _now.ToUniversalTime() - Boot;
        long Due(double minutesFromNow) => (long)(UptimeNow + TimeSpan.FromMinutes(minutesFromNow)).TotalMilliseconds;
        string SettingsFile => Path.Combine(_dir, SettingsStore.FileName);

        readonly FakeRunnerControl _control = new FakeRunnerControl();

        public UiWindowTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.Close();
                TestEnvironment.RestoreWindowSeams();
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

        MainWindow Make(Settings s = null)
        {
            // A close with a schedule must really close here; the question has its own tests.
            s = s ?? new Settings();
            s.ConfirmClose = false;
            Loc.I.Apply("en");
            MainWindow.Uptime = () => UptimeNow;
            MainWindow.BootMarker = () => _marker;
            _store = new SettingsStore(SettingsFile);
            var w = new MainWindow(_store, s, _runner, _control, () => _now);
            _windows.Add(w);
            return w;
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        static IEnumerable<DependencyObject> Walk(DependencyObject root)
        {
            yield return root;
            foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var d in Walk(c)) yield return d;
        }

        static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
            Walk(root).OfType<T>().First(d => AutomationProperties.GetAutomationId(d) == id);

        // ---- restore from settings ----

        [Fact]
        public void Building_the_window_writes_no_settings_file() => Sta.Run(() =>
        {
            Make();
            Assert.False(File.Exists(SettingsFile));
        });

        [Theory]
        [InlineData("Restart", "Restart")]
        [InlineData("Shutdown", "Shutdown")]
        [InlineData("Foo", "Shutdown")]
        [InlineData("1", "Shutdown")]
        [InlineData("2", "Shutdown")]
        [InlineData("3", "Shutdown")]
        [InlineData("42", "Shutdown")]
        [InlineData("restart", "Shutdown")]
        [InlineData("", "Shutdown")]
        [InlineData(null, "Shutdown")]
        public void Stored_action_is_restored_or_falls_back_to_shutdown(string stored, string expected) => Sta.Run(() =>
        {
            var w = Make(new Settings { Action = stored });
            Assert.Equal(expected == "Restart", w.ActRestart.IsChecked == true);
            Assert.Equal(expected == "Shutdown", w.ActShutdown.IsChecked == true);
            Assert.NotEqual(true, w.ActHibernate.IsChecked);
            Assert.NotEqual(true, w.ActSleep.IsChecked);
        });

        [Fact]
        public void Stored_hibernate_is_restored_only_when_the_pc_allows_it() => Sta.Run(() =>
        {
            bool allowed = Make().ActHibernate.IsEnabled;
            var w = Make(new Settings { Action = "Hibernate" });
            Assert.Equal(allowed, w.ActHibernate.IsChecked == true);
            Assert.Equal(!allowed, w.ActShutdown.IsChecked == true);
        });

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void An_unavailable_action_is_disabled_and_hidden_without_an_info_badge(bool sleep, bool allowed) => Sta.Run(() =>
        {
            var previousHibernate = MainWindow.HibernateAllowed;
            var previousSleep = MainWindow.SleepAllowed;
            MainWindow.HibernateAllowed = () => true;
            MainWindow.SleepAllowed = () => true;
            if (sleep) MainWindow.SleepAllowed = () => allowed;
            else MainWindow.HibernateAllowed = () => allowed;
            try
            {
                string action = sleep ? "Sleep" : "Hibernate";
                var w = Make(new Settings { Action = action });
                var segment = sleep ? w.ActSleep : w.ActHibernate;
                Assert.Equal(allowed, segment.IsEnabled);
                Assert.Equal(allowed ? Visibility.Visible : Visibility.Collapsed, segment.Visibility);
                Assert.Equal(allowed, segment.IsChecked == true);
                Assert.Equal(!allowed, w.ActShutdown.IsChecked == true);
                // The tip is the plain action text in both states; the unavailable text is only for command errors.
                string help = Loc.I["Tip" + action];
                Assert.Equal(help, segment.ToolTip);
                Assert.Equal(help, AutomationProperties.GetHelpText(segment));
                Assert.DoesNotContain(Walk(w), d => AutomationProperties.GetAutomationId(d) is string id && id.EndsWith("Info") && id.StartsWith(action));
            }
            finally
            {
                MainWindow.HibernateAllowed = previousHibernate;
                MainWindow.SleepAllowed = previousSleep;
            }
        });

        [Fact]
        public void The_mode_area_clip_includes_the_card_padding_overhang() => Sta.Run(() =>
        {
            var w = Make();
            var overhang = w.ModeArea.ClipOverhang;
            Assert.Equal(new Thickness(12, 0, 12, 10), overhang);
            var rect = w.ModeArea.ClipRect(new Size(200, 80));
            Assert.Equal(new Rect(-12, 0, 224, 90), rect);
            Assert.Equal(new Rect(0, 0, 50, 20), new SmoothHeight().ClipRect(new Size(50, 20)));
        });

        static (int Row, int Column, int Span) Cell(UIElement e) => (Grid.GetRow(e), Grid.GetColumn(e), Grid.GetColumnSpan(e));

        [Theory]
        [InlineData(false, "Hibernate")]
        [InlineData(true, "Sleep")]
        [InlineData(false, "Sleep")]
        [InlineData(true, "Hibernate")]
        public void One_hidden_action_leaves_three_and_the_last_spans_both_columns(bool hideSleep, string stored) => Sta.Run(() =>
        {
            var previousHibernate = MainWindow.HibernateAllowed;
            var previousSleep = MainWindow.SleepAllowed;
            MainWindow.HibernateAllowed = () => hideSleep;
            MainWindow.SleepAllowed = () => !hideSleep;
            try
            {
                var w = Make(new Settings { Action = stored });
                var grid = Assert.IsType<Grid>(w.ActShutdown.Parent);
                Assert.Same(grid, w.ActionGrid);
                var hidden = hideSleep ? w.ActSleep : w.ActHibernate;
                var shown = hideSleep ? w.ActHibernate : w.ActSleep;
                Assert.Equal(Visibility.Collapsed, hidden.Visibility);
                Assert.False(hidden.IsEnabled);
                Assert.Equal(3, grid.Children.Cast<UIElement>().Count(c => c.Visibility == Visibility.Visible));
                Assert.Equal((0, 0, 1), Cell(w.ActShutdown));
                Assert.Equal((0, 1, 1), Cell(w.ActRestart));
                Assert.Equal((1, 0, 2), Cell(shown));
                // A stored action that is not offered falls back to Shutdown.
                bool storedHidden = stored == (hideSleep ? "Sleep" : "Hibernate");
                Assert.Equal(storedHidden, w.ActShutdown.IsChecked == true);
                Assert.Equal(!storedHidden, shown.IsChecked == true);
            }
            finally
            {
                MainWindow.HibernateAllowed = previousHibernate;
                MainWindow.SleepAllowed = previousSleep;
            }
        });

        [Fact]
        public void Both_actions_hidden_leave_shutdown_and_restart_on_one_row() => Sta.Run(() =>
        {
            var previousHibernate = MainWindow.HibernateAllowed;
            var previousSleep = MainWindow.SleepAllowed;
            MainWindow.HibernateAllowed = () => false;
            MainWindow.SleepAllowed = () => false;
            try
            {
                var w = Make(new Settings { Action = "Hibernate" });
                Assert.Equal(Visibility.Collapsed, w.ActHibernate.Visibility);
                Assert.Equal(Visibility.Collapsed, w.ActSleep.Visibility);
                Assert.Equal((0, 0, 1), Cell(w.ActShutdown));
                Assert.Equal((0, 1, 1), Cell(w.ActRestart));
                Assert.True(w.ActShutdown.IsChecked == true);
                LayOut(w);
                // The row below is empty: the card is not taller than the two actions need.
                Assert.Equal(w.ActShutdown.ActualHeight, w.ActionGrid.ActualHeight, 1);
            }
            finally
            {
                MainWindow.HibernateAllowed = previousHibernate;
                MainWindow.SleepAllowed = previousSleep;
            }
        });

        /// <summary>Text of a TextBlock built from inlines (its Text property stays empty then); a line break reads as "\n".</summary>
        internal static string InlineText(TextBlock block) =>
            string.Concat(block.Inlines.Select(i => i is System.Windows.Documents.Run r ? r.Text : i is System.Windows.Documents.LineBreak ? "\n" : ""));

        static void LayOut(MainWindow w)
        {
            var root = Assert.IsAssignableFrom<FrameworkElement>(w.Content);
            double clientWidth = w.Width - w.BorderThickness.Left - w.BorderThickness.Right;
            root.Measure(new Size(clientWidth, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, clientWidth, root.DesiredSize.Height));
            root.UpdateLayout();
            // Runs the slider's deferred selection update.
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            root.UpdateLayout();
        }

        static Rect BoundsIn(SelectionSlider slider, ToggleButton toggle)
        {
            var part = (FrameworkElement)toggle.Template.FindName("Bd", toggle);
            return part.TransformToAncestor(slider).TransformBounds(new Rect(part.RenderSize));
        }

        [Fact]
        public void Selection_shape_follows_the_checked_segment() => Sta.Run(() =>
        {
            var w = Make();
            LayOut(w);
            var slider = Assert.IsType<SelectionSlider>(((FrameworkElement)w.ActShutdown.Parent).Parent);
            Assert.True(slider.IndicatorShown);
            Assert.Equal(BoundsIn(slider, w.ActShutdown), slider.IndicatorRect);

            w.ActRestart.IsChecked = true;
            LayOut(w);
            Assert.Equal(BoundsIn(slider, w.ActRestart), slider.IndicatorTarget);
            Assert.Equal(slider.IndicatorTarget, slider.IndicatorRect);
            // The slider paints the accent; the checked segment itself stays see-through.
            var bd = (Border)w.ActRestart.Template.FindName("Bd", w.ActRestart);
            Assert.Equal(0, ((SolidColorBrush)bd.Background).Color.A);
        });

        [Fact]
        public void Selection_shape_follows_the_matching_chip_and_hides_without_one() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 0, Minutes = 30 });
            LayOut(w);
            var slider = Assert.IsType<SelectionSlider>(w.Chips.Parent);
            Assert.NotNull(slider.ItemFill);
            var chip30 = w.Chips.Children.Cast<ToggleButton>().Single(c => AutomationProperties.GetAutomationId(c) == "Chip30");
            Assert.True(slider.IndicatorShown);
            Assert.Equal(BoundsIn(slider, chip30), slider.IndicatorRect);

            w.DurMinutes.Value = 31;
            LayOut(w);
            Assert.False(slider.IndicatorShown);
        });

        [Theory]
        [InlineData("At", true)]
        [InlineData("Countdown", false)]
        [InlineData("Bogus", false)]
        [InlineData("at", false)]
        [InlineData(null, false)]
        public void Stored_mode_is_restored_or_falls_back_to_countdown(string stored, bool at) => Sta.Run(() =>
        {
            var w = Make(new Settings { Mode = stored });
            Assert.Equal(at, w.ModeAt.IsChecked == true);
            Assert.Equal(!at, w.ModeCountdown.IsChecked == true);
            Assert.Equal(at ? Visibility.Visible : Visibility.Collapsed, w.AtPanel.Visibility);
            Assert.Equal(at ? Visibility.Collapsed : Visibility.Visible, w.CountdownPanel.Visibility);
            Assert.Equal(at ? Visibility.Visible : Visibility.Collapsed, w.DateRow.Visibility);
            Assert.Equal(at ? Visibility.Collapsed : Visibility.Visible, w.Chips.Visibility);
        });

        [Theory]
        [InlineData(-3, -1, 0, 1)]
        [InlineData(0, 0, 0, 1)]
        [InlineData(999, 59, 999, 59)]
        [InlineData(2, 30, 2, 30)]
        [InlineData(2, 90, 3, 30)]
        [InlineData(0, 6000, 100, 0)]
        public void Stored_duration_normalizes_minutes_and_caps_hours(int h, int m, int eh, int em) => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = h, Minutes = m });
            Assert.Equal(eh, w.DurHours.Value);
            Assert.Equal(em, w.DurMinutes.Value);
            Assert.True(w.StartButton.IsEnabled);
        });

        [Fact]
        public void An_oversized_stored_duration_loads_at_the_limit_with_info() => Sta.Run(() =>
        {
            // Above the ten-year Windows limit; anything below it may come from the command line and is kept.
            var w = Make(new Settings { Hours = 90000, Minutes = 75 });
            Assert.Equal(87600, w.DurHours.Value);
            Assert.Equal(0, w.DurMinutes.Value);
            Assert.True(w.StartButton.IsEnabled);
            Assert.Equal(Loc.I["ErrTooLong"], w.MessageText.Text);
        });

        [Theory]
        [InlineData(12, 0, 13, 0, 0)]
        [InlineData(12, 3, 13, 5, 0)]
        [InlineData(12, 56, 14, 0, 0)]
        [InlineData(12, 5, 13, 5, 0)]
        [InlineData(23, 30, 0, 30, 1)]
        [InlineData(23, 58, 1, 0, 1)]
        public void Date_mode_starts_an_hour_ahead_rounded_up_to_five_minutes(int h, int m, int eh, int em, int dayShift) => Sta.Run(() =>
        {
            _now = new DateTime(2026, 10, 16, h, m, 0, DateTimeKind.Local);
            var w = Make();
            Assert.Equal(eh, w.AtHour.Value);
            Assert.Equal(em, w.AtMinute.Value);
            Assert.Equal(Loc.I.DateText(_now.Date.AddDays(dayShift)), w.DateLabel.Text);
        });

        // ---- window position ----

        static bool OnScreen(double left, double top) =>
            (bool)typeof(MainWindow).GetMethod("OnScreen", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { left, top });

        [Fact]
        public void Position_check_accepts_the_virtual_screen_with_a_margin() => Sta.Run(() =>
        {
            double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
            double w = SystemParameters.VirtualScreenWidth, h = SystemParameters.VirtualScreenHeight;
            if (w < 300 || h < 300) return;
            // Only the rectangle counts here: with monitors of different sizes its corners may be on none of them.
            MainWindow.ShownByMonitor = p => true;
            Assert.True(OnScreen(l, t));
            Assert.True(OnScreen(l - 50, t - 10));
            Assert.False(OnScreen(l - 51, t));
            Assert.False(OnScreen(l, t - 11));
            Assert.True(OnScreen(l + w - 101, t + h - 101));
            Assert.False(OnScreen(l + w - 100, t));
            Assert.False(OnScreen(l, t + h - 100));
        });

        [Fact]
        public void A_stored_position_on_screen_is_restored() => Sta.Run(() =>
        {
            if (SystemParameters.PrimaryScreenWidth < 300 || SystemParameters.PrimaryScreenHeight < 300) return;
            // The main monitor starts at 0, 0 however the others are arranged.
            var w = Make(new Settings { Left = 20, Top = 30 });
            Assert.Equal(WindowStartupLocation.Manual, w.WindowStartupLocation);
            Assert.Equal(20, w.Left);
            Assert.Equal(30, w.Top);
        });

        [Fact]
        public void A_stored_position_off_screen_is_ignored() => Sta.Run(() =>
        {
            double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
            var w = Make(new Settings { Left = l + SystemParameters.VirtualScreenWidth + 500, Top = t });
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
        });

        [Fact]
        public void A_stored_position_in_a_gap_between_the_monitors_is_ignored() => Sta.Run(() =>
        {
            double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
            if (SystemParameters.VirtualScreenWidth < 300 || SystemParameters.VirtualScreenHeight < 300) return;
            // Like a smaller monitor that starts lower: the first 100 units from the top show nothing there.
            MainWindow.ShownByMonitor = p => p.Y >= t + 100;
            var w = Make(new Settings { Left = l + 20, Top = t + 30 });
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
            w = Make(new Settings { Left = l + 20, Top = t + 100 });
            Assert.Equal(WindowStartupLocation.Manual, w.WindowStartupLocation);
        });

        [Fact]
        public void Every_monitor_is_found_and_the_place_beside_all_of_them_is_not() => Sta.Run(() =>
        {
            Assert.True(Monitors.Cover(new Point(1, 1)));
            Assert.True(Monitors.Cover(new Point(SystemParameters.PrimaryScreenWidth - 2, SystemParameters.PrimaryScreenHeight - 2)));
            Assert.False(Monitors.Cover(new Point(SystemParameters.VirtualScreenLeft - 20, 1)));
            Assert.False(Monitors.Cover(new Point(1, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight + 20)));
        });

        [Fact]
        public void A_place_saved_in_pixels_is_taken_whatever_the_units_say() => Sta.Run(() =>
        {
            MainWindow.PixelShown = (x, y) => true;
            // The units of another monitor's scale: they would lead somewhere else.
            var w = Make(new Settings { Left = 20, Top = 30, PixelLeft = -25000, PixelTop = -24000 });
            OffScreen.Show(w);
            Assert.True(WindowPlace.TryRead(w, w.Top, out int left, out int top));
            Assert.Equal(-25000, left);
            Assert.Equal(-24000, top);
        });

        [Fact]
        public void The_place_is_saved_in_pixels_beside_the_units() => Sta.Run(() =>
        {
            var w = Make();
            OffScreen.Show(w);
            w.DurHours.Value = 2;
            var s = _store.Load();
            Assert.True(WindowPlace.TryRead(w, w.Top, out int left, out int top));
            Assert.Equal(left, s.PixelLeft);
            Assert.Equal(top, s.PixelTop);
            Assert.Equal(w.Left, s.Left);
            Assert.Equal(w.Top, s.Top);
        });

        [Fact]
        public void A_top_above_the_window_is_read_in_the_scale_of_its_monitor() => Sta.Run(() =>
        {
            var w = Make();
            OffScreen.Show(w);
            double scale = PresentationSource.FromVisual(w).CompositionTarget.TransformToDevice.M22;
            Assert.True(WindowPlace.TryRead(w, w.Top, out _, out int top));
            Assert.True(WindowPlace.TryRead(w, w.Top + 40, out _, out int home));
            Assert.Equal((int)Math.Round(40 * scale), home - top);
        });

        [Fact]
        public void A_place_in_pixels_no_monitor_shows_is_ignored() => Sta.Run(() =>
        {
            MainWindow.PixelShown = (x, y) => false;
            var w = Make(new Settings { Left = 20, Top = 30, PixelLeft = 20, PixelTop = 30 });
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
            // The title bar has to be on a monitor, not just the corner.
            MainWindow.PixelShown = (x, y) => y >= 100;
            w = Make(new Settings { PixelLeft = 20, PixelTop = 30 });
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
            w = Make(new Settings { PixelLeft = 20, PixelTop = 100 });
            Assert.Equal(WindowStartupLocation.Manual, w.WindowStartupLocation);
        });

        [Fact]
        public void Half_a_stored_position_is_ignored() => Sta.Run(() =>
        {
            var w = Make(new Settings { Left = SystemParameters.VirtualScreenLeft + 10 });
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
            w = Make(new Settings { Top = SystemParameters.VirtualScreenTop + 10 });
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
        });

        // ---- persistence ----

        [Fact]
        public void Changing_the_inputs_saves_them() => Sta.Run(() =>
        {
            var w = Make();
            w.ActRestart.IsChecked = true;
            var s = _store.Load();
            Assert.Equal("Restart", s.Action);
            w.ModeAt.IsChecked = true;
            Assert.Equal("At", _store.Load().Mode);
            w.ModeCountdown.IsChecked = true;
            Assert.Equal("Countdown", _store.Load().Mode);
            w.DurHours.Value = 4;
            w.DurMinutes.Value = 25;
            s = _store.Load();
            Assert.Equal(4, s.Hours);
            Assert.Equal(25, s.Minutes);
        });

        [Fact]
        public void The_clock_fields_are_not_saved() => Sta.Run(() =>
        {
            var w = Make();
            w.DurHours.Value = 2;
            w.ModeAt.IsChecked = true;
            var before = File.ReadAllText(SettingsFile);
            w.AtHour.Value = 15;
            w.AtMinute.Value = 7;
            Assert.Equal(15, w.AtHour.Value);
            Assert.Equal(before, File.ReadAllText(SettingsFile));
            Assert.Equal(2, _store.Load().Hours);
        });

        [Fact]
        public void An_unshown_window_saves_no_position() => Sta.Run(() =>
        {
            var w = Make();
            w.DurHours.Value = 2;
            var s = _store.Load();
            Assert.Null(s.Left);
            Assert.Null(s.Top);
        });

        [Fact]
        public void Closing_saves_the_inputs_again() => Sta.Run(() =>
        {
            var w = Make();
            w.DurHours.Value = 5;
            File.Delete(SettingsFile);
            w.Close();
            _windows.Remove(w);
            Assert.True(File.Exists(SettingsFile));
            Assert.Equal(5, _store.Load().Hours);
        });

        [Fact]
        public void A_click_saves_after_a_pause_and_closing_saves_at_once() => Sta.Run(() =>
        {
            var before = MainWindow.InputSaveDelay;
            try
            {
                MainWindow.InputSaveDelay = TimeSpan.FromHours(1);
                var w = Make();
                w.ActRestart.IsChecked = true;
                Assert.NotEqual("Restart", _store.Load().Action);
                w.Close();
                _windows.Remove(w);
                Assert.Equal("Restart", _store.Load().Action);
            }
            finally { MainWindow.InputSaveDelay = before; }
        });

        [Fact]
        public void A_time_that_moves_on_with_the_clock_writes_no_settings_file() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Value = 12;
            w.AtMinute.Value = 30;
            File.Delete(SettingsFile);

            _now = _now.AddMinutes(45);
            w.OnTick();

            Assert.True(w.AtHour.Value * 60 + w.AtMinute.Value > 12 * 60 + 45, "the time did not move on");
            Assert.False(File.Exists(SettingsFile));
        });

        [Fact]
        public void A_change_made_as_the_time_moves_on_is_still_saved() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Value = 12;
            w.AtMinute.Value = 30;
            _now = _now.AddMinutes(45);

            // The clock has passed the shown time and no tick has run yet: this click moves it on too.
            w.ActRestart.IsChecked = true;

            Assert.True(w.AtHour.Value * 60 + w.AtMinute.Value > 12 * 60 + 45, "the time did not move on");
            Assert.Equal("Restart", _store.Load().Action);
        });

        [Fact]
        public void A_started_schedule_without_a_boot_marker_is_stored_as_unknown() => Sta.Run(() =>
        {
            _marker = null;
            var w = Make();
            Click(w.StartButton);
            Assert.Equal("unknown", _store.Load().PendingBoot);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        [Fact]
        public void A_stored_schedule_with_an_empty_boot_marker_is_dropped() => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = "Shutdown", PendingDue = Due(30), PendingBoot = "" };
            var w = Make(s);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.Null(s.PendingAction);
            Assert.Null(s.PendingBoot);
        });

        [Theory]
        [InlineData("Hibernate")]
        [InlineData("Sleep")]
        public void A_stored_app_timed_schedule_restarts_its_runner(string action) => Sta.Run(() =>
        {
            var s = new Settings { PendingAction = action, PendingDue = Due(30), PendingBoot = Marker };
            var w = Make(s);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(1, _control.Starts);
            Assert.Equal(action, s.PendingAction);
        });

        [Theory]
        [InlineData("unknown", "boot:7")]
        [InlineData("boot:7", null)]
        public void A_stored_app_timed_schedule_of_an_unverified_boot_gets_no_new_runner(string saved, string now) => Sta.Run(() =>
        {
            _marker = now;
            var s = new Settings { PendingAction = "Hibernate", PendingDue = Due(30), PendingBoot = saved };
            var w = Make(s);
            Assert.Equal(0, _control.Starts);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        // ---- texts and controls per state ----

        [Theory]
        [InlineData("en",
            "Turns the PC off. Open programs are closed without asking.",
            "Restarts the PC. Open programs are closed without asking.",
            "Saves the session to disk and turns the PC off. The next start brings everything back as you left it.",
            "Runs when the countdown ends.",
            "Runs at a set date and time.",
            "Hibernation is turned off on this PC.")]
        [InlineData("de",
            "Schaltet den PC aus. Offene Programme werden ohne Nachfrage beendet.",
            "Startet den PC neu. Offene Programme werden ohne Nachfrage beendet.",
            "Speichert die Sitzung auf der Festplatte und schaltet den PC aus. Beim nächsten Start ist alles wieder wie vorher.",
            "Läuft, sobald die Zeitspanne abgelaufen ist.",
            "Läuft zu einem festen Datum und einer Uhrzeit.",
            "Ruhezustand ist auf diesem PC deaktiviert.")]
        public void Action_tooltips_match_accessible_help_and_modes_have_none(string language, string shutdown, string restart,
            string hibernate, string countdown, string at, string hibernateUnavailable) => Sta.Run(() =>
        {
            var w = Make();
            Loc.I.Apply(language);

            void AssertHelp(RadioButton button, string expected, bool tooltip = true)
            {
                Assert.Equal(tooltip ? expected : null, button.ToolTip);
                Assert.Equal(expected, AutomationProperties.GetHelpText(button));
            }

            AssertHelp(w.ActShutdown, shutdown);
            AssertHelp(w.ActRestart, restart);
            AssertHelp(w.ModeCountdown, countdown, tooltip: false);
            AssertHelp(w.ModeAt, at, tooltip: false);
            // The tip is the same whether or not the PC offers the action; an unavailable one is hidden instead.
            AssertHelp(w.ActHibernate, hibernate);
            w.ActHibernate.IsEnabled = false;
            AssertHelp(w.ActHibernate, hibernate);
            Assert.Equal(hibernateUnavailable, Loc.I["HibernateUnavailable"]);
        });

        [Fact]
        public void Start_has_its_own_row_and_abort_is_only_shown_in_the_pending_card() => Sta.Run(() =>
        {
            var w = Make();
            var column = Assert.IsType<StackPanel>(w.StartButton.Parent);
            Assert.Equal(Orientation.Vertical, column.Orientation);
            Assert.Same(w.StartButton, column.Children.Cast<UIElement>().Last());

            var abort = ById<Button>(w.PendingCard, "Abort");
            Assert.Same(w.AbortButton, abort);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);

            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Visible, abort.Visibility);

            Click(abort);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Theory]
        [InlineData("en", "Shutdown", "Schedule shutdown", "\uE7E8")]
        [InlineData("en", "Restart", "Schedule restart", "\uE777")]
        [InlineData("en", "Hibernate", "Schedule hibernation", "\uE823")]
        [InlineData("en", "Sleep", "Schedule sleep", "\uE708")]
        [InlineData("de", "Shutdown", "Herunterfahren planen", "\uE7E8")]
        [InlineData("de", "Sleep", "Energie sparen planen", "\uE708")]
        public void Start_button_follows_the_action_and_language(string lang, string action, string text, string icon) => Sta.Run(() =>
        {
            var w = Make();
            Loc.I.Apply(lang);
            var segment = ById<RadioButton>(w, "Act" + action);
            segment.IsEnabled = true;
            segment.IsChecked = true;
            Assert.Equal(text, w.StartText.Text);
            Assert.Equal(icon, w.StartIcon.Text);
            Assert.Equal(Visibility.Visible, w.StartIcon.Visibility);
            Assert.Equal(text, AutomationProperties.GetName(w.StartButton));
        });

        [Theory]
        [InlineData("en", "Scheduled with the Shutdown app.")]
        [InlineData("de", "Geplant mit der App Shutdown.")]
        public void Shutdown_warning_uses_the_localized_comment(string language, string expected) => Sta.Run(() =>
        {
            var w = Make();
            Loc.I.Apply(language);
            string comment = Loc.I["ShutdownComment"];
            Assert.Equal(expected, comment);
            Assert.DoesNotContain("\"", comment);

            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3600 /c \"" + expected + "\"" }, _runner.Calls);
        });

        [Fact]
        public void Start_button_offers_to_reschedule_the_selected_action() => Sta.Run(() =>
        {
            var w = Make();
            Click(w.StartButton);
            w.ActRestart.IsChecked = true;

            Assert.Equal("Reschedule", w.StartText.Text);
            Assert.Equal("Reschedule: Restart", AutomationProperties.GetName(w.StartButton));
            Assert.Equal("\uE777", w.StartIcon.Text);
            Assert.Equal(Visibility.Visible, w.StartIcon.Visibility);

            Loc.I.Apply("de");
            Assert.Equal("Neu planen", w.StartText.Text);
            Assert.Equal("Neu planen: Neu starten", AutomationProperties.GetName(w.StartButton));

            Click(w.AbortButton);
            Assert.Equal("Neustart planen", w.StartText.Text);
            Assert.Equal("Neustart planen", AutomationProperties.GetName(w.StartButton));
        });

        [Fact]
        public void Chips_have_stable_ids_and_texts_and_follow_the_language() => Sta.Run(() =>
        {
            var w = Make();
            string[] ids = { "Chip15", "Chip30", "Chip60", "Chip120", "Chip180" };
            string[] en = { "15 min", "30 min", "1 h", "2 h", "3 h" };
            Assert.Equal(5, w.Chips.Children.Count);
            for (int i = 0; i < 5; i++)
            {
                var b = Assert.IsAssignableFrom<ToggleButton>(w.Chips.Children[i]);
                Assert.Equal(ids[i], AutomationProperties.GetAutomationId(b));
                Assert.Equal(en[i], b.Content);
            }
            Assert.Equal(new[] { "15 minutes", "30 minutes", "1 hour", "2 hours", "3 hours" },
                w.Chips.Children.Cast<UIElement>().Select(AutomationProperties.GetName));
            Loc.I.Apply("de");
            Assert.Equal(5, w.Chips.Children.Count);
            Assert.Equal(new[] { "15 Minuten", "30 Minuten", "1 Stunde", "2 Stunden", "3 Stunden" },
                w.Chips.Children.Cast<UIElement>().Select(AutomationProperties.GetName));
            Assert.Equal(Loc.I.F("ChipMinutes", 15), ((ToggleButton)w.Chips.Children[0]).Content);
            Assert.Equal(Loc.I.F("ChipHours", 3), ((ToggleButton)w.Chips.Children[4]).Content);
            Assert.Equal("Chip180", AutomationProperties.GetAutomationId(w.Chips.Children[4]));
        });

        [Theory]
        [InlineData("Chip15", 0, 15)]
        [InlineData("Chip30", 0, 30)]
        [InlineData("Chip60", 1, 0)]
        [InlineData("Chip120", 2, 0)]
        [InlineData("Chip180", 3, 0)]
        public void Each_chip_sets_and_saves_its_duration(string id, int h, int m) => Sta.Run(() =>
        {
            var w = Make();
            w.DurHours.Value = 9;
            w.DurMinutes.Value = 9;
            var chip = ById<ToggleButton>(w, id);
            var onClick = typeof(ToggleButton).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            onClick.Invoke(chip, null);
            Assert.Equal(h, w.DurHours.Value);
            Assert.Equal(m, w.DurMinutes.Value);
            Assert.True(chip.IsChecked);
            onClick.Invoke(chip, null);
            Assert.True(chip.IsChecked);
            Assert.Equal(h, _store.Load().Hours);
            Assert.Equal(m, _store.Load().Minutes);
        });

        [Fact]
        public void A_chip_made_before_a_language_switch_is_replaced_not_duplicated() => Sta.Run(() =>
        {
            var w = Make();
            var first = w.Chips.Children[0];
            Loc.I.Apply("de");
            Loc.I.Apply("en");
            Assert.Equal(5, w.Chips.Children.Count);
            Assert.NotSame(first, w.Chips.Children[0]);
        });

        [Fact]
        public void Day_buttons_step_and_reset_the_date() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            var today = _now.Date;
            Assert.Equal(Loc.I.DateText(today), w.DateLabel.Text);
            Assert.False(w.PrevDay.IsEnabled);
            Click(w.NextDay);
            Assert.Equal(Loc.I.DateText(today.AddDays(1)), w.DateLabel.Text);
            Assert.True(w.PrevDay.IsEnabled);
            Click(ById<Button>(w, "Tomorrow"));
            Assert.Equal(Loc.I.DateText(today.AddDays(1)), w.DateLabel.Text);
            Click(w.NextDay);
            Click(w.NextDay);
            Assert.Equal(Loc.I.DateText(today.AddDays(3)), w.DateLabel.Text);
            Click(ById<Button>(w, "Today"));
            Assert.Equal(Loc.I.DateText(today), w.DateLabel.Text);
            Assert.False(w.PrevDay.IsEnabled);
            // Stepping back past today does nothing, even when the button is forced.
            Click(w.PrevDay);
            Assert.Equal(Loc.I.DateText(today), w.DateLabel.Text);
        });

        [Fact]
        public void A_day_chip_is_off_while_its_day_is_shown() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            var todayChip = ById<Button>(w, "Today");
            var tomorrowChip = ById<Button>(w, "Tomorrow");
            Assert.False(todayChip.IsEnabled);
            Assert.True(tomorrowChip.IsEnabled);
            Click(tomorrowChip);
            Assert.True(todayChip.IsEnabled);
            Assert.False(tomorrowChip.IsEnabled);
            Click(w.NextDay);
            Assert.True(todayChip.IsEnabled);
            Assert.True(tomorrowChip.IsEnabled);
            Click(todayChip);
            Assert.False(todayChip.IsEnabled);
            Assert.True(tomorrowChip.IsEnabled);
        });

        [Fact]
        public void A_day_chip_that_turns_off_hands_its_focus_to_the_other_one() => Sta.Run(() =>
        {
            var w = Make();
            w.ShowActivated = false;
            OffScreen.Show(w);
            w.ModeAt.IsChecked = true;
            w.UpdateLayout();
            var todayChip = ById<Button>(w, "Today");
            var tomorrowChip = ById<Button>(w, "Tomorrow");
            Assert.True(tomorrowChip.Focus());
            Click(tomorrowChip);
            Assert.True(todayChip.IsKeyboardFocused, "from tomorrow to today");
            Click(todayChip);
            Assert.True(tomorrowChip.IsKeyboardFocused, "from today to tomorrow");
        });

        [Fact]
        public void The_too_long_note_goes_away_once_the_duration_fits() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 90000, Minutes = 75 });
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Loc.I["ErrTooLong"], w.MessageText.Text);
            // Other input leaves the note alone; only a new duration replaces what it explains.
            w.ActRestart.IsChecked = true;
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            w.DurHours.Value = 2;
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Hibernate_and_sleep_availability_is_checked_again_when_the_window_is_activated(bool sleep) => Sta.Run(() =>
        {
            var previousHibernate = MainWindow.HibernateAllowed;
            var previousSleep = MainWindow.SleepAllowed;
            try
            {
                var w = Make(new Settings { Action = sleep ? "Sleep" : "Hibernate" });
                var segment = sleep ? w.ActSleep : w.ActHibernate;
                Assert.True(segment.IsEnabled);
                Assert.True(segment.IsChecked == true);

                if (sleep) MainWindow.SleepAllowed = () => false;
                else MainWindow.HibernateAllowed = () => false;
                typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(w, new object[] { EventArgs.Empty });
                Assert.False(segment.IsEnabled);
                Assert.Equal(Visibility.Collapsed, segment.Visibility);
                Assert.True(w.ActShutdown.IsChecked == true);
                Assert.Equal((1, 0, 2), Cell(sleep ? w.ActHibernate : w.ActSleep));

                MainWindow.HibernateAllowed = () => true;
                MainWindow.SleepAllowed = () => true;
                typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(w, new object[] { EventArgs.Empty });
                Assert.True(segment.IsEnabled);
                Assert.Equal(Visibility.Visible, segment.Visibility);
                Assert.Equal((1, 0, 1), Cell(w.ActHibernate));
                Assert.Equal((1, 1, 1), Cell(w.ActSleep));
                Assert.True(w.ActShutdown.IsChecked == true);
            }
            finally
            {
                MainWindow.HibernateAllowed = previousHibernate;
                MainWindow.SleepAllowed = previousSleep;
            }
        });

        [Theory]
        [InlineData("en", "en-US")]
        [InlineData("en", "en-GB")]
        [InlineData("de", "de-DE")]
        public void The_longest_date_fits_between_the_day_buttons(string language, string culture) => Sta.Run(() =>
        {
            var previous = System.Threading.Thread.CurrentThread.CurrentCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo(culture);
            try
            {
                // The next day is Wednesday 12/30/2026: the longest day name and the widest short date of the year.
                _now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Local);
                var w = Make();
                Loc.I.Apply(language);
                w.ModeAt.IsChecked = true;
                Click(w.NextDay);
                LayOut(w);

                // The label may wrap between words, so every word on its own has to fit.
                double column = w.DateRow.ColumnDefinitions[2].ActualWidth;
                Assert.Equal(TextWrapping.Wrap, w.DateLabel.TextWrapping);
                foreach (string word in w.DateLabel.Text.Split(' '))
                {
                    var probe = new TextBlock
                    {
                        Text = word, FontFamily = w.DateLabel.FontFamily, FontSize = w.DateLabel.FontSize,
                        FontWeight = w.DateLabel.FontWeight,
                    };
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double needed = probe.DesiredSize.Width;
                    Assert.True(needed <= column, $"\"{word}\" of \"{w.DateLabel.Text}\" needs {needed} px and its column has {column} px.");
                }
                Assert.True(w.DateLabel.ActualWidth <= column);
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = previous; }
        });

        [Fact]
        public void An_inactive_window_greys_its_caption_buttons_only_while_they_are_not_hovered() => Sta.Run(() =>
        {
            var w = Make();
            foreach (var button in new[] { w.MinimizeButton, w.CloseButton })
            {
                var style = button.Style;
                while (style.Triggers.Count == 0) style = style.BasedOn;
                var trigger = Assert.IsType<MultiDataTrigger>(Assert.Single(style.Triggers));
                Assert.Contains(trigger.Conditions, c => ((Binding)c.Binding).Path.Path == "IsActive" && (string)c.Value == "False");
                Assert.Contains(trigger.Conditions, c => ((Binding)c.Binding).Path.Path == "IsMouseOver" && (string)c.Value == "False");
            }
        });

        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void The_title_capitals_sit_level_with_the_logo(string language) => Sta.Run(() =>
        {
            var w = Make();
            Loc.I.Apply(language);
            Click(w.StartButton);
            LayOut(w);

            var title = w.TitleBar.Children.OfType<TitleGlyph>().Single();
            var logo = w.TitleBar.Children.OfType<AppLogo>().Single();
            Assert.False(string.IsNullOrEmpty(title.Text));
            Assert.True(new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch)
                .TryGetGlyphTypeface(out var glyphs));
            double titleTop = title.TranslatePoint(new Point(), w.TitleBar).Y;
            double capitals = titleTop + (title.FontFamily.Baseline - glyphs.CapsHeight / 2) * title.FontSize;
            double logoCentre = logo.TranslatePoint(new Point(), w.TitleBar).Y + logo.ActualHeight / 2;
            Assert.True(Math.Abs(capitals - logoCentre) <= 0.5, $"Capitals centre {capitals:F2}, logo centre {logoCentre:F2}.");
        });

        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void The_cancel_x_sits_level_with_the_capitals_of_its_label(string language) => Sta.Run(() =>
        {
            var w = Make();
            Loc.I.Apply(language);
            Click(w.StartButton);
            LayOut(w);

            foreach (var button in new[] { w.AbortButton })
            {
                var row = (StackPanel)button.Content;
                var icon = row.Children.OfType<IconGlyph>().Single();
                var label = row.Children.OfType<TextBlock>().Single();
                Assert.True(new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch)
                    .TryGetGlyphTypeface(out var glyphs));
                double capitals = label.TranslatePoint(new Point(), row).Y +
                    (label.FontFamily.Baseline - glyphs.CapsHeight / 2) * label.FontSize;
                var ink = icon.TransformToVisual(row).TransformBounds(icon.InkBounds);
                double x = ink.Top + ink.Height / 2;
                Assert.True(Math.Abs(capitals - x) <= 0.5,
                    $"{AutomationProperties.GetAutomationId(button)}: capitals centre {capitals:F2}, X centre {x:F2}.");
            }
        });

        [Fact]
        public void The_date_label_follows_the_language() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            var en = w.DateLabel.Text;
            Loc.I.Apply("de");
            Assert.Equal(Loc.I.DateText(_now.Date), w.DateLabel.Text);
            Assert.NotEqual(en, w.DateLabel.Text);
        });

        [Fact]
        public void Time_left_in_date_mode_reads_the_nearest_whole_minute() => Sta.Run(() =>
        {
            _now = new DateTime(2026, 10, 16, 11, 59, 59, 500, DateTimeKind.Local);
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Value = 12;
            w.AtMinute.Value = 1;
            Assert.Equal("in 1 min", w.ResultText.Text);
            w.AtMinute.Value = 2;
            Assert.Equal("in 2 min", w.ResultText.Text);
            // 89 s before 12:02 still reads as one minute: the earliest choice never shows less.
            _now = new DateTime(2026, 10, 16, 12, 0, 31, DateTimeKind.Local);
            w.OnTick();
            Assert.Equal("in 1 min", w.ResultText.Text);
            // 3 h 0 min 29 s reads as the three hours picked on the clock.
            w.AtHour.Value = 15;
            w.AtMinute.Value = 1;
            Assert.Equal("in 3 h", w.ResultText.Text);
        });

        [Fact]
        public void Time_left_in_date_mode_shows_days_and_hours() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            Click(w.NextDay);
            w.AtHour.Value = 13;
            w.AtMinute.Value = 0;
            Assert.Equal("in 1 d 1 h", w.ResultText.Text);
        });

        // ---- invalid input ----

        [Fact]
        public void A_countdown_stops_at_one_minute_without_an_error() => Sta.Run(() =>
        {
            var w = Make();
            // Hours stepped down to 0 with 0 minutes, then minutes stepped down below 1.
            w.DurMinutes.Value = 0;
            w.DurHours.Value = 0;
            Assert.Equal(0, w.DurHours.Value);
            Assert.Equal(1, w.DurMinutes.Value);
            Click(w.DurMinutes.DownButton);
            Assert.Equal(0, w.DurHours.Value);
            Assert.Equal(1, w.DurMinutes.Value);
            Assert.True(w.StartButton.IsEnabled);
            Assert.Equal("", AutomationProperties.GetHelpText(w.StartButton));
            Assert.Same(w.FindResource("Text"), w.ResultText.Foreground);
        });

        [Fact]
        public void A_typed_zero_minutes_reads_as_one_minute() => Sta.Run(() =>
        {
            var w = Make();
            w.DurHours.Value = 0;
            w.DurMinutes.Value = 5;
            w.DurMinutes.Box.Text = "0";
            Assert.True(w.StartButton.IsEnabled);
            Assert.NotEqual(Loc.I["ErrTooShort"], w.ResultText.Text);
            Assert.True(w.DurMinutes.Commit());
            Assert.Equal(1, w.DurMinutes.Value);
        });

        [Fact]
        public void A_valid_input_clears_the_reason() => Sta.Run(() =>
        {
            var w = Make(new Settings { Hours = 999, Minutes = 59 });
            // Minutes typed past the hour limit are refused while they are in the box.
            w.DurMinutes.Box.Text = "90";
            Assert.False(w.StartButton.IsEnabled);
            Assert.Equal(Loc.I["ErrTooLong"], AutomationProperties.GetHelpText(w.StartButton));
            Assert.Same(w.FindResource("Danger"), w.ResultText.Foreground);

            w.DurMinutes.Box.Text = "30";
            Assert.True(w.StartButton.IsEnabled);
            Assert.Equal("", AutomationProperties.GetHelpText(w.StartButton));
            Assert.Same(w.FindResource("Text"), w.ResultText.Foreground);
        });

        [Fact]
        public void A_past_time_moves_up_to_the_earliest_valid_minute() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Value = 11;
            // 12:00:00 now: the next minute on the clock, 12:01, is the earliest.
            Assert.Equal(Loc.I.DateText(_now.Date), w.DateLabel.Text);
            Assert.Equal(12, w.AtHour.Value);
            Assert.Equal(1, w.AtMinute.Value);
            Assert.True(w.StartButton.IsEnabled);
            Assert.NotEqual(Loc.I["ErrPast"], w.ResultText.Text);
            Assert.NotEqual(Loc.I["ErrTooSoon"], w.ResultText.Text);
        });

        [Fact]
        public void A_target_the_clock_catches_up_with_moves_along() => Sta.Run(() =>
        {
            var w = Make();
            w.ModeAt.IsChecked = true;
            w.AtHour.Value = 12;
            w.AtMinute.Value = 5;
            // 31 s ahead still reads "in 1 min" and stays.
            _now = new DateTime(2026, 10, 16, 12, 4, 29, DateTimeKind.Local);
            w.OnTick();
            Assert.Equal(5, w.AtMinute.Value);
            // 29 s ahead would read less than a minute: the next minute instead.
            _now = new DateTime(2026, 10, 16, 12, 4, 31, DateTimeKind.Local);
            w.OnTick();
            Assert.Equal(12, w.AtHour.Value);
            Assert.Equal(6, w.AtMinute.Value);
            Assert.True(w.StartButton.IsEnabled);
            Assert.Equal("in 1 min", w.ResultText.Text);
        });

        [Fact]
        public void The_earliest_minute_crosses_midnight_with_the_date() => Sta.Run(() =>
        {
            _now = new DateTime(2026, 10, 16, 23, 59, 50, DateTimeKind.Local);
            var w = Make();
            w.ModeAt.IsChecked = true;
            // Today at the default 01:00 has passed: the earliest valid minute is after midnight.
            Click(ById<Button>(w, "Today"));
            Assert.Equal(Loc.I.DateText(new DateTime(2026, 10, 17)), w.DateLabel.Text);
            // 00:00 is only 10 s away, under the lead: 00:01 is the earliest.
            Assert.Equal(0, w.AtHour.Value);
            Assert.Equal(1, w.AtMinute.Value);
            Assert.True(w.StartButton.IsEnabled);
        });

        // ---- start outcomes ----

        [Fact]
        public void A_runner_that_cannot_start_shows_an_error_with_the_log_button() => Sta.Run(() =>
        {
            _runner.Result = a => throw new RunnerException("shutdown.exe", new InvalidOperationException("boom text"));
            var w = Make();
            Click(w.StartButton);
            Assert.Single(_runner.Calls);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Loc.I["ErrStart"], w.MessageText.Text);
            Assert.Equal("shutdown.exe: boom text", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.OpenLogButton.Visibility);
            Assert.Equal(Visibility.Visible, w.CopyButton.Visibility);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Theory]
        [InlineData(5, "ErrAccessDenied")]
        [InlineData(1, "ErrRunFailed")]
        [InlineData(1190, "ErrRunFailed")]
        public void A_failing_schedule_call_maps_the_exit_code_to_a_message(int code, string key) => Sta.Run(() =>
        {
            _runner.Result = a => a == "/a" ? 0 : code;
            var w = Make();
            Click(w.StartButton);
            Assert.Equal(new[] { "/a", "/s /f /t 3600 /c \"Scheduled with the Shutdown app.\"" }, _runner.Calls);
            Assert.Equal(Loc.I[key], w.MessageText.Text);
            Assert.Equal("shutdown /s /f /t 3600 /c \"Scheduled with the Shutdown app.\": exit code " + code, w.MessageDetail.Text);
            Assert.Equal(Visibility.Collapsed, w.OpenLogButton.Visibility);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
        });

        [Fact]
        public void No_shutdown_in_progress_is_the_normal_answer_to_the_abort() => Sta.Run(() =>
        {
            _runner.Result = a => a == "/a" ? ShutdownRunner.ErrorNoShutdownInProgress : 0;
            var w = Make();
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void A_new_start_hides_the_old_message() => Sta.Run(() =>
        {
            _runner.Result = a => a == "/a" ? 0 : 1;
            var w = Make();
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            _runner.Result = a => 0;
            Click(w.StartButton);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
        });

        // ---- message card ----

        [Fact]
        public void An_error_without_detail_or_log_shows_only_copy_and_dismiss() => Sta.Run(() =>
        {
            var w = Make();
            w.ShowError("ErrUnexpected", null, false);
            Assert.Equal(Visibility.Visible, w.MessageCard.Visibility);
            Assert.Equal(Visibility.Collapsed, w.MessageDetail.Visibility);
            Assert.Equal(Visibility.Visible, w.CopyButton.Visibility);
            Assert.Equal(Visibility.Collapsed, w.OpenLogButton.Visibility);
            Assert.Equal("Dismiss", w.DismissButton.Content);
            Assert.Same(w.FindResource("DangerSoft"), w.MessageCard.Background);
            Assert.Same(w.FindResource("Danger"), w.MessageText.Foreground);
        });

        [Fact]
        public void An_error_with_detail_and_log_shows_all_its_buttons() => Sta.Run(() =>
        {
            var w = Make();
            w.ShowError("ErrStart", "some detail", true);
            Assert.Equal(Visibility.Visible, w.MessageDetail.Visibility);
            Assert.Equal("some detail", w.MessageDetail.Text);
            Assert.Equal(Visibility.Visible, w.OpenLogButton.Visibility);
        });

        [Fact]
        public void A_missed_run_is_a_neutral_message_without_copy() => Sta.Run(() =>
        {
            var w = Make();
            w.ActHibernate.IsChecked = true;
            Click(w.StartButton);
            _now = _now.AddHours(3);
            w.OnTick();
            Assert.Equal(Loc.I["MsgMissed"], w.MessageText.Text);
            Assert.Equal(Visibility.Collapsed, w.CopyButton.Visibility);
            Assert.Equal(Visibility.Collapsed, w.OpenLogButton.Visibility);
            Assert.Same(w.FindResource("Control"), w.MessageCard.Background);
            Assert.Same(w.FindResource("Text"), w.MessageText.Foreground);
        });

        [Fact]
        public void Dismiss_hides_the_message() => Sta.Run(() =>
        {
            var w = Make();
            w.ShowError("ErrUnexpected", "x", true);
            Click(w.DismissButton);
            Assert.Equal(Visibility.Collapsed, w.MessageCard.Visibility);
        });

        [Fact]
        public void The_message_is_translated_again_on_a_language_switch() => Sta.Run(() =>
        {
            var w = Make();
            w.ShowError("ErrStart", "kept", false);
            var en = w.MessageText.Text;
            Loc.I.Apply("de");
            Assert.Equal(Loc.I["ErrStart"], w.MessageText.Text);
            Assert.NotEqual(en, w.MessageText.Text);
            Assert.Equal("kept", w.MessageDetail.Text);
        });

        // ---- conventions ----

        [Fact]
        public void Every_interactive_control_has_a_unique_automation_id() => Sta.Run(() =>
        {
            var w = Make();
            w.ShowError("ErrStart", "d", true);
            var interactive = Walk(w).Where(d => d is Button || d is RadioButton || d is TextBox).ToList();
            Assert.True(interactive.Count >= 20);
            foreach (var d in interactive)
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetAutomationId(d)), d.GetType().Name + " without id");
            var ids = Walk(w).Select(AutomationProperties.GetAutomationId).Where(i => !string.IsNullOrEmpty(i)).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        });

        [Fact]
        public void The_window_has_the_documented_ids() => Sta.Run(() =>
        {
            var w = Make();
            foreach (var id in new[] { "ActShutdown", "ActRestart", "ActHibernate", "ActSleep", "ModeCountdown", "ModeAt", "Start", "Abort",
                "PrevDay", "NextDay", "Today", "Tomorrow", "DurHours", "DurHoursUp", "DurHoursDown", "DurMinutes",
                "AtHour", "AtMinute", "ResultText", "PendingCard", "PendingClock", "MessageCard", "MessageText",
                "CopyMessage", "OpenLog", "DismissMessage" })
                Assert.Contains(Walk(w), d => AutomationProperties.GetAutomationId(d) == id);
        });

        [Fact]
        public void The_clock_colour_follows_the_fractions_of_a_second()
        {
            Assert.Equal("Text", MainWindow.ClockBrushKey(TimeSpan.FromSeconds(300.001)));
            Assert.Equal("Warn", MainWindow.ClockBrushKey(TimeSpan.FromSeconds(300)));
            Assert.Equal("Warn", MainWindow.ClockBrushKey(TimeSpan.FromSeconds(60.001)));
            Assert.Equal("Urgent", MainWindow.ClockBrushKey(TimeSpan.FromSeconds(60)));
            Assert.Equal("Urgent", MainWindow.ClockBrushKey(TimeSpan.FromSeconds(-5)));
            Assert.Equal("Text", MainWindow.ClockBrushKey(TimeSpan.FromDays(400)));
        }
    }
}
