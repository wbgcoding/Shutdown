using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// Grows and shrinks smoothly when its content changes height, so a row that appears or goes away slides
    /// everything below it (and the window with it) instead of jumping. <see cref="FadeIn"/> lets new content
    /// rise and fade in while the height moves.
    /// </summary>
    /// <remarks>
    /// The content is measured and arranged at its full height at once; only the height this decorator reports to
    /// its parent is animated, with the content clipped at the bottom while it moves. Children keep their real visibility at all
    /// times, so code and UI automation never see an in-between state.
    /// </remarks>
    public sealed class SmoothHeight : Decorator
    {
        static readonly DependencyProperty ShownHeightProperty = DependencyProperty.Register(
            "ShownHeight", typeof(double), typeof(SmoothHeight),
            new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

        static readonly Duration ResizeTime = new Duration(TimeSpan.FromMilliseconds(260));
        static readonly Duration FadeTime = new Duration(TimeSpan.FromMilliseconds(220));
        static readonly IEasingFunction Ease = Frozen.Of(new CubicEase { EasingMode = EasingMode.EaseOut });
        const double RiseDistance = 6;

        /// <summary>Off in tests that need the final layout at once.</summary>
        internal static bool Animations = true;

        double _target = double.NaN;
        readonly TranslateTransform _rise = new TranslateTransform();

        bool Animate => Animations && SystemParameters.ClientAreaAnimation && IsLoaded && IsVisible;

        double ShownHeight => (double)GetValue(ShownHeightProperty);

        /// <summary>The content rises a few units and fades in, for a switch to different content.</summary>
        public void FadeIn()
        {
            if (Child == null || !Animate) return;
            Child.RenderTransform = _rise;
            Child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, FadeTime) { EasingFunction = Ease });
            _rise.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(RiseDistance, 0, FadeTime) { EasingFunction = Ease });
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (Child == null) return new Size();
            Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
            var desired = Child.DesiredSize;

            if (desired.Height != _target)
            {
                double from = double.IsNaN(ShownHeight) ? (double.IsNaN(_target) ? desired.Height : _target) : ShownHeight;
                _target = desired.Height;
                if (Animate && !double.IsNaN(from) && from != desired.Height)
                {
                    var grow = new DoubleAnimation(from, desired.Height, ResizeTime) { EasingFunction = Ease };
                    // Back to following the content once the move ends, so later changes start from a clean state.
                    grow.Completed += (s, e) =>
                    {
                        if (ShownHeight != _target) return;
                        BeginAnimation(ShownHeightProperty, null);
                        ClipToBounds = false;
                    };
                    // Clipped only while moving: at rest, focus rings and chip outlines may reach past the edge.
                    ClipToBounds = true;
                    BeginAnimation(ShownHeightProperty, grow);
                }
                else
                {
                    BeginAnimation(ShownHeightProperty, null);
                    ClipToBounds = false;
                }
            }

            double height = double.IsNaN(ShownHeight) ? desired.Height : ShownHeight;
            return new Size(desired.Width, Math.Min(height, constraint.Height));
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            Child?.Arrange(new Rect(0, 0, arrangeSize.Width, Math.Max(arrangeSize.Height, Child.DesiredSize.Height)));
            return arrangeSize;
        }
    }
}
