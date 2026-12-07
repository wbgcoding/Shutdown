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

        static readonly Duration SlideTime = new Duration(TimeSpan.FromMilliseconds(160));
        static readonly IEasingFunction Ease = Frozen.Of(new CubicEase { EasingMode = EasingMode.EaseOut });

        /// <summary>Moves the knob from where it just was to its resting place; a jump when motion is off.</summary>
        internal static void Slide(ToggleButton toggle)
        {
            toggle.ApplyTemplate();
            if (!(toggle.Template?.FindName("Knob", toggle) is FrameworkElement knob)) return;
            // Freezables inside a template are frozen, so the animated transform is made here.
            if (!(knob.RenderTransform is TranslateTransform shift) || shift.IsFrozen)
                knob.RenderTransform = shift = new TranslateTransform();
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = 0;
            if (!Motion.On(toggle)) return;
            double from = toggle.IsChecked == true ? -Travel : Travel;
            shift.BeginAnimation(TranslateTransform.XProperty, Motion.Move(from, 0, SlideTime, Ease));
        }
    }
}
