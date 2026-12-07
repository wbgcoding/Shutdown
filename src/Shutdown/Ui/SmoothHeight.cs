using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Shutdown.Ui
{
    /// <summary>
    /// Lets a change of content height slide instead of jump: the area takes its new height at once, and only how
    /// far its drawn bottom lies from the laid-out one (<see cref="Offset"/>) moves back to zero. Whatever sits below
    /// follows that offset with a transform (<see cref="Shifted"/>), so no layout pass runs while it moves.
    /// <see cref="FadeIn"/> lets new content rise and fade in at the same time.
    /// </summary>
    /// <remarks>
    /// While it moves, the content is clipped at the drawn bottom (<see cref="ClipOverhang"/> past its own edges, so
    /// new content slides out from under the card border). Children keep their real visibility at all times, so
    /// code and UI automation never see an in-between state.
    /// </remarks>
    public sealed class SmoothHeight : Decorator
    {
        static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
            "Offset", typeof(double), typeof(SmoothHeight),
            new PropertyMetadata(0.0, (d, e) => ((SmoothHeight)d).OnOffset()));

        // Speeds up gently and slows down softly at the end; long enough to follow, short enough not to wait for.
        internal static readonly Duration ResizeTime = new Duration(TimeSpan.FromMilliseconds(460));
        static readonly Duration FadeTime = new Duration(TimeSpan.FromMilliseconds(420));
        static readonly IEasingFunction Ease = Frozen.Of(new SineEase { EasingMode = EasingMode.EaseInOut });
        const double RiseDistance = 8;

        /// <summary>
        /// A move starts: the laid-out height before, the height drawn right now and the new height. The window
        /// can make room for the taller of the two at once instead of resizing every frame.
        /// </summary>
        public event Action<double, double, double> Moving;

        /// <summary>The drawn bottom moved: how far below the laid-out bottom it is now (negative: above it).</summary>
        public event Action<double> Shifted;

        /// <summary>The last move has ended.</summary>
        public event EventHandler Settled;

        double _height = double.NaN;
        int _move;
        readonly RectangleGeometry _clip = new RectangleGeometry();
        readonly TranslateTransform _rise = new TranslateTransform();

        /// <summary>
        /// How far past its own edges the content may draw while the height moves: the padding of the card around it,
        /// so the cut is the card border, not a line a few pixels inside it.
        /// </summary>
        public Thickness ClipOverhang { get; set; }

        /// <summary>How far the drawn bottom lies below the laid-out one right now (negative: above it).</summary>
        public double Offset => (double)GetValue(OffsetProperty);

        internal bool IsMoving { get; private set; }

        /// <summary>The content rises a few units and fades in, for a switch to different content.</summary>
        public void FadeIn()
        {
            if (Child == null || !Motion.On(this)) return;
            Child.RenderTransform = _rise;
            Child.BeginAnimation(OpacityProperty, Motion.Move(0, 1, FadeTime, Ease));
            _rise.BeginAnimation(TranslateTransform.YProperty, Motion.Move(RiseDistance, 0, FadeTime, Ease));
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (Child == null) return new Size();
            Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
            var desired = Child.DesiredSize;

            if (desired.Height != _height)
            {
                double previous = _height;
                double drawn = previous + Offset;
                _height = desired.Height;
                if (!double.IsNaN(previous) && Motion.On(this) && drawn != desired.Height)
                    Begin(previous, drawn, desired.Height);
                else if (Stop())
                    // A move that ends here is announced after the layout pass: the window fits its content again then.
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => Settled?.Invoke(this, EventArgs.Empty)));
            }
            return new Size(desired.Width, Math.Min(desired.Height, constraint.Height));
        }

        void Begin(double previous, double drawn, double height)
        {
            int move = ++_move;
            var slide = Motion.Move(drawn - height, 0, ResizeTime, Ease);
            slide.Completed += (s, e) =>
            {
                if (move != _move) return;
                Stop();
                Settled?.Invoke(this, EventArgs.Empty);
            };
            // Clipped only while moving: at rest, focus rings and chip outlines may reach past the edge.
            IsMoving = true;
            InvalidateArrange();
            Moving?.Invoke(previous, drawn, height);
            // The start value right away, so nothing below is drawn at its new place before the first frame.
            BeginAnimation(OffsetProperty, null);
            SetValue(OffsetProperty, drawn - height);
            BeginAnimation(OffsetProperty, slide);
        }

        /// <summary>Ends a move right now; true when one was running.</summary>
        bool Stop()
        {
            _move++;
            bool was = IsMoving;
            if (was) InvalidateArrange();
            IsMoving = false;
            // The change callbacks tell the followers.
            BeginAnimation(OffsetProperty, null);
            SetValue(OffsetProperty, 0.0);
            return was;
        }

        void OnOffset()
        {
            if (IsMoving) UpdateClip(RenderSize.Width);
            Shifted?.Invoke(Offset);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            Child?.Arrange(new Rect(0, 0, arrangeSize.Width, Math.Max(arrangeSize.Height, Child.DesiredSize.Height)));
            if (IsMoving) UpdateClip(arrangeSize.Width);
            return arrangeSize;
        }

        // The clip is handed over as the layout clip, which becomes the visual's own clip: moving its rectangle only
        // redraws. Set as the Clip property, every change of the rectangle would arrange the area again.
        protected override Geometry GetLayoutClip(Size layoutSlotSize) =>
            IsMoving ? _clip : base.GetLayoutClip(layoutSlotSize);

        void UpdateClip(double width) =>
            _clip.Rect = ClipRect(new Size(width, Math.Max(0, (double.IsNaN(_height) ? 0 : _height) + Offset)));

        internal Rect ClipRect(Size size) => new Rect(-ClipOverhang.Left, -ClipOverhang.Top,
            size.Width + ClipOverhang.Left + ClipOverhang.Right, size.Height + ClipOverhang.Top + ClipOverhang.Bottom);
    }
}
