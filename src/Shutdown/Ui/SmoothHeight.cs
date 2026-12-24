using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shutdown.Core;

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
        // Where the clock has the slide; Offset is what is drawn of it.
        static readonly DependencyProperty SlideProperty = DependencyProperty.Register(
            "Slide", typeof(double), typeof(SmoothHeight),
            new PropertyMetadata(0.0, (d, e) => ((SmoothHeight)d).OnSlide()));

        internal static readonly Duration ResizeTime = new Duration(Motion.AreaTime);
        internal static readonly Duration FadeTime = new Duration(Motion.ContentTime);
        internal static readonly Duration FoldTime = new Duration(Motion.FoldTime);

        /// <summary>
        /// A move starts: the laid-out height before, the height drawn right now and the new height. The window
        /// can make room for the taller of the two at once.
        /// </summary>
        public event Action<double, double, double> Moving;

        /// <summary>The drawn bottom moved: how far below the laid-out bottom it is now (negative: above it).</summary>
        public event Action<double> Shifted;

        /// <summary>The last move has ended.</summary>
        public event EventHandler Settled;

        double _height = double.NaN;
        int _move;
        readonly RectangleGeometry _clip = new RectangleGeometry();
        // One for each part that can leave at the same moment.
        readonly Ghost[] _ghosts = { new Ghost(), new Ghost() };

        public SmoothHeight()
        {
            foreach (var ghost in _ghosts) AddVisualChild(ghost);
        }

        /// <summary>
        /// How far past its own edges the content may draw while the height moves: the padding of the card around it,
        /// so the cut is the card border, not a line a few pixels inside it.
        /// </summary>
        public Thickness ClipOverhang { get; set; }

        /// <summary>How far the drawn bottom lies below the laid-out one right now (negative: above it).</summary>
        public double Offset { get; private set; }

        /// <summary>
        /// Asked at every step of a move: true when the owner takes the step itself with <see cref="Follow"/>, together
        /// with something that must move in the same frame.
        /// </summary>
        public Func<bool> HeldBack { get; set; }

        /// <summary>The laid-out height the area has or is moving to.</summary>
        public double Target => double.IsNaN(_height) ? 0 : _height;

        /// <summary>The room the area needs from now on: the taller of what is drawn right now and where it is going.</summary>
        public double Room => Target + Math.Max(0, Offset);

        internal bool IsMoving { get; private set; }

        /// <summary>The content rises a few units and fades in, for a switch to different content.</summary>
        public void FadeIn()
        {
            if (Child != null && Motion.On(this)) Effects.Arrive(Child, Motion.Rise, FadeTime);
        }

        /// <summary>
        /// Call it right before a part of the content is collapsed: a picture of the part fades out in its place while
        /// the area closes up. The part itself is gone at once.
        /// </summary>
        public void FadeOut(FrameworkElement part)
        {
            if (!Motion.On(this) || !part.IsVisible || part.ActualWidth <= 0 || part.ActualHeight <= 0) return;
            var ghost = _ghosts.FirstOrDefault(g => !g.IsShown) ?? _ghosts[0];
            try
            {
                ghost.Show(part, this);
            }
            catch (Exception ex)
            {
                // Without memory for the picture the part just disappears; whatever removed it goes on.
                Log.Write("fade out not drawn", ex);
                return;
            }
            Effects.Run(ghost, OpacityProperty, 1, 0, Motion.LeaveTime, Motion.Exit, ghost.Clear);
        }

        /// <summary>For tests: how many parts that have left are still fading.</summary>
        internal int FadingOut => _ghosts.Count(g => g.IsShown);
        internal bool IsFadingOut => FadingOut > 0;

        /// <summary>The picture of a part that has left. It is no control: nothing to click and nothing to read out.</summary>
        sealed class Ghost : FrameworkElement
        {
            ImageSource _picture;
            Rect _place;

            public Ghost() { IsHitTestVisible = false; }

            public bool IsShown => _picture != null;

            public void Show(FrameworkElement part, UIElement area)
            {
                var dpi = VisualTreeHelper.GetDpi(part);
                // A part that is still rising into its place is painted with its rise, so the picture starts at the
                // place itself and is that much taller.
                double rise = part.RenderTransform.Value.OffsetY;
                var place = part.TranslatePoint(new Point(), area);
                place.Y -= rise;
                var size = new Size(part.RenderSize.Width, part.RenderSize.Height + Math.Max(0, rise));
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(part)
                    {
                        ViewboxUnits = BrushMappingMode.Absolute,
                        Viewbox = new Rect(size)
                    }, null, new Rect(size));
                var picture = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi.DpiScaleX),
                    (int)Math.Ceiling(size.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                picture.Render(visual);
                picture.Freeze();
                _picture = picture;
                _place = new Rect(place, new Size(picture.Width, picture.Height));
                InvalidateVisual();
            }

            public void Clear()
            {
                _picture = null;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (_picture != null) dc.DrawImage(_picture, _place);
            }
        }

        // The pictures lie under the content, so something new in the same place covers it.
        protected override int VisualChildrenCount => base.VisualChildrenCount + _ghosts.Length;

        protected override Visual GetVisualChild(int index) => 
            index < _ghosts.Length ? _ghosts[index] : base.GetVisualChild(index - _ghosts.Length);

        protected override Size MeasureOverride(Size constraint)
        {
            foreach (var ghost in _ghosts) ghost.Measure(constraint);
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
            bool closes = drawn > height;
            var slide = Motion.Move(drawn - height, 0, closes ? FoldTime : ResizeTime, closes ? Motion.Fold : Motion.Standard);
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
            BeginAnimation(SlideProperty, null);
            SetValue(SlideProperty, drawn - height);
            Follow();
            BeginAnimation(SlideProperty, slide);
        }

        /// <summary>Ends a move right now; true when one was running.</summary>
        bool Stop()
        {
            _move++;
            bool was = IsMoving;
            if (was) InvalidateArrange();
            IsMoving = false;
            // The change callbacks tell the followers.
            BeginAnimation(SlideProperty, null);
            SetValue(SlideProperty, 0.0);
            Follow();
            return was;
        }

        void OnSlide()
        {
            if (HeldBack?.Invoke() != true) Follow();
        }

        /// <summary>
        /// Draws the slide where its clock is now. <paramref name="scale"/>: device pixels per unit, to stop on whole
        /// pixels like the edge of a window; 0 for any place.
        /// </summary>
        public void Follow(double scale = 0)
        {
            double slide = (double)GetValue(SlideProperty);
            if (scale > 0) slide = Math.Round(slide * scale) / scale;
            if (slide == Offset) return;
            Offset = slide;
            if (IsMoving) UpdateClip(RenderSize.Width);
            Shifted?.Invoke(Offset);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            foreach (var ghost in _ghosts) ghost.Arrange(new Rect(arrangeSize));
            Child?.Arrange(new Rect(0, 0, arrangeSize.Width, Math.Max(arrangeSize.Height, Child.DesiredSize.Height)));
            if (IsMoving) UpdateClip(arrangeSize.Width);
            return arrangeSize;
        }

        // The clip is handed over as the layout clip, which becomes the visual's own clip: moving its rectangle only
        // redraws. Set as the Clip property, every change of the rectangle would arrange the area again.
        protected override Geometry GetLayoutClip(Size layoutSlotSize) =>
            IsMoving ? _clip : base.GetLayoutClip(layoutSlotSize);

        void UpdateClip(double width) =>
            _clip.Rect = ClipRect(new Size(width, Math.Max(0, Target + Offset)));

        internal Rect ClipRect(Size size) => new Rect(-ClipOverhang.Left, -ClipOverhang.Top,
            size.Width + ClipOverhang.Left + ClipOverhang.Right, size.Height + ClipOverhang.Top + ClipOverhang.Bottom);
    }
}
