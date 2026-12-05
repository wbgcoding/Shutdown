using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// A rounded card with a 1-unit outline, like a Border, whose bottom edge can be drawn above or below its
    /// laid-out bottom (<see cref="Extend"/>). When the content changes height the card takes its new size at once
    /// and the edge slides there with nothing but a redraw: no layout pass runs while it moves.
    /// </summary>
    public sealed class Card : Decorator
    {
        public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
            nameof(Background), typeof(Brush), typeof(Card),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
            nameof(BorderBrush), typeof(Brush), typeof(Card),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((Card)d)._pen = null));

        public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(
            nameof(Padding), typeof(Thickness), typeof(Card),
            new FrameworkPropertyMetadata(new Thickness(), FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty ExtendProperty = DependencyProperty.Register(
            nameof(Extend), typeof(double), typeof(Card),
            new PropertyMetadata(0.0, (d, e) => ((Card)d).UpdateShape()));

        const double Outline = 1;

        Pen _pen;
        // Drawn once per layout; a moving edge only changes this shape, which redraws without a layout pass.
        readonly RectangleGeometry _shape = new RectangleGeometry();

        public Brush Background { get => (Brush)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
        public Brush BorderBrush { get => (Brush)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
        public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
        public double CornerRadius { get; set; } = 8;

        /// <summary>How far the drawn bottom edge lies below the laid-out one (negative: above it).</summary>
        public double Extend { get => (double)GetValue(ExtendProperty); set => SetValue(ExtendProperty, value); }

        Thickness Inset => new Thickness(Padding.Left + Outline, Padding.Top + Outline, Padding.Right + Outline, Padding.Bottom + Outline);

        protected override Size MeasureOverride(Size constraint)
        {
            var inset = Inset;
            double w = inset.Left + inset.Right, h = inset.Top + inset.Bottom;
            if (Child == null) return new Size(w, h);
            Child.Measure(new Size(Math.Max(0, constraint.Width - w), Math.Max(0, constraint.Height - h)));
            return new Size(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            var inset = Inset;
            Child?.Arrange(new Rect(inset.Left, inset.Top,
                Math.Max(0, arrangeSize.Width - inset.Left - inset.Right),
                Math.Max(0, arrangeSize.Height - inset.Top - inset.Bottom)));
            return arrangeSize;
        }

        /// <summary>The outer bounds of the card as drawn right now.</summary>
        internal Rect DrawnBounds => new Rect(0, 0, RenderSize.Width, Math.Max(2 * CornerRadius, RenderSize.Height + Extend));

        // The outline runs through the middle of the outer pixel row, so the fill and line meet the bounds exactly.
        void UpdateShape()
        {
            var bounds = DrawnBounds;
            _shape.Rect = new Rect(bounds.X + Outline / 2, bounds.Y + Outline / 2,
                Math.Max(0, bounds.Width - Outline), Math.Max(0, bounds.Height - Outline));
            _shape.RadiusX = _shape.RadiusY = Math.Max(0, CornerRadius - Outline / 2);
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (RenderSize.Width <= 0) return;
            if (BorderBrush != null && _pen == null) _pen = Frozen.Of(new Pen(BorderBrush, Outline));
            UpdateShape();
            // Snap the outline to device pixels like a Border, so it stays a sharp line at rest.
            var guidelines = new GuidelineSet(new[] { 0, RenderSize.Width }, new[] { 0, RenderSize.Height });
            guidelines.Freeze();
            dc.PushGuidelineSet(guidelines);
            // One shape for fill and outline: separate ones leave a faint seam in the rounded corners.
            dc.DrawGeometry(Background, _pen, _shape);
            dc.Pop();
        }
    }
}
