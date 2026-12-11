using System;
using System.Threading;
using System.Windows.Media.Animation;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>The cubic Bezier easing behind <see cref="Motion.Standard"/> and <see cref="Motion.Exit"/>.</summary>
    [Trait("Layer", "Ui")]
    public class BezierEaseTests
    {
        // Reference: walk the curve in many small steps of its parameter and read y where x passes the asked time.
        // Independent of the solver under test (no Newton, no bisection).
        static double Reference(double x1, double y1, double x2, double y2, double x)
        {
            const int n = 2000000;
            double Axis(double p1, double p2, double t) =>
                3 * (1 - t) * (1 - t) * t * p1 + 3 * (1 - t) * t * t * p2 + t * t * t;
            double px = 0, py = 0;
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n, cx = Axis(x1, x2, t), cy = Axis(y1, y2, t);
                if (cx >= x) return py + (cy - py) * (x - px) / (cx - px);
                px = cx; py = cy;
            }
            return 1;
        }

        [Theory]
        [InlineData(0.2, 0, 0, 1)]
        [InlineData(0.3, 0, 1, 1)]
        [InlineData(0.42, 0, 0.58, 1)]
        [InlineData(0.25, 0.1, 0.25, 1)]
        public void The_curve_starts_at_zero_ends_at_one_and_never_steps_back(double x1, double y1, double x2, double y2)
        {
            var ease = new BezierEase(x1, y1, x2, y2);
            Assert.Equal(0, ease.Ease(0));
            Assert.Equal(1, ease.Ease(1));
            double last = 0;
            for (int i = 1; i <= 1000; i++)
            {
                double v = ease.Ease(i / 1000.0);
                Assert.True(v >= last - 1e-9, $"step back at {i / 1000.0}: {last} -> {v}");
                last = v;
            }
        }

        [Fact]
        public void The_standard_curve_is_at_its_reference_value_halfway()
        {
            Assert.InRange(Math.Abs(Motion.Standard.Ease(0.5) - Reference(0.2, 0, 0, 1, 0.5)), 0, 0.01);
            Assert.InRange(Math.Abs(Motion.Exit.Ease(0.5) - Reference(0.3, 0, 1, 1, 0.5)), 0, 0.01);
        }

        [Fact]
        public void The_standard_curve_agrees_with_the_reference_all_along()
        {
            for (int i = 1; i < 20; i++)
            {
                double x = i / 20.0;
                Assert.InRange(Math.Abs(Motion.Standard.Ease(x) - Reference(0.2, 0, 0, 1, x)), 0, 0.001);
            }
        }

        [Fact]
        public void Standard_rises_early_and_lands_gently_and_exit_leaves_slowly()
        {
            Assert.True(Motion.Standard.Ease(0.5) > 0.8);
            Assert.True(Motion.Exit.Ease(0.5) < 0.5);
        }

        [Fact]
        public void A_straight_line_is_the_identity()
        {
            var ease = new BezierEase(0.25, 0.25, 0.75, 0.75);
            for (int i = 0; i <= 10; i++) Assert.Equal(i / 10.0, ease.Ease(i / 10.0), 6);
        }

        [Fact]
        public void A_control_point_outside_the_time_range_is_refused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new BezierEase(1.2, 0, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new BezierEase(0.2, 0, -0.1, 1));
        }

        [Fact]
        public void The_shared_instances_are_frozen_and_usable_from_another_thread()
        {
            Assert.True(((BezierEase)Motion.Standard).IsFrozen);
            Assert.True(((BezierEase)Motion.Exit).IsFrozen);
            double standard = double.NaN, exit = double.NaN;
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { standard = Motion.Standard.Ease(0.5); exit = Motion.Exit.Ease(0.5); }
                catch (Exception e) { failure = e; }
            });
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
            Assert.Null(failure);
            Assert.Equal(Motion.Standard.Ease(0.5), standard);
            Assert.Equal(Motion.Exit.Ease(0.5), exit);
        }

        [Fact]
        public void A_clone_keeps_the_curve()
        {
            var clone = ((BezierEase)Motion.Standard).Clone();
            Assert.Equal(Motion.Standard.Ease(0.3), ((IEasingFunction)clone).Ease(0.3));
        }
    }
}
