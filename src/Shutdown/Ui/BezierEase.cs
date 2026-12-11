using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// A CSS-style cubic Bezier easing: the curve runs from (0,0) to (1,1) with the two control points (x1,y1) and
    /// (x2,y2), and the eased value is the curve's y at the given time x. WPF's built-in eases cannot start softly
    /// and still land long and gentle; this one can. The control points are fixed at construction, so a frozen
    /// instance can be shared by every thread.
    /// </summary>
    internal sealed class BezierEase : EasingFunctionBase
    {
        const double Precision = 1e-7;

        readonly double _x1, _y1, _x2, _y2;

        internal BezierEase(double x1, double y1, double x2, double y2)
        {
            if (!(x1 >= 0 && x1 <= 1 && x2 >= 0 && x2 <= 1))
                throw new ArgumentOutOfRangeException(nameof(x1), "The x of a control point must lie between 0 and 1.");
            _x1 = x1; _y1 = y1; _x2 = x2; _y2 = y2;
            // The curve is the whole easing: the mode must pass it through (EaseOut, the default, would mirror it).
            EasingMode = EasingMode.EaseIn;
        }

        protected override Freezable CreateInstanceCore() => new BezierEase(_x1, _y1, _x2, _y2);

        protected override double EaseInCore(double normalizedTime)
        {
            if (normalizedTime <= 0) return 0;
            if (normalizedTime >= 1) return 1;
            if (_x1 == _y1 && _x2 == _y2) return normalizedTime;
            return Sample(_y1, _y2, SolveT(normalizedTime));
        }

        // One coordinate of the curve at parameter t, for the control values p1 and p2.
        static double Sample(double p1, double p2, double t) =>
            ((1 - 3 * p2 + 3 * p1) * t + (3 * p2 - 6 * p1)) * t * t + 3 * p1 * t;

        static double Slope(double p1, double p2, double t) =>
            3 * (1 - 3 * p2 + 3 * p1) * t * t + 2 * (3 * p2 - 6 * p1) * t + 3 * p1;

        // The parameter t where the curve's x equals the given time: Newton's steps, bisection when the slope is too
        // flat for them or a step leaves the curve.
        double SolveT(double x)
        {
            double t = x;
            for (int i = 0; i < 8; i++)
            {
                double error = Sample(_x1, _x2, t) - x;
                if (Math.Abs(error) < Precision) return t;
                double slope = Slope(_x1, _x2, t);
                if (Math.Abs(slope) < 1e-6) break;
                double next = t - error / slope;
                if (next < 0 || next > 1) break;
                t = next;
            }

            double low = 0, high = 1;
            t = x;
            for (int i = 0; i < 60; i++)
            {
                double at = Sample(_x1, _x2, t);
                if (Math.Abs(at - x) < Precision) break;
                if (at < x) low = t; else high = t;
                t = (low + high) / 2;
            }
            return t;
        }
    }
}
