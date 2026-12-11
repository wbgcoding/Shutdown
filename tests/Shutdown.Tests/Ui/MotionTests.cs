using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>Animations: frame rate, the day roll, the spinner roll, clips at the arrows, the mode switch slide.</summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class MotionTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownMotionTests-" + Guid.NewGuid().ToString("N"));
        readonly DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 5, 0, 0, DateTimeKind.Utc);
        readonly List<MainWindow> _windows = new List<MainWindow>();
        readonly bool _animations = Motion.Animations;
        readonly Func<bool> _systemAllows = Motion.SystemAllows;

        public MotionTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.CloseWithoutAsking();
                Motion.Animations = _animations;
                Motion.SystemAllows = _systemAllows;
                Loc.I.Apply("en");
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

        static readonly DateTime Day = new DateTime(2026, 10, 16);

        /// <summary>A window far off every screen and out of the taskbar, so a test never shows anything.</summary>
        MainWindow Shown(bool animate)
        {
            Loc.I.Apply("en");
            MainWindow.Uptime = () => _now.ToUniversalTime() - Boot;
            MainWindow.BootMarker = () => "boot:7";
            var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(store, new Settings(), new FakeRunner(), new FakeRunnerControl(), () => _now);
            _windows.Add(w);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -30000;
            w.Top = -30000;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            Motion.Animations = false;
            bool rendered = false;
            w.ContentRendered += (s, e) => rendered = true;
            w.Show();
            w.UpdateLayout();
            // A user can click only once the first frame is on screen; changes before it never slide.
            Assert.True(PumpUntil(() => rendered, TimeSpan.FromSeconds(5)), "the window never drew its first frame");
            Motion.Animations = animate;
            Motion.SystemAllows = () => true;
            return w;
        }

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        /// <summary>Lets the dispatcher run (animations tick) until the condition holds; false after the timeout.</summary>
        static bool PumpUntil(Func<bool> done, TimeSpan timeout, Action eachFrame = null)
        {
            var end = DateTime.UtcNow + timeout;
            while (!done())
            {
                if (DateTime.UtcNow > end) return false;
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background,
                    (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
                Dispatcher.PushFrame(frame);
                timer.Stop();
                eachFrame?.Invoke();
            }
            return true;
        }

        // ---- frame rate ----

        [Theory]
        [InlineData(0, 60)]
        [InlineData(1, 60)]
        [InlineData(30, 60)]
        [InlineData(59, 60)]
        [InlineData(60, 61)]
        [InlineData(75, 76)]
        [InlineData(119, 120)]
        [InlineData(143, 144)]
        [InlineData(144, 145)]
        [InlineData(165, 166)]
        [InlineData(240, 241)]
        [InlineData(360, 361)]
        [InlineData(1000, 500)]
        [InlineData(-5, 60)]
        public void Frame_rate_follows_the_monitor_and_never_drops_under_sixty(int hertz, int expected) =>
            Assert.Equal(expected, Motion.FrameRateFor(hertz));

        [Fact]
        public void Opening_the_window_slides_nothing_and_takes_its_height_at_once() => Sta.Run(() =>
        {
            // Animations on from the start: the layout settles over several passes while the window opens (the date
            // row of date mode changes its height among them), and none of them may slide.
            Loc.I.Apply("en");
            MainWindow.Uptime = () => _now.ToUniversalTime() - Boot;
            MainWindow.BootMarker = () => "boot:7";
            Motion.Animations = true;
            Motion.SystemAllows = () => true;
            var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(store, new Settings { Mode = "At", Action = "Hibernate" }, new FakeRunner(),
                new FakeRunnerControl(), () => _now);
            _windows.Add(w);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -30000;
            w.Top = -30000;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            int moves = 0;
            var heights = new List<double>();
            w.ModeArea.Moving += (previous, drawn, height) => moves++;
            // Only frames after the window is set up count: the layout passes before that never reach the screen.
            bool initialized = false;
            w.SourceInitialized += (s, e) => initialized = true;
            EventHandler frame = (s, e) => { if (initialized) heights.Add(w.ActualHeight); };
            CompositionTarget.Rendering += frame;
            try
            {
                w.Show();
                PumpUntil(() => false, TimeSpan.FromMilliseconds(700));
            }
            finally { CompositionTarget.Rendering -= frame; }

            Assert.Equal(0, moves);
            Assert.Equal(0, w.ModeArea.Offset);
            Assert.NotEmpty(heights);
            Assert.All(heights, h => Assert.Equal(heights[heights.Count - 1], h));
        });

        [Fact]
        public void Every_animation_asks_for_the_current_frame_rate() => Sta.Run(() =>
        {
            var move = Motion.Move(0, 1, new Duration(TimeSpan.FromMilliseconds(100)));
            Assert.Equal(Motion.FrameRate, Timeline.GetDesiredFrameRate(move));
            Assert.Equal(Motion.FrameRate, Timeline.GetDesiredFrameRate(Motion.Paced(new RectAnimation())));
        });

        [Fact]
        public void A_shown_window_reads_the_rate_of_its_monitor() => Sta.Run(() =>
        {
            // A rate no monitor gives: only reading the monitor's rate can move it into the valid range.
            const int sentinel = 1;
            typeof(Motion).GetField("<FrameRate>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .SetValue(null, sentinel);
            Shown(false);
            Assert.NotEqual(sentinel, Motion.FrameRate);
            Assert.InRange(Motion.FrameRate, Motion.MinFrameRate, Motion.MaxFrameRate);
        });

        // ---- day strip ----

        static List<DateTime> FrontDays(DayStrip strip, double step = 0.01)
        {
            var seen = new List<DateTime>();
            double from = strip.Position, to = strip.Count;
            int n = (int)Math.Ceiling(Math.Abs(to - from) / step);
            for (int i = 0; i <= n; i++)
            {
                double p = from + (to - from) * i / n;
                var front = strip.At(p).Front;
                if (seen.Count == 0 || seen[seen.Count - 1] != front) seen.Add(front);
            }
            return seen;
        }

        [Fact]
        public void From_twelve_days_ahead_to_today_the_strip_passes_every_day_in_order()
        {
            var strip = DayStrip.Resting(Day.AddDays(12)).Toward(Day, 0);
            Assert.Equal(-1, strip.Direction);
            Assert.Equal(12, strip.Count);
            Assert.Equal(Day, strip.Target);
            var expected = Enumerable.Range(0, 13).Select(i => Day.AddDays(12 - i)).ToList();
            Assert.Equal(expected, FrontDays(strip));
            var end = strip.At(strip.Count);
            Assert.Equal(Day, end.Front);
            Assert.Equal(0, end.Progress);
        }

        [Fact]
        public void A_forward_jump_passes_every_day_up_to_the_target()
        {
            var strip = DayStrip.Resting(Day).Toward(Day.AddDays(30), 0);
            Assert.Equal(1, strip.Direction);
            Assert.Equal(Enumerable.Range(0, 31).Select(i => Day.AddDays(i)).ToList(), FrontDays(strip));
        }

        // Where each shown day sits, in strip spacings from the middle (only days that can be seen).
        static Dictionary<DateTime, double> Placement(DayStrip strip, double position)
        {
            var (front, next, progress) = strip.At(position);
            var shown = new Dictionary<DateTime, double> { [front] = -strip.Direction * progress };
            if (progress > 0) shown[next] = strip.Direction * (1 - progress);
            return shown;
        }

        [Theory]
        [InlineData(3.4, 10, 7)]   // later target, same way
        [InlineData(3.4, 10, 3)]   // the day leaving the middle: rolls back to it
        [InlineData(3.4, 10, 1)]   // behind: turns around
        [InlineData(3.0, 10, 0)]   // turns around from a day at rest in the middle
        [InlineData(0.6, 12, -4)]  // turns around past the start
        public void A_new_day_during_a_roll_keeps_both_shown_days_in_place(double position, int count, int newTarget)
        {
            var strip = DayStrip.Resting(Day).Toward(Day.AddDays(count), 0);
            var before = Placement(strip, position);
            var next = strip.Toward(Day.AddDays(newTarget), position);
            var after = Placement(next, next.Position);
            Assert.Equal(before.Count, after.Count);
            foreach (var pair in before) Assert.Equal(pair.Value, after[pair.Key], 9);
            Assert.Equal(Day.AddDays(newTarget), next.Target);
            Assert.Equal(Day.AddDays(newTarget), next.At(next.Count).Front);
            Assert.InRange(next.Position, 0, 1);
            Assert.True(next.Count >= 0);
        }

        [Theory]
        [InlineData(0, 60, 0)]
        [InlineData(0.3, 60, 320)]
        [InlineData(1, 60, 320)]
        [InlineData(2, 60, 345)]
        [InlineData(12, 60, 595)]
        [InlineData(13, 60, 620)]
        public void A_roll_takes_longer_for_more_days(double days, int frameRate, int ms) =>
            Assert.Equal(TimeSpan.FromMilliseconds(ms), DayRoll.Duration(days, frameRate));

        [Theory]
        [InlineData(61)]
        [InlineData(75)]
        [InlineData(145)]
        [InlineData(241)]
        public void No_frame_moves_the_strip_over_more_than_one_day_up_to_the_cap(int frameRate)
        {
            double frame = 1000.0 / (frameRate - 1);
            // The ease starts pi/2 times faster than the average: days per frame at the start.
            for (int days = 1; days <= 365; days++)
            {
                var time = DayRoll.Duration(days, frameRate);
                Assert.True(time <= DayRoll.MaxTime);
                double peak = Math.PI / 2 * days / time.TotalMilliseconds * frame;
                if (time < DayRoll.MaxTime) Assert.True(peak <= 1, $"{days} days at {frameRate}: {peak:0.00} days in the first frame");
            }
            // A month still shows every day at 60 Hz, and the longest jump ends at the cap.
            Assert.True(DayRoll.Duration(30, 61) < DayRoll.MaxTime);
            Assert.Equal(DayRoll.MaxTime, DayRoll.Duration(365, 61));
        }

        // ---- day roll on two texts ----

        static (DayRoll Roll, TextBlock Front, TextBlock Back) Roller(double spacing = 100)
        {
            var front = new TextBlock();
            var back = new TextBlock();
            return (new DayRoll(front, back, d => d.ToString("yyyy-MM-dd"), () => spacing), front, back);
        }

        static double X(TextBlock t) => ((TranslateTransform)t.RenderTransform).X;

        [Fact]
        public void The_texts_show_the_two_days_at_their_place_on_the_strip() => Sta.Run(() =>
        {
            var (roll, front, back) = Roller();
            roll.Show(Day, false);
            Assert.Equal("2026-10-16", front.Text);
            Assert.Equal(0, back.Opacity);
            Assert.Equal(0, X(front));

            roll.Show(Day.AddDays(12), true);
            Assert.True(roll.Rolling);
            Assert.Equal(Day.AddDays(12), roll.Day);
            // The roll starts where the old day is.
            Assert.Equal("2026-10-16", front.Text);

            roll.Seek(new DayStrip(roll.Strip.Base, roll.Strip.Direction, 2.25, roll.Strip.Count));
            Assert.Equal("2026-10-18", front.Text);
            Assert.Equal(-25, X(front), 9);
            Assert.Equal("2026-10-19", back.Text);
            Assert.Equal(75, X(back), 9);
            Assert.True(front.Opacity > back.Opacity);

            // Back to an earlier day mid-roll: the same two texts stay where they are.
            var shown = new[] { (front.Text, X(front)), (back.Text, X(back)) }.OrderBy(t => t.Item1).ToArray();
            roll.Show(Day, true);
            var after = new[] { (front.Text, X(front)), (back.Text, X(back)) }.OrderBy(t => t.Item1).ToArray();
            Assert.Equal(shown, after);
            Assert.Equal(Day, roll.Day);
            Assert.Equal(-1, roll.Strip.Direction);
        });

        [Fact]
        public void A_sliding_day_moves_in_whole_screen_pixels() => Sta.Run(() =>
        {
            Assert.Equal(-33, DayRoll.Snap(-33.4, 1), 9);
            Assert.Equal(12.5, DayRoll.Snap(12.4, 0.5), 9);
            Assert.Equal(26.0 / 1.5, DayRoll.Snap(17.1, 1 / 1.5), 9);

            var (roll, front, back) = Roller(spacing: 101);
            roll.Show(Day, false);
            roll.Show(Day.AddDays(1), true);
            roll.Seek(new DayStrip(roll.Strip.Base, roll.Strip.Direction, 0.337, roll.Strip.Count));
            // 0.337 * 101 = 34.04: drawn between two pixels the text would blur.
            Assert.Equal(-34, X(front), 9);
            Assert.Equal(67, X(back), 9);
            // The day leaving stays easy to read.
            Assert.True(front.Opacity >= 0.85, $"opacity {front.Opacity}");
        });

        [Fact]
        public void A_roll_runs_to_its_end_and_rests_on_the_day() => Sta.Run(() =>
        {
            var (roll, front, back) = Roller();
            roll.Show(Day, false);
            roll.Show(Day.AddDays(5), true);
            var seen = new List<string>();
            Assert.True(PumpUntil(() => !roll.Rolling, TimeSpan.FromSeconds(5), () =>
            {
                if (seen.Count == 0 || seen[seen.Count - 1] != front.Text) seen.Add(front.Text);
            }), "the roll never ended");
            Assert.Equal("2026-10-21", front.Text);
            Assert.Equal(0, X(front));
            Assert.Equal(1, front.Opacity);
            Assert.Equal(0, back.Opacity);
            // Shown days only ever move forward.
            Assert.Equal(seen.OrderBy(s => s).ToList(), seen);
        });

        // ---- spinner roll ----

        [Theory]
        [InlineData(null, 190)]
        [InlineData(400, 190)]
        [InlineData(190, 190)]
        [InlineData(120, 120)]
        [InlineData(70, 70)]
        [InlineData(30, 70)]
        [InlineData(0, 70)]
        public void Quick_steps_roll_in_the_time_since_the_last_one(int? sinceMs, int expectedMs) =>
            Assert.Equal(TimeSpan.FromMilliseconds(expectedMs),
                NumberSpinner.RollTimeAfter(sinceMs is int ms ? TimeSpan.FromMilliseconds(ms) : (TimeSpan?)null));

        // ---- clips at the arrow icons ----

        [Fact]
        public void Between_two_icons_the_clip_runs_from_one_inner_edge_to_the_other()
        {
            var host = new Size(100, 30);
            Assert.Equal(new Rect(-8, 0, 116, 30),
                ArrowClip.Between(host, new Rect(-20, 5, 12, 12), new Rect(108, 5, 12, 12), Orientation.Horizontal));
            Assert.Equal(new Rect(0, -6, 100, 42),
                ArrowClip.Between(host, new Rect(40, -14, 10, 8), new Rect(40, 36, 10, 8), Orientation.Vertical));
            Assert.Equal(new Rect(host), ArrowClip.Between(host, Rect.Empty, new Rect(0, 0, 1, 1), Orientation.Horizontal));
        }

        static Rect InkIn(IconGlyph icon, Visual host) => icon.TransformToVisual(host).TransformBounds(icon.InkBounds);

        [Fact]
        public void The_date_is_cut_off_where_the_arrow_icons_begin() => Sta.Run(() =>
        {
            var w = Shown(false);
            w.ModeAt.IsChecked = true;
            w.UpdateLayout();
            var clip = Assert.IsType<RectangleGeometry>(w.DateHost.Clip).Rect;
            var prev = InkIn(w.PrevDayIcon, w.DateHost);
            var next = InkIn(w.NextDayIcon, w.DateHost);
            // Past the text's own area on both sides, into the buttons, up to the icons.
            Assert.True(clip.Left < -4, $"clip starts at {clip.Left}");
            Assert.True(clip.Right > w.DateHost.ActualWidth + 4, $"clip ends at {clip.Right} of {w.DateHost.ActualWidth}");
            Assert.Equal(prev.Right, clip.Left, 6);
            Assert.Equal(next.Left, clip.Right, 6);
            Assert.Equal(w.DateHost.ActualWidth / 2, clip.Left + clip.Width / 2, 0);
        });

        [Fact]
        public void Rolling_digits_are_cut_off_where_the_arrow_icons_begin() => Sta.Run(() =>
        {
            var w = Shown(false);
            foreach (var spinner in new[] { w.DurHours, w.DurMinutes })
            {
                var host = spinner.Roller;
                var clip = Assert.IsType<RectangleGeometry>(host.Clip).Rect;
                Assert.True(clip.Top < -2, $"clip starts at {clip.Top}");
                Assert.True(clip.Bottom > host.ActualHeight + 2, $"clip ends at {clip.Bottom} of {host.ActualHeight}");
                Assert.Equal(InkIn(spinner.UpIcon, host).Bottom, clip.Top, 6);
                Assert.Equal(InkIn(spinner.DownIcon, host).Top, clip.Bottom, 6);
                // A number travels until it is fully behind the clip edge.
                Assert.True(spinner.RollDistance >= host.ActualHeight / 2 - clip.Top);
            }
        });

        // ---- window ----

        [Fact]
        public void Today_after_twelve_days_flips_back_through_every_day() => Sta.Run(() =>
        {
            var w = Shown(false);
            w.ModeAt.IsChecked = true;
            for (int i = 0; i < 12; i++) Click(w.NextDay);
            w.UpdateLayout();
            Assert.Equal(Loc.I.DateText(Day.AddDays(12)), w.DateLabel.Text);

            Motion.Animations = true;
            Click(w.TodayChip);
            Assert.True(w.DayRoller.Rolling);
            Assert.Equal(Day, w.DayRoller.Day);
            var seen = new List<string> { w.DateLabel.Text };
            Assert.True(PumpUntil(() => !w.DayRoller.Rolling, TimeSpan.FromSeconds(5), () =>
            {
                if (seen[seen.Count - 1] != w.DateLabel.Text) seen.Add(w.DateLabel.Text);
            }), "the roll never ended");
            Assert.Equal(Loc.I.DateText(Day), w.DateLabel.Text);
            Assert.Equal(Loc.I.DateText(Day.AddDays(12)), seen[0]);
            // Every shown day lies on the way, in order, ending on today.
            var all = Enumerable.Range(0, 13).Select(i => Loc.I.DateText(Day.AddDays(12 - i))).ToList();
            var at = seen.Select(s => all.IndexOf(s)).ToList();
            Assert.DoesNotContain(-1, at);
            Assert.Equal(at.OrderBy(i => i).ToList(), at);
            Assert.Equal(12, at[at.Count - 1]);
        });

        [Fact]
        public void A_new_day_during_the_cascade_ends_there() => Sta.Run(() =>
        {
            var w = Shown(false);
            w.ModeAt.IsChecked = true;
            for (int i = 0; i < 20; i++) Click(w.NextDay);
            w.UpdateLayout();
            Motion.Animations = true;
            Click(w.TodayChip);
            Assert.True(PumpUntil(() => w.DayRoller.Strip.Position > 3, TimeSpan.FromSeconds(5)), "the roll never got going");
            Assert.True(w.DayRoller.Rolling);
            Click(w.TomorrowChip);
            Assert.True(w.DayRoller.Rolling);
            Assert.Equal(Day.AddDays(1), w.DayRoller.Day);
            Assert.True(PumpUntil(() => !w.DayRoller.Rolling, TimeSpan.FromSeconds(5)), "the roll never ended");
            Assert.Equal(Loc.I.DateText(Day.AddDays(1)), w.DateLabel.Text);
        });

        [Fact]
        public void Reduced_motion_shows_the_new_day_at_once() => Sta.Run(() =>
        {
            var w = Shown(true);
            Motion.SystemAllows = () => false;
            w.ModeAt.IsChecked = true;
            for (int i = 0; i < 5; i++) Click(w.NextDay);
            Click(w.TodayChip);
            Assert.False(w.DayRoller.Rolling);
            Assert.Equal(Loc.I.DateText(Day), w.DateLabel.Text);
            w.ModeCountdown.IsChecked = true;
            w.UpdateLayout();
            Assert.False(w.ModeArea.IsMoving);
        });

        [Fact]
        public void A_mode_switch_slides_the_card_edge_and_the_rows_below_without_resizing_each_frame() => Sta.Run(() =>
        {
            var w = Shown(true);
            double before = w.ActualHeight;
            w.ModeAt.IsChecked = true;
            w.UpdateLayout();
            Assert.True(w.ModeArea.IsMoving);
            double offset = w.ModeArea.Offset;
            Assert.NotEqual(0, offset);
            Assert.Equal(offset, w.MainCard.Extend);
            Assert.Equal(offset, ((TranslateTransform)w.BelowCard.RenderTransform).Y);
            // The window holds one height for the whole slide.
            Assert.Equal(SizeToContent.Manual, w.SizeToContent);
            double held = w.Height;
            Assert.True(held >= before || offset < 0);

            var heights = new HashSet<double>();
            int frames = 0, layouts = 0;
            EventHandler onFrame = (s, e) => frames++;
            EventHandler onLayout = (s, e) => layouts++;
            CompositionTarget.Rendering += onFrame;
            w.LayoutUpdated += onLayout;
            try
            {
                Assert.True(PumpUntil(() => !w.ModeArea.IsMoving, TimeSpan.FromSeconds(5), () =>
                {
                    if (w.ModeArea.IsMoving) heights.Add(w.ActualHeight);
                    Assert.Equal(w.ModeArea.Offset, w.MainCard.Extend);
                }), "the slide never ended");
            }
            finally
            {
                CompositionTarget.Rendering -= onFrame;
                w.LayoutUpdated -= onLayout;
            }
            Assert.Single(heights);
            // The slide moves transforms, a clip and a drawn shape: frames pass without a layout pass each.
            Assert.True(frames >= 8, $"only {frames} frames");
            Assert.True(layouts <= 3, $"{layouts} layout passes in {frames} frames");
            Assert.Equal(0, w.MainCard.Extend);
            Assert.Equal(0, ((TranslateTransform)w.BelowCard.RenderTransform).Y);
            Assert.Equal(SizeToContent.Height, w.SizeToContent);
        });

        [Fact]
        public void A_slide_cut_short_by_another_change_still_gives_the_window_its_fitting_height_back() => Sta.Run(() =>
        {
            var w = Shown(true);
            w.ModeAt.IsChecked = true;
            w.UpdateLayout();
            Assert.True(w.ModeArea.IsMoving);
            Assert.Equal(SizeToContent.Manual, w.SizeToContent);
            // Motion stops (reduced motion switched on) while the slide runs, then the content changes height again.
            Motion.SystemAllows = () => false;
            w.ModeCountdown.IsChecked = true;
            w.UpdateLayout();
            Assert.False(w.ModeArea.IsMoving);
            Assert.True(PumpUntil(() => w.SizeToContent == SizeToContent.Height, TimeSpan.FromSeconds(5)),
                "the window kept its held height");
            Assert.Equal(0, w.MainCard.Extend);
        });

        [Fact]
        public void The_card_draws_its_bottom_edge_where_the_slide_is() => Sta.Run(() =>
        {
            var card = new Card { Padding = new Thickness(12, 10, 12, 10), Child = new Border { Width = 50, Height = 20 } };
            card.Measure(new Size(200, double.PositiveInfinity));
            card.Arrange(new Rect(card.DesiredSize));
            Assert.True(card.IsMeasureValid && card.IsArrangeValid);
            Assert.Equal(new Size(76, 42), card.RenderSize);
            Assert.Equal(new Rect(0, 0, 76, 42), card.DrawnBounds);
            card.Extend = -10;
            Assert.Equal(new Rect(0, 0, 76, 32), card.DrawnBounds);
            card.Extend = 15;
            Assert.Equal(new Rect(0, 0, 76, 57), card.DrawnBounds);
            Assert.True(card.IsMeasureValid && card.IsArrangeValid);
        });

        [Fact]
        public void The_pending_card_fades_in_and_rises_after_a_start_and_rests_sharp() => Sta.Run(() =>
        {
            var w = Shown(true);
            Click(w.StartButton);

            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.True(w.PendingCard.HasAnimatedProperties, "the card should fade in");
            double lastOpacity = 0, lastY = 8;
            bool settled = PumpUntil(() => !w.PendingCard.HasAnimatedProperties, TimeSpan.FromSeconds(5), () =>
            {
                double opacity = w.PendingCard.Opacity, y = ((TranslateTransform)w.PendingCard.RenderTransform).Y;
                Assert.True(opacity >= lastOpacity - 1e-9 && opacity <= 1, $"opacity {lastOpacity} -> {opacity}");
                Assert.True(y <= lastY + 1e-9 && y >= 0 && y <= 8, $"rise {lastY} -> {y}");
                lastOpacity = opacity;
                lastY = y;
            });
            Assert.True(settled, "the card never came to rest");
            Assert.Equal(1, w.PendingCard.Opacity);
            Assert.Equal(0, ((TranslateTransform)w.PendingCard.RenderTransform).Y);
        });

        [Fact]
        public void The_pending_card_appears_at_once_without_motion_and_is_not_redone_every_tick() => Sta.Run(() =>
        {
            var w = Shown(false);
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Assert.False(w.PendingCard.HasAnimatedProperties);
            Assert.Equal(1, w.PendingCard.Opacity);

            // The card stays through later updates: no second fade once it is there.
            Motion.Animations = true;
            Motion.SystemAllows = () => true;
            PumpUntil(() => false, TimeSpan.FromMilliseconds(1200));
            Assert.False(w.PendingCard.HasAnimatedProperties);
            Assert.Equal(1, w.PendingCard.Opacity);
        });
    }
}
