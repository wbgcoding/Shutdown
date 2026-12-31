using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>
    /// The shared small movements: each one is caught on its way, ends at rest without a clock, carries on when it is
    /// interrupted, and is a jump with reduced motion.
    /// </summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class EffectsTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownEffectsTests-" + Guid.NewGuid().ToString("N"));
        readonly DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 7, 0, 0, DateTimeKind.Local).ToUniversalTime();
        readonly List<MainWindow> _windows = new List<MainWindow>();
        readonly bool _animations = Motion.Animations;
        readonly Func<bool> _systemAllows = Motion.SystemAllows;
        readonly TimeSpan _copiedTime = MainWindow.CopiedTime;
        TimeSpan _later;

        public EffectsTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.CloseWithoutAsking();
                Motion.Animations = _animations;
                Motion.SystemAllows = _systemAllows;
                MainWindow.CopiedTime = _copiedTime;
                TestEnvironment.RestoreWindowSeams();
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

        /// <summary>Runs a case; one that failed while the PC was too busy to draw is run again with a new window.</summary>
        void Moving(Action test) => Sta.Run(() => FrameGaps.Retry(() =>
        {
            foreach (var w in _windows) w.CloseWithoutAsking();
            _windows.Clear();
            _later = TimeSpan.Zero;
            test();
        }));

        MainWindow Shown(bool animate)
        {
            Loc.I.Apply("en");
            MainWindow.Uptime = () => _now.ToUniversalTime() - Boot + _later;
            MainWindow.BootMarker = () => "boot:7";
            var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(store, new Settings(), new FakeRunner(), new FakeRunnerControl(), () => _now + _later);
            _windows.Add(w);
            // A minimized window must not put a real icon into the notification area.
            w.CreateTrayIcon = new WindowTests.FakeTray().Create;
            w.ShowActivated = false;
            Motion.Animations = false;
            bool rendered = false;
            w.ContentRendered += (s, e) => rendered = true;
            OffScreen.Show(w);
            w.UpdateLayout();
            Assert.True(PumpUntil(() => rendered), "the window never drew its first frame");
            Motion.Animations = true;
            Motion.SystemAllows = () => animate;
            FrameGaps.Restart();
            return w;
        }

        static bool PumpUntil(Func<bool> done, Action eachFrame = null)
        {
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!done())
            {
                if (DateTime.UtcNow > end) return false;
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Input,
                    (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
                Dispatcher.PushFrame(frame);
                timer.Stop();
                eachFrame?.Invoke();
            }
            return true;
        }

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        /// <summary>Waits for a value strictly between two others, a frame in the middle of the movement.</summary>
        static void SeenBetween(Func<double> value, double a, double b, string what) =>
            Assert.True(PumpUntil(() => value() > Math.Min(a, b) + 0.001 && value() < Math.Max(a, b) - 0.001), what + " never seen on its way");

        // ---- press ----

        static ScaleTransform Dip(Control c) => Effects.Face(c).RenderTransform as ScaleTransform;

        [Theory]
        [InlineData(400, 2, 0.99)]
        [InlineData(100, 2, 0.96)]
        [InlineData(20, 2, Effects.SmallestDip)]
        [InlineData(100, 0, 1)]
        [InlineData(0, 2, 1)]
        public void A_wide_button_dips_no_further_than_a_narrow_one(double width, double depth, double expected) =>
            Assert.Equal(expected, Effects.DipScale(width, depth), 6);

        [Fact]
        public void A_pressed_button_dips_and_comes_back_from_where_it_is() => Moving(() =>
        {
            var w = Shown(true);
            foreach (Control c in new Control[] { w.StartButton, w.ActRestart, w.ModeAt, (Control)w.Chips.Children[0] })
            {
                double deep = Effects.DipScale(c.ActualWidth, 2);
                Assert.True(deep < 1);
                Effects.SetPressed(c, true);
                Assert.True(PumpUntil(() => Dip(c).ScaleX < 1), c.Name + " never went down");
                Assert.True(Dip(c).ScaleX >= deep - 1e-9);
                double before = Dip(c).ScaleX;
                Effects.SetPressed(c, false);
                Assert.Equal(before, Dip(c).ScaleX, 2);
                Assert.True(PumpUntil(() => !Dip(c).HasAnimatedProperties), c.Name + " never came to rest");
                Assert.Equal(1, Dip(c).ScaleX);
                Assert.Equal(1, Dip(c).ScaleY);
            }
        });

        [Fact]
        public void The_styles_pass_a_press_on_and_arrows_stay_still() => Moving(() =>
        {
            var w = Shown(true);
            // IsPressed has no public setter; the trigger in the style is what connects it.
            foreach (var key in new object[] { typeof(Button), "ChipToggle", "Segment" })
            {
                var style = (Style)w.FindResource(key);
                var trigger = Assert.IsType<Trigger>(Assert.Single(style.Triggers));
                Assert.Same(ButtonBase.IsPressedProperty, trigger.Property);
                Assert.Same(Effects.PressedProperty, ((Setter)Assert.Single(trigger.Setters)).Property);
            }
            Assert.Equal(0, Effects.GetPressDepth(w.NextDay));
            Assert.Equal(0, Effects.GetPressDepth(w.DurHours.UpButton));
            Assert.Equal(2, Effects.GetPressDepth(w.AbortButton));
            Assert.Equal(2, Effects.GetPressDepth(w.CloseBackButton));
        });

        [Fact]
        public void With_reduced_motion_nothing_moves() => Moving(() =>
        {
            var w = Shown(false);
            Effects.SetPressed(w.StartButton, true);
            Assert.Equal(1, Dip(w.StartButton)?.ScaleX ?? 1);
            Click(w.StartButton);
            Assert.False(w.PendingCard.HasAnimatedProperties);
            Assert.False(w.NoticeArea.IsMoving);
            Assert.False(w.StartLabel.HasAnimatedProperties);
            Assert.False(w.StartRoll.IsRolling);
            Click(w.Extend15Button);
            Assert.False(w.ClockRoll.IsRolling);
            Assert.Null(w.PendingClock.ReadLocalValue(TextBlock.TextEffectsProperty) as TextEffectCollection);
            Click(w.AbortButton);
            Assert.False(w.NoticeArea.IsFadingOut);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Effects.Shake(w.CountdownPanel);
            Assert.False(w.CountdownPanel.RenderTransform.HasAnimatedProperties);
        });

        // ---- selection pill ----

        [Theory]
        [InlineData(0, 0, 200, 0)]
        [InlineData(200, 0, 0, 0)]
        [InlineData(0, 0, 0, 40)]
        [InlineData(0, 0, 160, 40)]
        public void The_pill_stretches_on_its_way_and_neither_edge_turns_back(double x, double y, double toX, double toY)
        {
            Rect from = new Rect(x, y, 80, 30), to = new Rect(toX, toY, 100, 30);
            Assert.Equal(from, PillGlide.At(from, to, 0));
            Assert.Equal(to, PillGlide.At(from, to, 1));
            bool across = Math.Abs(toX - x) > Math.Abs(toY - y);
            double longest = 0;
            var last = from;
            for (int i = 1; i <= 100; i++)
            {
                var now = PillGlide.At(from, to, i / 100.0);
                Assert.True(Between(last.Left, now.Left, to.Left) && Between(last.Right, now.Right, to.Right), $"x at {i}: {last} -> {now}");
                Assert.True(Between(last.Top, now.Top, to.Top) && Between(last.Bottom, now.Bottom, to.Bottom), $"y at {i}: {last} -> {now}");
                if (across) Assert.True(now.Height <= 30.001, $"{now}");
                longest = Math.Max(longest, across ? now.Width - 100 : now.Height - 30);
                last = now;
            }
            Assert.True(longest > 5, $"stretched by {longest}");
        }

        static bool Between(double a, double value, double b) => value >= Math.Min(a, b) - 1e-9 && value <= Math.Max(a, b) + 1e-9;

        [Fact]
        public void A_new_choice_blends_both_words_and_leaves_the_colours_to_the_style() => Moving(() =>
        {
            var w = Shown(true);
            // Two colours that differ, whatever theme and accent the PC has.
            w.Resources["Text"] = w.Resources["ControlHoverText"] = Brushes.Black;
            w.Resources["AccentText"] = Brushes.White;
            Color Of(Control c) => ((SolidColorBrush)c.Foreground).Color;
            Color on = Of(w.ActShutdown), off = Of(w.ActRestart);
            Assert.NotEqual(on, off);
            w.ActRestart.IsChecked = true;
            Assert.True(PumpUntil(() => w.ActRestart.ReadLocalValue(Control.ForegroundProperty) is SolidColorBrush), "no blend");
            Assert.NotEqual(on, Of(w.ActRestart));
            Assert.NotEqual(off, Of(w.ActShutdown));
            // Back again before it is done.
            w.ActShutdown.IsChecked = true;
            Assert.True(PumpUntil(() => w.ActShutdown.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue &&
                w.ActRestart.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue && Of(w.ActShutdown) == on));
            Assert.Equal(off, Of(w.ActRestart));
        });

        // ---- cards ----

        [Fact]
        public void The_start_button_slides_out_of_the_way_of_the_timer_card_and_back() => Moving(() =>
        {
            var w = Shown(true);
            double Y() => w.StartButton.TranslatePoint(new Point(), w).Y;
            double rest = Y(), height = ShownHeight(w);
            var heights = new List<double>();
            void Record() { if (heights.Count == 0 || heights[heights.Count - 1] != ShownHeight(w)) heights.Add(ShownHeight(w)); }

            Click(w.StartButton);
            w.UpdateLayout();
            Assert.Equal(rest, Y(), 0);
            double last = Y();
            Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving, () =>
            {
                Assert.True(Y() >= last - 0.01, $"{last} -> {Y()}");
                last = Y();
                Record();
            }), "never at rest");
            PumpUntil(() => !w.PendingCard.HasAnimatedProperties, Record);
            Assert.True(Y() > rest + 40);
            // The window grows with the button.
            Assert.True(heights.Count >= 8 && heights.SequenceEqual(heights.OrderBy(h => h)), string.Join(" ", heights));

            Click(w.AbortButton);
            Assert.Equal(Visibility.Collapsed, w.PendingCard.Visibility);
            Assert.True(w.NoticeArea.IsFadingOut, "the card leaves a picture that fades");
            SeenBetween(Y, rest, last, "start button on its way back");
            Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving && !w.NoticeArea.IsFadingOut), "never at rest");
            w.UpdateLayout();
            Assert.Equal(rest, Y(), 1);
            Assert.True(PumpUntil(() => Math.Abs(ShownHeight(w) - height) < 0.6), $"window {ShownHeight(w)}, was {height}");
            Assert.True(PumpUntil(() => !w.IsFollowingSlide), "still runs on every frame");
        });

        [Fact]
        public void The_window_edge_follows_the_start_button_when_the_timer_is_cancelled() => Moving(() =>
        {
            var w = Shown(true);
            double Bottom() => w.StartButton.TranslatePoint(new Point(0, w.StartButton.ActualHeight), w).Y;
            double rest = ShownHeight(w), margin = rest - Bottom();
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide), "never at rest");
            w.UpdateLayout();
            double tall = ShownHeight(w);
            Assert.True(tall > rest + 40);

            Click(w.AbortButton);
            var heights = new List<double> { tall };
            var margins = new List<double>();
            int layouts = 0;
            w.SizeChanged += (o, e) => layouts++;
            EventHandler look = (o, e) =>
            {
                if (!w.NoticeArea.IsMoving) return;
                double now = ShownHeight(w);
                if (now != heights[heights.Count - 1]) heights.Add(now);
                margins.Add(now - Bottom());
            };
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving), "never moved");
            CompositionTarget.Rendering += look;
            try { Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving), "never at rest"); }
            finally { CompositionTarget.Rendering -= look; }
            string all = string.Join(" ", heights);
            Assert.True(heights.Count >= 8, $"only {heights.Count} heights: {all}");
            for (int i = 1; i < heights.Count; i++) Assert.True(heights[i] <= heights[i - 1] + 0.01, all);
            // Windows moves the edge alone: through WPF, every step would cost a layout pass and a new drawing surface.
            Assert.True(layouts == 0, $"{layouts} resizes through WPF");
            // Never ahead of the button: that would cut it off.
            Assert.All(margins, m => Assert.True(m >= margin - 1, $"margin {m}, at rest {margin}"));
            Assert.True(PumpUntil(() => Math.Abs(ShownHeight(w) - rest) < 0.6), $"window {ShownHeight(w)}, was {rest}");
        });

        [Theory]
        [InlineData("card")]
        [InlineData("mode")]
        [InlineData("both")]
        public void The_edge_of_the_window_stays_with_the_start_button_all_the_way(string what) => Moving(() =>
        {
            var w = Shown(true);
            bool card = what != "mode", mode = what != "card";
            bool AtRest() => !w.NoticeArea.IsMoving && !w.ModeArea.IsMoving && !w.IsFollowingSlide;
            double Bottom() => w.StartButton.TranslatePoint(new Point(0, w.StartButton.ActualHeight), w).Y;
            double Gap() => ShownHeight(w) - Bottom();
            double rest = Gap();
            void Follow(Action change)
            {
                // How far the edge lies below and above every place the button had in the last few frames.
                var below = new List<double>();
                var above = new List<double>();
                var last = new Queue<double>();
                last.Enqueue(Bottom());
                var at = TimeSpan.MinValue;
                EventHandler look = (s, e) =>
                {
                    var now = ((RenderingEventArgs)e).RenderingTime;
                    if (now == at || !w.IsFollowingSlide) return;
                    at = now;
                    last.Enqueue(Bottom());
                    if (last.Count > 5) last.Dequeue();
                    below.Add(Math.Round(ShownHeight(w) - rest - last.Max(), 1));
                    above.Add(Math.Round(Bottom() + rest - ShownHeight(w), 1));
                };
                change();
                Assert.True(PumpUntil(() => w.NoticeArea.IsMoving || w.ModeArea.IsMoving), "never moved");
                CompositionTarget.Rendering += look;
                try { Assert.True(PumpUntil(AtRest), "never at rest"); }
                finally { CompositionTarget.Rendering -= look; }
                Assert.True(below.Count >= 8, $"only {below.Count} frames");
                // One pixel more for the whole pixels a window is made of.
                Assert.True(below.All(g => g <= 1.1), "too far down: " + string.Join(" ", below));
                Assert.True(above.All(g => g <= WindowEdge.Slack + 1.1), "cuts the button: " + string.Join(" ", above));
                Assert.Equal(rest, Gap(), 0);
            }

            Follow(() =>
            {
                if (card) Click(w.StartButton);
                if (mode) w.ModeAt.IsChecked = true;
            });
            Follow(() =>
            {
                if (card) Click(w.AbortButton);
                if (mode) w.ModeCountdown.IsChecked = true;
            });
        });

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetWindowRect(IntPtr window, out ScreenRect rect);

        // The height of the window as Windows shows it; WPF does not hear of an edge that is still moving.
        internal static double ShownHeight(Window w)
        {
            Assert.True(GetWindowRect(new System.Windows.Interop.WindowInteropHelper(w).Handle, out var r));
            return (r.Bottom - r.Top) / VisualTreeHelper.GetDpi(w).DpiScaleY;
        }

        [Fact]
        public void A_card_that_comes_back_while_it_closes_gets_its_room_back() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            bool AtRest() => !w.NoticeArea.IsMoving && !w.IsFollowingSlide;
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(AtRest), "never at rest");
            double tall = ShownHeight(w);

            w.ShowNotice(w.PendingCard, false);
            Assert.True(PumpUntil(() => ShownHeight(w) < tall - 20), "the edge never moved");
            w.ShowNotice(w.PendingCard, true);
            Assert.True(PumpUntil(AtRest), "never at rest");
            Assert.Equal(tall, ShownHeight(w), 0);
            Assert.Equal(w.RestHeight, ShownHeight(w), 0);
        });

        [Fact]
        public void A_window_minimized_while_a_card_closes_comes_back_fitting_its_content() => Moving(() =>
        {
            var w = Shown(true);
            double rest = ShownHeight(w);
            Click(w.StartButton);
            bool AtRest() => !w.NoticeArea.IsMoving && !w.IsFollowingSlide;
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(AtRest), "never at rest");
            double tall = ShownHeight(w);
            Click(w.AbortButton);
            Assert.True(PumpUntil(() => ShownHeight(w) < tall - 20), "the edge never moved");
            w.WindowState = WindowState.Minimized;
            Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving), "never at rest");
            w.BringToFront();
            Assert.True(PumpUntil(() => !w.IsFollowingSlide && Math.Abs(ShownHeight(w) - rest) < 1.5), $"window {ShownHeight(w)}, was {rest}");
            Assert.Equal(w.RestHeight, ShownHeight(w), 0);
        });

        [Fact]
        public void A_window_minimized_mid_slide_stops_working_per_frame_once_the_slide_ends() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving), "never moved");
            Assert.True(w.IsFollowingSlide);
            w.WindowState = WindowState.Minimized;
            Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving), "never at rest");
            Assert.True(PumpUntil(() => !w.IsFollowingSlide), "still runs on every frame");
        });

        [Fact]
        public void A_window_back_from_minimized_mid_slide_still_follows_it() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            bool AtRest() => !w.NoticeArea.IsMoving && !w.IsFollowingSlide;
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(AtRest), "never at rest");
            Click(w.AbortButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving), "never moved");
            w.WindowState = WindowState.Minimized;
            w.BringToFront();
            Assert.True(w.NoticeArea.IsMoving && w.IsFollowingSlide, "the slide is no longer followed");
            Assert.True(PumpUntil(AtRest), "never at rest");
            Assert.False(w.IsFollowingSlide);
            Assert.Equal(w.RestHeight, ShownHeight(w), 0);
        });

        [Fact]
        public void A_message_slides_when_the_timer_card_comes_and_goes_above_it() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            w.ShowError("ErrStart", "file not found", true);
            double Y() => w.MessageCard.TranslatePoint(new Point(), w).Y;
            bool AtRest() => !w.NoticeArea.IsMoving && !w.IsFollowingSlide && !w.MessageCard.HasAnimatedProperties;
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(AtRest), "never at rest");
            double below = Y();
            // The card is moved by hand below; the window's own second tick would put it back for the running timer.
            ((DispatcherTimer)typeof(MainWindow).GetField("_tick", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w)).Stop();

            void Slides(bool show)
            {
                double from = Y(), last = from;
                w.ShowNotice(w.PendingCard, show);
                w.UpdateLayout();
                Assert.Equal(from, Y(), 0);
                int steps = 0;
                Assert.True(PumpUntil(AtRest, () =>
                {
                    double y = Y();
                    Assert.True(show ? y >= last - 0.01 : y <= last + 0.01, $"{last} -> {y}");
                    if (y != last) steps++;
                    last = y;
                }), "never at rest");
                Assert.True(steps >= 5, $"{steps} steps");
            }

            Slides(false);
            Assert.True(Y() < below - 40);
            Slides(true);
            Assert.Equal(below, Y(), 1);
        });

        [Fact]
        public void A_window_at_the_taskbar_glides_up_for_the_timer_card_and_back_afterwards() => Moving(() => AtTheTaskbar((w, home) =>
        {
            var tops = new List<double> { home };
            w.LocationChanged += (o, e) => tops.Add(w.Top);
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.Top < home - 40 && !w.IsFollowingSlide), $"top {w.Top}, was {home}");
            Assert.True(PumpUntil(() => Math.Abs(w.Top + ShownHeight(w) - WindowLift.WorkArea().Bottom) < 1.5), $"bottom {w.Top + ShownHeight(w)}");
            Assert.True(tops.Count >= 5, "it jumped");
            for (int i = 1; i < tops.Count; i++) Assert.True(tops[i] <= tops[i - 1] + 0.01, "up: " + string.Join(" ", tops));

            tops = new List<double> { w.Top };
            Click(w.AbortButton);
            Assert.True(PumpUntil(() => Math.Abs(w.Top - home) < 1), $"top {w.Top}, was {home}");
            int turns = 0;
            PumpUntil(() => turns >= 30, () => turns++);
            Assert.True(tops.Count >= 5, "it jumped back");
            for (int i = 1; i < tops.Count; i++) Assert.True(tops[i] >= tops[i - 1] - 0.01, "back: " + string.Join(" ", tops));
        }));

        [Fact]
        public void A_lifted_window_goes_back_after_its_timer_ended_in_the_tray() => Moving(() => AtTheTaskbar((w, home) =>
        {
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.Top < home - 40 && Math.Abs(w.Top + ShownHeight(w) - WindowLift.WorkArea().Bottom) < 1.5 && !w.IsFollowingSlide));
            w.WindowState = WindowState.Minimized;
            Click(w.AbortButton);
            w.BringToFront();
            Assert.True(PumpUntil(() => Math.Abs(w.Top - home) < 1), $"top {w.Top}, was {home}");
        }));

        [Fact]
        public void A_window_moved_while_it_is_lifted_stays_where_it_was_put() => Moving(() => AtTheTaskbar((w, home) =>
        {
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.Top < home - 40 && Math.Abs(w.Top + ShownHeight(w) - WindowLift.WorkArea().Bottom) < 1.5 && !w.IsFollowingSlide));
            double put = w.Top - 60;
            w.Top = put;
            Click(w.AbortButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(() => !w.NoticeArea.IsMoving));
            int turns = 0;
            PumpUntil(() => turns >= 30, () => turns++);
            Assert.Equal(put, w.Top, 0);
        }));

        [Fact]
        public void Starting_while_the_taller_mode_is_still_leaving_does_not_lift_the_window() => Moving(() => AtTheTaskbar((w, home) =>
        {
            // Room for the timer card in the shorter mode, not for the card and the taller mode together.
            var area = WindowLift.WorkArea();
            w.ModeAt.IsChecked = true;
            Assert.True(PumpUntil(() => w.ModeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide));
            double date = ShownHeight(w);
            w.ModeCountdown.IsChecked = true;
            Assert.True(PumpUntil(() => w.ModeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide));
            bool dateTaller = date > ShownHeight(w);
            (dateTaller ? w.ModeAt : w.ModeCountdown).IsChecked = true;
            Assert.True(PumpUntil(() => w.ModeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide));
            WindowLift.WorkArea = () => new Rect(area.X, area.Y, area.Width, area.Height + 1000);
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide));
            double both = ShownHeight(w);
            Click(w.AbortButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide));
            double top = w.Top;
            WindowLift.WorkArea = () => new Rect(area.X, area.Y, area.Width, top + both - 2 - area.Y);

            (dateTaller ? w.ModeCountdown : w.ModeAt).IsChecked = true;
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide, () => Assert.Equal(top, w.Top, 0)));
            Assert.Equal(top, w.Top, 0);
        }));

        [Theory]
        [InlineData(0.5)]
        public void A_window_mostly_on_the_monitor_to_the_right_is_not_lifted(double share) => Moving(() => AtTheTaskbar((w, home) =>
        {
            // The primary monitor ends inside the window: at most its left half is on it.
            var area = WindowLift.WorkArea();
            double right = w.Left + w.ActualWidth * share;
            WindowLift.WorkArea = () => new Rect(area.X, area.Y, right - area.X, area.Height);

            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving) && PumpUntil(() => !w.IsFollowingSlide), "never at rest");
            int turns = 0;
            PumpUntil(() => turns >= 100, () => turns++);
            Assert.Equal(home, w.Top, 0);
        }));

        // A shown window whose bottom touches the bottom of the work area.
        void AtTheTaskbar(Action<MainWindow, double> test)
        {
            var w = Shown(true);
            var before = WindowLift.WorkArea;
            double home = w.Top, bottom = w.Top + ShownHeight(w);
            WindowLift.WorkArea = () => new Rect(w.Left - 100, home - 1000, 2000, bottom - home + 1000);
            try { test(w, home); }
            finally { WindowLift.WorkArea = before; }
        }

        [Fact]
        public void Two_cards_that_leave_together_both_fade() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            w.ShowError("ErrStart", "file not found", true);
            w.UpdateLayout();
            Click(w.AbortButton);
            Assert.Equal(2, w.NoticeArea.FadingOut);
            Assert.True(PumpUntil(() => !w.NoticeArea.IsFadingOut), "a picture stays");
        });

        [Fact]
        public void Something_new_goes_on_from_where_an_earlier_arrival_is() => Moving(() =>
        {
            var w = Shown(true);
            Effects.Arrive(w.StartLabel, 8, Motion.ContentTime);
            Assert.True(PumpUntil(() => w.StartLabel.Opacity > 0.4));
            double before = w.StartLabel.Opacity;
            Effects.Arrive(w.StartLabel, 8, Motion.ContentTime);
            Assert.True(w.StartLabel.Opacity >= before - 0.01, $"{before} -> {w.StartLabel.Opacity}");
            Assert.True(PumpUntil(() => !w.StartLabel.HasAnimatedProperties && w.StartLabel.Opacity == 1));
        });

        [Fact]
        public void Enter_belongs_to_the_window_while_the_question_fades_out() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            w.Close();
            Assert.True(w.CloseQuitButton.IsDefault);
            Click(w.CloseBackButton);
            Assert.Equal(Visibility.Visible, w.CloseConfirm.Visibility);
            Assert.False(w.CloseQuitButton.IsDefault);
            w.Close();
            Assert.True(w.CloseQuitButton.IsDefault);
        });

        [Fact]
        public void A_schedule_cancelled_at_once_ends_where_it_began() => Moving(() =>
        {
            var w = Shown(true);
            double height = ShownHeight(w), rest = w.StartButton.TranslatePoint(new Point(), w).Y;
            for (int i = 0; i < 3; i++)
            {
                Click(w.StartButton);
                int frames = 0;
                PumpUntil(() => frames >= 6, () => frames++);
                Click(w.AbortButton);
                PumpUntil(() => frames >= 9, () => frames++);
            }
            Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving && !w.NoticeArea.IsFadingOut && Math.Abs(ShownHeight(w) - height) < 0.6));
            Assert.Equal(rest, w.StartButton.TranslatePoint(new Point(), w).Y, 1);
        });

        [Fact]
        public void A_card_and_a_mode_switch_at_the_same_time_leave_the_window_at_its_height() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            w.ModeAt.IsChecked = true;
            Assert.True(PumpUntil(() => w.ModeArea.IsMoving && w.NoticeArea.IsMoving), "both areas should move");
            Assert.True(PumpUntil(() => !w.ModeArea.IsMoving && !w.NoticeArea.IsMoving && !w.IsFollowingSlide), "never at rest");
            w.UpdateLayout();
            double animated = ShownHeight(w);
            Motion.Animations = false;
            w.InvalidateMeasure();
            w.UpdateLayout();
            Assert.Equal(ShownHeight(w), animated, 1);
            var content = w.Shell;
            Assert.Equal(content.DesiredSize.Height, content.ActualHeight, 0);
        });

        // ---- figures and labels ----

        [Fact]
        public void A_postponed_timer_rolls_only_its_changed_digits_and_a_passing_second_none() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.PendingClock.ActualHeight > 0), "clock never laid out");
            Assert.False(w.ClockRoll.IsRolling);
            _later = TimeSpan.FromSeconds(1);
            w.OnTick();
            Assert.False(w.ClockRoll.IsRolling);
            string before = w.PendingClock.Text;

            Click(w.Extend15Button);
            var shift = w.ClockRoll.Shift;
            double height = w.PendingClock.ActualHeight;
            Assert.Equal(height, shift.Y);
            var changed = DigitRoll.Changed(before, w.PendingClock.Text);
            Assert.InRange(changed.Count, 1, 3);
            Assert.Equal(changed.OrderBy(i => i), w.ClockRoll.Moving.OrderBy(i => i));
            Assert.Equal(changed.Count, w.PendingClock.TextEffects.Count);
            Assert.Equal(before, w.ClockGhostA.Text);
            // The digits that stay are not drawn a second time by the ones that leave.
            Assert.Equal(before.Length - changed.Count, w.ClockGhostA.TextEffects.Count);
            SeenBetween(() => shift.Y, height, 0, "clock");
            Assert.True(PumpUntil(() => !w.ClockRoll.IsRolling && !w.ClockGhostA.HasAnimatedProperties));
            Assert.Null(w.PendingClock.ReadLocalValue(TextBlock.TextEffectsProperty) as TextEffectCollection);
            Assert.Equal(0, w.ClockGhostA.Opacity);
            Assert.Equal(0, shift.Y);
        });

        [Theory]
        [InlineData("1:29:58", "1:44:58", "3,4")]
        [InlineData("0:59:59", "1:14:59", "3,4,6")]
        [InlineData("9:59:10", "10:59:10", "6,7")]
        [InlineData("10:14:10", "9:59:10", "3,4,6,7")]
        [InlineData("1:00:00", "1:00:00", "")]
        public void The_changed_places_are_counted_from_the_seconds(string before, string next, string places) =>
            Assert.Equal(places, string.Join(",", DigitRoll.Changed(before, next).OrderBy(i => i)));

        [Fact]
        public void A_timer_moved_before_its_card_is_laid_out_shows_the_new_time_at_once() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            Assert.Equal(0, w.PendingClock.ActualHeight);
            string before = w.PendingClock.Text;
            Click(w.Extend15Button);
            Assert.NotEqual(before, w.PendingClock.Text);
            Assert.False(w.ClockRoll.IsRolling);
            Assert.Equal(0, w.ClockGhostA.Opacity);
        });

        [Fact]
        public void A_second_postponement_carries_the_digits_on_from_where_they_are() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.PendingClock.ActualHeight > 0), "clock never laid out");
            Click(w.Extend15Button);
            var shift = w.ClockRoll.Shift;
            double height = w.PendingClock.ActualHeight;
            Assert.True(PumpUntil(() => shift.Y < height * 0.6 && shift.Y > 0), "never on its way");
            string between = w.PendingClock.Text;
            var first = w.ClockRoll.Moving.ToList();
            double at = shift.Y;
            Click(w.Extend60Button);
            Assert.Equal(between, w.ClockGhostB.Text);
            Assert.InRange(((TranslateTransform)w.ClockGhostB.RenderTransform).Y, 0, at + 0.01);
            Assert.All(first, place => Assert.Contains(place, w.ClockRoll.Moving));
            Assert.True(PumpUntil(() => !w.ClockRoll.IsRolling));
            Assert.Equal(0, shift.Y);
        });

        [Fact]
        public void A_shortened_timer_rolls_from_above_and_a_second_passing_meanwhile_is_shown() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            Assert.True(PumpUntil(() => w.PendingClock.ActualHeight > 0), "clock never laid out");
            w.ClockRoll.Roll("0:45:00", later: false);
            Assert.Equal(-w.PendingClock.ActualHeight, w.ClockRoll.Shift.Y);
            w.ClockRoll.Tick("0:44:59");
            Assert.Equal("0:44:59", w.PendingClock.Text);
            Assert.True(w.ClockRoll.IsRolling);
            Assert.True(PumpUntil(() => !w.ClockRoll.IsRolling));
        });

        [Fact]
        public void The_last_minute_blends_into_its_colour_and_follows_the_theme_again() => Moving(() =>
        {
            var w = Shown(true);
            w.DurHours.Value = 0;
            w.DurMinutes.Value = 10;
            Click(w.StartButton);
            Assert.Same(w.FindResource("Text"), w.PendingClock.Foreground);
            _later = TimeSpan.FromMinutes(9.5);
            w.OnTick();
            Assert.NotSame(w.FindResource("Urgent"), w.PendingClock.Foreground);
            Assert.True(PumpUntil(() => w.PendingClock.Foreground == w.FindResource("Urgent")), "never reached the theme's colour");
        });

        [Fact]
        public void Another_action_rolls_the_start_label_over() => Moving(() =>
        {
            var w = Shown(true);
            double height = w.StartButton.ActualHeight;
            w.ActRestart.IsChecked = true;
            Assert.Equal(Loc.I["StartRestart"], w.StartText.Text);
            Assert.Equal(Loc.I["StartShutdown"], ((TextBlock)w.StartGhostA.Children[1]).Text);
            w.UpdateLayout();
            Assert.Equal(height, w.StartButton.ActualHeight);
            var leaving = (TranslateTransform)w.StartGhostA.RenderTransform;
            SeenBetween(() => w.StartRoll.Shift.Y, w.StartFace.ActualHeight, 0, "label");
            Assert.True(leaving.Y < 0, "the old words leave upwards");

            // The next change takes over what is still coming in.
            w.ActShutdown.IsChecked = true;
            Assert.Equal(Loc.I["StartRestart"], ((TextBlock)w.StartGhostB.Children[1]).Text);
            Assert.True(PumpUntil(() => !w.StartRoll.IsRolling && !w.StartLabel.HasAnimatedProperties));
            Assert.Equal(1, w.StartLabel.Opacity);
            Assert.Equal(0, w.StartRoll.Shift.Y);
            Assert.Equal(0, w.StartGhostA.Opacity);
            Assert.Equal("", ((TextBlock)w.StartGhostB.Children[1]).Text);
        });

        [Fact]
        public void Start_labels_on_their_way_never_overlap_and_never_fade() => Moving(() =>
        {
            var w = Shown(true);
            double face = w.StartFace.ActualHeight;
            Assert.True(face > w.StartLabel.ActualHeight);
            int seen = 0;
            void Look()
            {
                if (!w.StartRoll.IsRolling) return;
                w.UpdateLayout();
                var places = new[] { w.StartGhostA, w.StartGhostB, w.StartLabel }.Where(p => p.Opacity > 0).ToList();
                Assert.All(places, p => Assert.Equal(1, p.Opacity));
                var tops = places.Select(p => p.TranslatePoint(new Point(), w.StartFace).Y).OrderBy(y => y).ToList();
                for (int i = 1; i < tops.Count; i++) Assert.Equal(face, tops[i] - tops[i - 1], 1);
                seen++;
            }
            w.ActSleep.IsChecked = true;
            Assert.True(PumpUntil(() => w.StartRoll.Shift.Y < face * 0.9, Look));
            // Two more changes before the first is over.
            w.ActRestart.IsChecked = true;
            Look();
            PumpUntil(() => w.StartRoll.Shift.Y < face * 0.9, Look);
            w.ActShutdown.IsChecked = true;
            Look();
            Assert.True(PumpUntil(() => !w.StartRoll.IsRolling, Look));
            Assert.True(seen > 4, $"seen {seen} times");
            Assert.Equal(0, w.StartGhostA.Opacity);
            Assert.Equal(0, w.StartGhostB.Opacity);
            Assert.Equal(1, w.StartLabel.Opacity);
        });

        [Fact]
        public void The_rolling_start_label_is_cut_off_only_at_the_edge_of_the_button() => Moving(() =>
        {
            var w = Shown(true);
            double height = w.StartButton.ActualHeight;
            Assert.True(w.StartFace.ClipToBounds, "nothing cuts the rolling words off");
            for (DependencyObject at = w.StartLabel; at != w.StartButton; at = VisualTreeHelper.GetParent(at))
            {
                if (!(at is FrameworkElement part) || !part.ClipToBounds) continue;
                double top = part.TranslatePoint(new Point(), w.StartButton).Y;
                Assert.InRange(top, 0, 1.5);
                Assert.InRange(top + part.ActualHeight, height - 1.5, height);
            }
            // The words rest in the middle of the button, as before.
            double middle = w.StartLabel.TranslatePoint(new Point(0, w.StartLabel.ActualHeight / 2), w.StartButton).Y;
            Assert.InRange(middle, height / 2 - 1, height / 2 + 1);
        });

        [Fact]
        public void A_refused_duration_shakes_the_fields_once() => Moving(() =>
        {
            var w = Shown(true);
            // How far it swings comes from the motion itself: which of its frames are drawn depends on the PC.
            var swings = Effects.ShakeMotion().KeyFrames.Cast<System.Windows.Media.Animation.DoubleKeyFrame>().Select(k => k.Value).ToList();
            Assert.True(swings.Min() < -1 && swings.Max() > 1 && swings.Last() == 0, string.Join(" ", swings));
            w.DurHours.Value = 999;
            w.DurMinutes.Value = 59;
            bool moved = false;
            w.DurMinutes.Step(1);
            var shift = Assert.IsType<TranslateTransform>(w.CountdownPanel.RenderTransform);
            // Every step the animation takes, not only those a poll happens to see on a busy PC.
            shift.Changed += (o, e) => moved |= Math.Abs(shift.X) > 0.5;
            Assert.True(PumpUntil(() => !shift.HasAnimatedProperties));
            Assert.True(moved, "the fields never moved");
            Assert.Equal(0, shift.X);
            w.DurMinutes.Step(1);
            Assert.False(shift.HasAnimatedProperties);
        });

        // ---- check mark, switch, menu, copy ----

        [Fact]
        public void The_spring_starts_softly_and_goes_past_its_end_once_by_less_than_a_tenth()
        {
            var at = Enumerable.Range(0, 201).Select(i => Motion.Spring.Ease(i / 200.0)).ToList();
            Assert.InRange(at[10], 0, 0.1);
            Assert.InRange(at.Max(), 1.04, 1.1);
            Assert.Equal(1, at[200], 6);
            int peak = at.IndexOf(at.Max());
            for (int i = 1; i <= peak; i++) Assert.True(at[i] >= at[i - 1]);
            for (int i = peak + 1; i <= 200; i++) Assert.True(at[i] <= at[i - 1] && at[i] >= 1 - 1e-6);
        }

        [Fact]
        public void A_check_mark_pops_in() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            w.Close();
            Assert.True(PumpUntil(() => !w.CloseConfirm.HasAnimatedProperties));
            w.CloseDontAsk.IsChecked = true;
            var mark = (UIElement)w.CloseDontAsk.Template.FindName("Check", w.CloseDontAsk);
            Assert.Equal(Visibility.Visible, mark.Visibility);
            SeenBetween(() => mark.Opacity, 0, 1, "check mark");
            Assert.True(PumpUntil(() => !mark.HasAnimatedProperties));
            Assert.Equal(1, mark.Opacity);
            Assert.Equal(1, ((ScaleTransform)mark.RenderTransform).ScaleX);
        });

        [Fact]
        public void The_switch_stretches_on_its_way_and_turns_back_from_where_it_is() => Moving(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);
            w.Close();
            Assert.True(PumpUntil(() => !w.CloseConfirm.HasAnimatedProperties));
            var knob = (FrameworkElement)w.CloseTimerToggle.Template.FindName("Knob", w.CloseTimerToggle);
            double Left() => knob.TranslatePoint(new Point(knob.ActualWidth / 2, 0), w.CloseTimerToggle).X;
            double on = Left();

            w.CloseTimerToggle.IsChecked = false;
            w.UpdateLayout();
            Assert.Equal(on, Left(), 0);
            var group = (TransformGroup)knob.RenderTransform;
            var stretch = (ScaleTransform)group.Children[0];
            double widest = 1;
            Assert.True(PumpUntil(() => Left() < on - 5 && widest > 1.05, () => widest = Math.Max(widest, stretch.ScaleX)), "no stretch seen");

            double before = Left();
            w.CloseTimerToggle.IsChecked = true;
            w.UpdateLayout();
            Assert.InRange(Left(), before - 1, before + 6);
            Assert.True(PumpUntil(() => !stretch.HasAnimatedProperties && !group.Children[1].HasAnimatedProperties));
            Assert.Equal(on, Left(), 1);
            Assert.Equal(1, stretch.ScaleX);
        });

        [Fact]
        public void A_menu_grows_from_the_point_nearest_to_the_pointer()
        {
            var size = new Size(200, 100);
            Assert.Equal(new Point(0, 0), Effects.Origin(new Point(-5, -5), size));
            Assert.Equal(new Point(1, 1), Effects.Origin(new Point(400, 300), size));
            Assert.Equal(new Point(0.5, 0), Effects.Origin(new Point(100, -9), size));
            Assert.Equal(new Point(0, 0), Effects.Origin(new Point(5, 5), new Size()));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void An_opening_menu_grows_unless_motion_is_reduced(bool animate) => Moving(() =>
        {
            var w = Shown(animate);
            // The built-in effect would run on top of ours.
            Assert.Equal(PopupAnimation.None, w.FindResource(SystemParameters.MenuPopupAnimationKey));
            // Laid out but never opened: Windows would move a real menu onto the nearest screen.
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "One" });
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));

            var face = (FrameworkElement)VisualTreeHelper.GetChild(menu, 0);
            Assert.Equal(animate, face.HasAnimatedProperties);
            if (!animate) return;
            var scale = Assert.IsType<ScaleTransform>(face.RenderTransform);
            Assert.Equal(Effects.MenuFrom, scale.ScaleX);
            Assert.True(PumpUntil(() => !face.HasAnimatedProperties && !scale.HasAnimatedProperties));
            Assert.Equal(1, face.Opacity);
            Assert.Equal(1, scale.ScaleX);
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void The_copy_button_shows_a_check_for_a_moment(bool animate) => Moving(() =>
        {
            MainWindow.CopiedTime = TimeSpan.FromMilliseconds(400);
            var w = Shown(animate);
            w.ShowError("ErrStart", "detail", false);
            w.UpdateLayout();
            double width = w.CopyButton.ActualWidth;
            w.ShowCopied();
            Assert.True(w.ShowsCopied);
            Assert.Equal(Loc.I["Copied"], System.Windows.Automation.AutomationProperties.GetName(w.CopyButton));
            Assert.True(PumpUntil(() => w.CopyCheck.Opacity == 1 && w.CopyLabel.Opacity == 0), "check never shown");
            w.UpdateLayout();
            Assert.Equal(width, w.CopyButton.ActualWidth);
            Assert.True(PumpUntil(() => !w.ShowsCopied && w.CopyCheck.Opacity == 0 && w.CopyLabel.Opacity == 1), "label never came back");
            Assert.Equal(Loc.I["Copy"], System.Windows.Automation.AutomationProperties.GetName(w.CopyButton));
        });

        [Fact]
        public void The_window_edge_follows_a_closing_card_even_when_input_never_gets_a_turn() => Moving(() =>
        {
            var w = Shown(true);
            w.ActHibernate.IsChecked = true;
            w.StartButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(PumpUntil(() => w.NoticeArea.IsMoving), "the card never opened");
            Assert.True(PumpUntil(() => !w.NoticeArea.IsMoving && !w.IsFollowingSlide), "the card never came to rest");

            // A busy PC, where something always goes before input: whatever waits for its turn there never runs.
            // Gives up after a while, so a slide that never ends fails the test instead of hanging it.
            var busy = System.Diagnostics.Stopwatch.StartNew();
            void Busy() => w.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                new Action(() => { if (w.NoticeArea.IsMoving && busy.Elapsed < TimeSpan.FromSeconds(5)) Busy(); }));
            int frames = 0;
            var heights = new List<double>();
            EventHandler look = (s, e) =>
            {
                if (!w.NoticeArea.IsMoving) return;
                frames++;
                heights.Add(ShownHeight(w));
            };
            CompositionTarget.Rendering += look;
            try
            {
                w.AbortButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                w.UpdateLayout();
                Assert.True(w.NoticeArea.IsMoving);
                Busy();
                Assert.True(PumpUntil(() => frames > 0 && !w.NoticeArea.IsMoving), "the slide never ended");
            }
            finally
            {
                CompositionTarget.Rendering -= look;
            }
            Assert.True(heights.Distinct().Count() >= 5,
                $"the edge did not follow in {frames} frames: " + string.Join(", ", heights.Distinct()));
        });
    }
}
