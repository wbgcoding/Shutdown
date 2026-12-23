using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// The way of a selection marker from one item to the next: the edge in front hurries ahead and the one behind
    /// follows, so the pill stretches along its way and draws together again as it arrives. Each edge only ever moves
    /// towards its goal, also when a new choice catches the pill on its way.
    /// </summary>
    internal sealed class PillGlide : RectAnimationBase
    {
        /// <summary>The share of the time after which the front edge has arrived.</summary>
        internal const double FrontArrives = 0.65;
        /// <summary>The share of the time the back edge waits before it sets off.</summary>
        internal const double BackWaits = 0.1;

        static readonly DependencyProperty FromProperty = DependencyProperty.Register("From", typeof(Rect), typeof(PillGlide));
        static readonly DependencyProperty ToProperty = DependencyProperty.Register("To", typeof(Rect), typeof(PillGlide));

        PillGlide() { }

        public PillGlide(Rect from, Rect to, Duration time)
        {
            SetValue(FromProperty, from);
            SetValue(ToProperty, to);
            Duration = time;
        }

        protected override Freezable CreateInstanceCore() => new PillGlide();

        protected override Rect GetCurrentValueCore(Rect defaultOriginValue, Rect defaultDestinationValue, AnimationClock clock) =>
            At((Rect)GetValue(FromProperty), (Rect)GetValue(ToProperty), clock.CurrentProgress ?? 0);

        /// <summary>The pill after this share of the time (0 to 1).</summary>
        internal static Rect At(Rect from, Rect to, double progress)
        {
            if (progress <= 0) return from;
            if (progress >= 1) return to;
            double front = Motion.Standard.Ease(Math.Min(1, progress / FrontArrives));
            double back = Motion.Standard.Ease(Math.Max(0, (progress - BackWaits) / (1 - BackWaits)));
            double even = Motion.Standard.Ease(progress);

            double dx = to.X + to.Width / 2 - (from.X + from.Width / 2), dy = to.Y + to.Height / 2 - (from.Y + from.Height / 2);
            // Only the longer way stretches; both at once would blow the pill up on a diagonal.
            bool across = Math.Abs(dx) >= Math.Abs(dy);
            var (left, right) = Edges(from.Left, from.Right, to.Left, to.Right, across ? dx : 0);
            var (top, bottom) = Edges(from.Top, from.Bottom, to.Top, to.Bottom, across ? 0 : dy);
            return new Rect(new Point(left, top), new Point(right, bottom));

            (double, double) Edges(double low, double high, double lowTo, double highTo, double way)
            {
                double lowShare = way == 0 ? even : way > 0 ? back : front;
                double highShare = way == 0 ? even : way > 0 ? front : back;
                return (low + (lowTo - low) * lowShare, high + (highTo - high) * highShare);
            }
        }
    }
}
