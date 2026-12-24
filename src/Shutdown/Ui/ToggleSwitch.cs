using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// Slides the knob of a toggle switch (style ToggleSwitch). The template only knows the two resting knob positions;
    /// this starts the move from the old one when the state changes.
    /// </summary>
    internal static class ToggleSwitch
    {
        /// <summary>Distance between the two resting knob positions: track width minus both margins and the knob.</summary>
        internal const double Travel = 20;

        /// <summary>How much longer the knob gets on its way.</summary>
        internal const double Stretch = 1.3;

        internal static readonly Duration SlideTime = new Duration(Motion.SmallTime);
        static readonly IEasingFunction Ease = Motion.Standard;

        /// <summary>Moves the knob from where it just was to its resting place; a jump when motion is off.</summary>
        internal static void Slide(ToggleButton toggle)
        {
            toggle.ApplyTemplate();
            if (!(toggle.Template?.FindName("Knob", toggle) is FrameworkElement knob)) return;
            var (stretch, shift) = Transforms(knob);
            if (!Motion.On(toggle))
            {
                Effects.Rest(shift, TranslateTransform.XProperty, 0.0);
                Effects.Rest(stretch, ScaleTransform.ScaleXProperty, 1.0);
                return;
            }
            // The resting place has just jumped to the other side; a knob still on its way starts from where it is.
            double from = shift.X + (toggle.IsChecked == true ? -Travel : Travel);
            Effects.Run(shift, TranslateTransform.XProperty, from, 0, SlideTime, Motion.Spring);

            // It stretches along the way, like something soft being pushed, and is round again when it arrives.
            double width = stretch.ScaleX;
            var squash = Motion.Paced(new DoubleAnimationUsingKeyFrames { Duration = SlideTime });
            squash.KeyFrames.Add(new DiscreteDoubleKeyFrame(width, KeyTime.FromPercent(0)));
            squash.KeyFrames.Add(new EasingDoubleKeyFrame(Stretch, KeyTime.FromPercent(0.3), Ease));
            squash.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), Ease));
            Effects.Run(stretch, ScaleTransform.ScaleXProperty, width, 1.0, squash);
        }

        // Transforms inside a template are frozen, so the ones that move are made here.
        static (ScaleTransform, TranslateTransform) Transforms(FrameworkElement knob)
        {
            if (knob.RenderTransform is TransformGroup own && !own.IsFrozen)
                return ((ScaleTransform)own.Children[0], (TranslateTransform)own.Children[1]);
            var stretch = new ScaleTransform();
            var shift = new TranslateTransform();
            knob.RenderTransformOrigin = new Point(0.5, 0.5);
            knob.RenderTransform = new TransformGroup { Children = { stretch, shift } };
            return (stretch, shift);
        }
    }
}
