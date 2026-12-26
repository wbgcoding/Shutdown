using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// Holds a window's content at the height it asks for, whatever height the window has right now, and paints the
    /// window's colour below it: <see cref="WindowEdge"/> decides how much of that is seen.
    /// </summary>
    internal sealed class Stage : Decorator
    {
        public static readonly DependencyProperty BackgroundProperty = Panel.BackgroundProperty.AddOwner(typeof(Stage),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush Background
        {
            get => (Brush)GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (Child == null) return default;
            Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
            // Asking for more than there is would get the content clipped.
            return new Size(Child.DesiredSize.Width, Math.Min(Child.DesiredSize.Height, constraint.Height));
        }

        protected override Size ArrangeOverride(Size size)
        {
            Child?.Arrange(new Rect(0, 0, size.Width, Child.DesiredSize.Height));
            return size;
        }

        protected override void OnRender(DrawingContext context) =>
            context.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, 4 * WindowEdge.SurfaceHeight));
    }
}
