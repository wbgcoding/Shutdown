using System;
using System.Collections.Generic;
using System.IO;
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
    /// <summary>The fade of the close question: instant with motion off, a quick fade in and out with it on.</summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class CloseConfirmMotionTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownCloseFadeTests-" + Guid.NewGuid().ToString("N"));
        readonly DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 7, 0, 0, DateTimeKind.Local).ToUniversalTime();
        readonly List<MainWindow> _windows = new List<MainWindow>();
        readonly bool _animations = Motion.Animations;
        readonly Func<bool> _systemAllows = Motion.SystemAllows;

        public CloseConfirmMotionTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.CloseWithoutAsking();
                Motion.Animations = _animations;
                Motion.SystemAllows = _systemAllows;
                TestEnvironment.RestoreWindowSeams();
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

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

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        /// <summary>A window with a pending schedule that has drawn its first frame, far off every screen.</summary>
        MainWindow Scheduled(bool animate)
        {
            Loc.I.Apply("en");
            MainWindow.Uptime = () => _now.ToUniversalTime() - Boot;
            MainWindow.BootMarker = () => "boot:7";
            var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(store, new Settings(), new FakeRunner(), new FakeRunnerControl(), () => _now);
            _windows.Add(w);
            w.ShowActivated = false;
            Motion.Animations = false;
            bool rendered = false;
            w.ContentRendered += (s, e) => rendered = true;
            OffScreen.Show(w);
            w.UpdateLayout();
            Assert.True(PumpUntil(() => rendered, TimeSpan.FromSeconds(5)), "the window never drew its first frame");
            Click(w.StartButton);
            Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);
            Motion.Animations = animate;
            Motion.SystemAllows = () => true;
            return w;
        }

        static TranslateTransform Shift(MainWindow w) => w.CloseCard.RenderTransform as TranslateTransform;

        static bool AtRest(MainWindow w) =>
            !w.CloseConfirm.HasAnimatedProperties && w.CloseCard.Opacity == 1 && w.CloseBody.Opacity == 1 &&
            w.CloseDim.Opacity == 0.6 && w.CloseCard.Clip == null && (Shift(w)?.X ?? 0) == 0 && (Shift(w)?.Y ?? 0) == 0;

        /// <summary>The part of the card that shows, in the window.</summary>
        static Rect Shape(MainWindow w)
        {
            var shape = w.CloseCard.Clip.Bounds;
            shape.Intersect(new Rect(w.CloseCard.RenderSize));
            return w.CloseCard.TransformToAncestor(w).TransformBounds(shape);
        }

        static Rect Place(MainWindow w, FrameworkElement e) => e.TransformToAncestor(w).TransformBounds(new Rect(e.RenderSize));

        static void Same(Rect expected, Rect actual)
        {
            Assert.Equal(expected.X, actual.X, 1);
            Assert.Equal(expected.Y, actual.Y, 1);
            Assert.Equal(expected.Width, actual.Width, 1);
            Assert.Equal(expected.Height, actual.Height, 1);
        }

        [Fact]
        public void With_motion_off_the_question_shows_and_hides_at_once() => Sta.Run(() =>
        {
            var w = Scheduled(false);
            w.Close();

            Assert.True(w.IsCloseConfirmOpen);
            Assert.Equal(Visibility.Visible, w.CloseConfirm.Visibility);
            Assert.True(AtRest(w));

            Click(w.CloseBackButton);
            Assert.False(w.IsCloseConfirmOpen);
            Assert.Equal(Visibility.Collapsed, w.CloseConfirm.Visibility);
            Assert.True(AtRest(w));
            Assert.True(w.MainContent.IsEnabled);
        });

        [Fact]
        public void With_motion_on_the_question_grows_out_of_the_close_button_to_rest() => Sta.Run(() =>
        {
            var w = Scheduled(true);
            w.Close();

            Assert.True(w.IsCloseConfirmOpen);
            Assert.Equal(Visibility.Visible, w.CloseConfirm.Visibility);
            Assert.True(w.CloseConfirm.HasAnimatedProperties, "the question should grow");
            // A transform given to an element for the first time counts from its next layout on.
            w.UpdateLayout();
            Same(Place(w, w.CloseButton), Shape(w));
            Assert.Equal(0, w.CloseBody.Opacity);
            Assert.Equal(0, w.CloseDim.Opacity);
            Assert.True(w.CloseQuitButton.IsKeyboardFocused, "focus does not wait for the motion");

            var last = Shape(w);
            int between = 0;
            bool settled = PumpUntil(() => AtRest(w), TimeSpan.FromSeconds(5), () =>
            {
                if (w.CloseCard.Clip == null) return;
                var shape = Shape(w);
                Assert.True(shape.Width >= last.Width - 1e-6 && shape.Height >= last.Height - 1e-6, $"{last} -> {shape}");
                Assert.True(shape.Left <= last.Left + 1e-6 && shape.Bottom >= last.Bottom - 1e-6, $"{last} -> {shape}");
                if (shape.Width > last.Width) between++;
                last = shape;
            });
            Assert.True(between > 0, "never seen on its way");
            Assert.True(settled, "the question never came to rest");
            Assert.Equal(Visibility.Visible, w.CloseConfirm.Visibility);
            Assert.True(w.IsCloseConfirmOpen);
        });

        [Fact]
        public void With_motion_on_the_question_is_closed_at_once_and_gone_once_it_is_back_in_the_close_button() => Sta.Run(() =>
        {
            var w = Scheduled(true);
            w.Close();
            Assert.True(PumpUntil(() => AtRest(w), TimeSpan.FromSeconds(5)));

            Click(w.CloseBackButton);
            Assert.False(w.IsCloseConfirmOpen);
            Assert.True(w.MainContent.IsEnabled);
            Assert.Equal(Visibility.Visible, w.CloseConfirm.Visibility);
            Assert.True(w.CloseConfirm.HasAnimatedProperties, "the question should go back");
            Assert.False(w.CloseConfirm.IsHitTestVisible, "clicks must reach the window during the fade");

            var last = Place(w, w.CloseCard);
            Assert.True(PumpUntil(() => w.CloseConfirm.Visibility == Visibility.Collapsed, TimeSpan.FromSeconds(5),
                () => { if (w.CloseCard.Clip != null) last = Shape(w); }));
            Assert.True(last.Width < w.CloseCard.ActualWidth, "never seen on its way");
            Assert.True(AtRest(w));
            Assert.True(w.CloseConfirm.IsHitTestVisible);
            Assert.False(w.IsCloseConfirmOpen);
        });

        [Fact]
        public void Asking_again_during_the_fade_out_brings_the_question_back_and_it_stays() => Sta.Run(() =>
        {
            var w = Scheduled(true);
            w.Close();
            Assert.True(PumpUntil(() => AtRest(w), TimeSpan.FromSeconds(5)));

            Click(w.CloseBackButton);
            Assert.False(w.IsCloseConfirmOpen);
            Assert.True(w.CloseConfirm.HasAnimatedProperties);
            w.Close();

            Assert.True(w.IsCloseConfirmOpen);
            Assert.False(w.MainContent.IsEnabled);
            Assert.True(w.CloseConfirm.IsHitTestVisible);
            Assert.True(PumpUntil(() => AtRest(w), TimeSpan.FromSeconds(5)), "the question never came back to rest");
            // Long enough for the fade out that was stopped to have ended: it must not collapse the question.
            PumpUntil(() => false, TimeSpan.FromMilliseconds(400));
            Assert.Equal(Visibility.Visible, w.CloseConfirm.Visibility);
            Assert.True(w.IsCloseConfirmOpen);
            Assert.True(AtRest(w));
        });

        [Fact]
        public void Dismissing_on_the_way_turns_around_where_the_question_is() => Sta.Run(() =>
        {
            var w = Scheduled(true);
            w.Close();
            double Progress() => (double)w.CloseConfirm.GetValue(GrowOut.ProgressProperty);
            Assert.True(PumpUntil(() => Progress() > 0.2, TimeSpan.FromSeconds(5)));
            double at = Progress();
            Click(w.CloseBackButton);
            Assert.InRange(Progress(), 0, at + 0.05);
            Assert.True(PumpUntil(() => w.CloseConfirm.Visibility == Visibility.Collapsed, TimeSpan.FromSeconds(5),
                () => Assert.True(w.CloseConfirm.Visibility != Visibility.Visible || Progress() <= at + 0.05)));
            Assert.True(AtRest(w));
        });

        [Fact]
        public void Quitting_with_the_timer_off_hides_the_question_without_a_fade() => Sta.Run(() =>
        {
            var w = Scheduled(true);
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            w.Close();
            Assert.True(PumpUntil(() => AtRest(w), TimeSpan.FromSeconds(5)));

            w.CloseTimerToggle.IsChecked = false;
            Click(w.CloseQuitButton);

            Assert.False(w.IsCloseConfirmOpen);
            Assert.Equal(Visibility.Collapsed, w.CloseConfirm.Visibility);
            Assert.True(closed);
        });
    }
}
