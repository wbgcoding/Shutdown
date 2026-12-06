using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// The days lie on a strip, one slot per day, starting at <see cref="Base"/> and running in
    /// <see cref="Direction"/> (1: later days, -1: earlier ones). <see cref="Position"/> says how far the strip
    /// has rolled: 2.25 shows the day two slots on, a quarter of the way out, with the next day coming in.
    /// A jump of several days rolls the strip across every day in between.
    /// </summary>
    internal readonly struct DayStrip
    {
        public readonly DateTime Base;
        public readonly int Direction;
        public readonly double Position;
        /// <summary>The slot of the target day; the roll ends when Position reaches it.</summary>
        public readonly int Count;

        public DayStrip(DateTime baseDay, int direction, double position, int count)
        {
            Base = baseDay.Date;
            Direction = direction < 0 ? -1 : 1;
            Position = position;
            Count = count;
        }

        public DateTime Target => Base.AddDays(Direction * Count);

        /// <summary>The day leaving the middle, the day coming in after it, and how far the change has got (0 to 1).</summary>
        public (DateTime Front, DateTime Next, double Progress) At(double position)
        {
            int slot = (int)Math.Floor(position);
            double progress = position - slot;
            var front = Base.AddDays(Direction * slot);
            return (front, front.AddDays(Direction), progress);
        }

        /// <summary>A strip resting on one day.</summary>
        public static DayStrip Resting(DateTime day) => new DayStrip(day, 1, 0, 0);

        /// <summary>
        /// Rolls on towards a new day from where this strip stands at <paramref name="position"/>, without any jump:
        /// the same two days stay where they are, only the way and the end change. A day behind the one leaving
        /// turns the strip around.
        /// </summary>
        public DayStrip Toward(DateTime target, double position)
        {
            target = target.Date;
            var (front, next, progress) = At(position);
            int ahead = (int)(target - front).TotalDays * Direction;
            if (ahead >= 0) return new DayStrip(front, Direction, progress, ahead);
            // Turned around: the day coming in becomes the start, the one leaving is the first slot back.
            if (progress <= 0) return new DayStrip(front, -Direction, 0, -ahead);
            return new DayStrip(next, -Direction, 1 - progress, -ahead + 1);
        }
    }

    /// <summary>
    /// Shows a day in a text between two arrow buttons. A change slides the old day out to one side and the new one
    /// in from the other; a jump of several days flips through every day in between, quickly at first and slowing
    /// down to the last. No frame moves the strip over more than one day, so every day is seen, as far as
    /// <see cref="MaxTime"/> allows. A new day picked while it rolls carries on from where the strip is.
    /// </summary>
    internal sealed class DayRoll : Animatable
    {
        static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
            "Position", typeof(double), typeof(DayRoll),
            new PropertyMetadata(0.0, (d, e) => ((DayRoll)d).Render()));

        /// <summary>One day.</summary>
        internal static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(320);
        /// <summary>Each further day adds this much, up to <see cref="MaxTime"/>.</summary>
        internal static readonly TimeSpan PerDay = TimeSpan.FromMilliseconds(25);
        /// <summary>Beyond this many days' worth of time a jump no longer shows every day, it ends in this time.</summary>
        internal static readonly TimeSpan MaxTime = TimeSpan.FromMilliseconds(1500);
        /// <summary>The start of the ease is this many times faster than the average; a little over the sine's own pi/2.</summary>
        const double PeakFactor = 1.7;
        static readonly IEasingFunction Ease = Frozen.Of(new SineEase { EasingMode = EasingMode.EaseOut });

        readonly TextBlock _front, _back;
        readonly TranslateTransform _frontShift = new TranslateTransform(), _backShift = new TranslateTransform();
        readonly Func<DateTime, string> _format;
        readonly Func<double> _spacing;
        DayStrip _strip;
        bool _shown;
        string _frontText, _backText;
        // The text of each day on the strip, formatted once per roll: the strip renders every frame.
        readonly Dictionary<DateTime, string> _texts = new Dictionary<DateTime, string>();

        /// <param name="front">Holds the day in the middle; at rest it shows the current day.</param>
        /// <param name="back">Shows the day coming in or going out beside it; hidden at rest.</param>
        /// <param name="spacing">How far apart two days are on the strip: the width the text can be seen in.</param>
        public DayRoll(TextBlock front, TextBlock back, Func<DateTime, string> format, Func<double> spacing)
        {
            _front = front;
            _back = back;
            _format = format;
            _spacing = spacing;
            front.RenderTransform = _frontShift;
            back.RenderTransform = _backShift;
            back.Opacity = 0;
        }

        DayRoll() { }

        protected override Freezable CreateInstanceCore() => new DayRoll();

        double Position => (double)GetValue(PositionProperty);

        /// <summary>The strip as it stands right now.</summary>
        internal DayStrip Strip => new DayStrip(_strip.Base, _strip.Direction, Position, _strip.Count);

        /// <summary>The day the roll ends on.</summary>
        internal DateTime Day => _strip.Target;

        internal bool Rolling { get; private set; }

        /// <summary>
        /// How long a roll across this many days takes at this frame rate (as <see cref="Motion.ShownRate"/>: one
        /// above the monitor's refresh rate): long enough that the fastest frame moves over no more than one day.
        /// </summary>
        internal static TimeSpan Duration(double days, int frameRate)
        {
            if (days <= 0) return TimeSpan.Zero;
            double ms = StepTime.TotalMilliseconds + PerDay.TotalMilliseconds * (Math.Ceiling(days) - 1);
            double frame = 1000.0 / Math.Max(1, frameRate - 1);
            ms = Math.Max(ms, days * PeakFactor * frame);
            return TimeSpan.FromMilliseconds(Math.Min(MaxTime.TotalMilliseconds, ms));
        }

        /// <summary>Shows a day: rolls to it when <paramref name="animate"/>, else puts it there at once.</summary>
        public void Show(DateTime day, bool animate)
        {
            day = day.Date;
            if (!_shown || !animate || _spacing() <= 0)
            {
                Rest(day);
                return;
            }
            if (day == _strip.Target)
            {
                // Same day, maybe in another language.
                _texts.Clear();
                if (!Rolling) Render();
                return;
            }
            var next = Strip.Toward(day, Position);
            Seek(next);
            double distance = Math.Abs(next.Count - next.Position);
            var roll = Motion.Move(next.Position, next.Count, new Duration(Duration(distance, Motion.ShownRate)), Ease);
            roll.Completed += (s, e) =>
            {
                // A newer roll replaced this one.
                if (Position != _strip.Count || !Rolling) return;
                Rest(_strip.Target);
            };
            Rolling = true;
            BeginAnimation(PositionProperty, roll);
        }

        /// <summary>Puts the strip at a position without animating; for a retarget, and for tests that step through a roll.</summary>
        internal void Seek(DayStrip strip)
        {
            _strip = strip;
            _texts.Clear();
            BeginAnimation(PositionProperty, null);
            SetValue(PositionProperty, strip.Position);
            Render();
        }

        void Rest(DateTime day)
        {
            Rolling = false;
            _shown = true;
            Seek(DayStrip.Resting(day));
        }

        void Render()
        {
            if (_format == null) return;
            var (front, next, progress) = _strip.At(Position);
            double spacing = Math.Max(0, _spacing());
            int way = _strip.Direction;
            double pixel = PixelSize();
            SetText(_front, ref _frontText, TextOf(front));
            _frontShift.X = Snap(-way * progress * spacing, pixel);
            _front.Opacity = Fade(progress);
            if (progress <= 0)
            {
                _back.Opacity = 0;
                _backShift.X = 0;
                return;
            }
            SetText(_back, ref _backText, TextOf(next));
            _backShift.X = Snap(way * (1 - progress) * spacing, pixel);
            _back.Opacity = Fade(1 - progress);
        }

        /// <summary>One screen pixel in layout units at the text's current display scale.</summary>
        double PixelSize()
        {
            double scale = VisualTreeHelper.GetDpi(_front).DpiScaleX;
            return scale > 0 ? 1 / scale : 1;
        }

        /// <summary>
        /// Moves in whole screen pixels: text drawn between two pixels is smeared over both and reads blurred while it
        /// slides; on a whole pixel every frame shows the same sharp glyphs, only shifted.
        /// </summary>
        internal static double Snap(double x, double pixel) => Math.Round(x / pixel, MidpointRounding.AwayFromZero) * pixel;

        string TextOf(DateTime day)
        {
            if (!_texts.TryGetValue(day, out string text)) _texts[day] = text = _format(day);
            return text;
        }

        // Dims a little on the way out, so a day turning away reads softer than the one arriving; only a little, as
        // half-transparent text in the middle of the move looks washed out.
        internal static double Fade(double away) => 1 - 0.35 * away;

        static void SetText(TextBlock block, ref string shown, string text)
        {
            if (shown == text && block.Text == text) return;
            shown = text;
            block.Text = text;
        }
    }
}
