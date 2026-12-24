using System;
using System.Windows;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// A dialog that grows out of the control that opened it and goes back into it. The card has its final size and
    /// layout from the first moment on; it is only moved and cut to a shape that starts as the control's. One single
    /// value drives everything, so a turn halfway goes on from there.
    /// </summary>
    internal sealed class GrowOut
    {
        /// <summary>0: the shape of the control; 1: the dialog at rest. Lives on the dialog's root.</summary>
        internal static readonly DependencyProperty ProgressProperty = DependencyProperty.RegisterAttached(
            "Progress", typeof(double), typeof(GrowOut), new PropertyMetadata(1.0, OnProgressChanged));

        static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
            "Owner", typeof(GrowOut), typeof(GrowOut));

        // Room for the card's shadow, which lies outside of it.
        const double Shadow = 20;
        const double ControlCorner = 4, CardCorner = 8;
        // The card shows itself on the first bit of the way, its content on the last.
        const double CardShown = 0.12, ContentFrom = 0.8;

        readonly FrameworkElement _root, _card;
        readonly UIElement _content, _dim;
        readonly double _dimmed;
        readonly RectangleGeometry _shape = new RectangleGeometry();
        Rect _from;

        internal GrowOut(FrameworkElement root, FrameworkElement card, UIElement content, UIElement dim)
        {
            _root = root;
            _card = card;
            _content = content;
            _dim = dim;
            _dimmed = dim.Opacity;
            root.SetValue(OwnerProperty, this);
        }

        internal double Progress => (double)_root.GetValue(ProgressProperty);

        /// <summary>Grows out of the control. The dialog has to be laid out already.</summary>
        internal void Open(UIElement control)
        {
            if (!Motion.On(_root))
            {
                Rest();
                return;
            }
            bool fresh = !_root.HasAnimatedProperties;
            if (fresh) Locate(control);
            Effects.Run(_root, ProgressProperty, fresh ? 0 : Progress, 1, Motion.GrowTime, Motion.Standard);
        }

        /// <summary>Goes back into the control, wherever it is on its way.</summary>
        internal void Close(UIElement control, Action done)
        {
            if (!_root.HasAnimatedProperties) Locate(control);
            Effects.Run(_root, ProgressProperty, Progress, 0, Motion.ShrinkTime, Motion.Exit, done);
        }

        /// <summary>The dialog at rest: nothing moved, cut or see-through, so the text is drawn sharp.</summary>
        internal void Rest() => Effects.Rest(_root, ProgressProperty, 1.0);

        // Only while the card is at rest: its own shift would count otherwise.
        void Locate(UIElement control) =>
            _from = control.TransformToVisual(_card).TransformBounds(new Rect(control.RenderSize));

        static void OnProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            (d.GetValue(OwnerProperty) as GrowOut)?.Show((double)e.NewValue);

        void Show(double progress)
        {
            var shift = Effects.Transform<TranslateTransform>(_card);
            if (progress >= 1)
            {
                shift.X = shift.Y = 0;
                _card.Clip = null;
                _card.Opacity = _content.Opacity = 1;
                _dim.Opacity = _dimmed;
                return;
            }
            double left = 1 - progress, width = _card.ActualWidth, height = _card.ActualHeight;
            shift.X = (_from.X + _from.Width / 2 - width / 2) * left;
            shift.Y = (_from.Y + _from.Height / 2 - height / 2) * left;
            var shape = new Rect(0, 0, width, height);
            shape.Inflate(Math.Max(-width / 2, (_from.Width - width) / 2 * left + Shadow * progress),
                Math.Max(-height / 2, (_from.Height - height) / 2 * left + Shadow * progress));
            _shape.Rect = shape;
            _shape.RadiusX = _shape.RadiusY = ControlCorner + (CardCorner - ControlCorner) * progress;
            _card.Clip = _shape;
            _card.Opacity = Share(progress, 0, CardShown);
            _content.Opacity = Share(progress, ContentFrom, 1);
            _dim.Opacity = _dimmed * progress;
        }

        static double Share(double value, double from, double to) => Math.Max(0, Math.Min(1, (value - from) / (to - from)));
    }
}
