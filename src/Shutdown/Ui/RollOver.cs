using System.Windows;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// One text rolls over into the next like a counter wheel: the old one, drawn by a ghost, leaves on one side while
    /// the new one follows from the other. A change on the way carries on from there: what was coming in turns into
    /// the next ghost, and the one before fades on, so two ghosts take turns.
    /// </summary>
    internal sealed class RollOver
    {
        readonly UIElement[] _ghosts;
        int _turn;

        internal RollOver(UIElement first, UIElement second) => _ghosts = new[] { first, second };

        /// <summary>Where the text that comes in is right now.</summary>
        internal TranslateTransform Shift { get; } = new TranslateTransform();

        internal bool IsRolling { get; private set; }

        /// <summary>The ghost the next roll uses: give it the old text before <see cref="Start"/>.</summary>
        internal UIElement Next => _ghosts[_turn];

        /// <summary>
        /// Rolls by <paramref name="distance"/>: positive brings the new text in from below, negative from above.
        /// </summary>
        internal void Start(double distance, Duration time, System.Action done)
        {
            var ghost = Next;
            _turn = 1 - _turn;
            var ghostShift = Effects.Transform<TranslateTransform>(ghost);
            IsRolling = true;
            Effects.Run(ghostShift, TranslateTransform.YProperty, Shift.Y, -distance, time, Motion.Standard);
            Effects.Run(ghost, UIElement.OpacityProperty, 1, 0, time, Motion.Standard);
            Effects.Run(Shift, TranslateTransform.YProperty, distance, 0, time, Motion.Standard, () =>
            {
                IsRolling = false;
                done?.Invoke();
            });
        }

        /// <summary>
        /// Turns on like a drum by <paramref name="face"/>, the height it shows: the new text follows the old one at
        /// that distance and nothing fades, so never more than one of them is in full view and the old one is gone
        /// only behind the edge. A turn on the way keeps the distances, however quickly the next one follows.
        /// </summary>
        internal void Turn(double face, UIElement incoming, Duration time, System.Action done)
        {
            var ghost = Next;
            _turn = 1 - _turn;
            var before = Next;
            double at = Shift.Y, way = at + face;
            void Move(UIElement text, double from)
            {
                Effects.Rest(text, UIElement.OpacityProperty, 1.0);
                Effects.Run(Effects.Transform<TranslateTransform>(text), TranslateTransform.YProperty, from, from - way, time, Motion.Fold);
            }
            // The one before is still on its way out.
            if (IsRolling && before.Opacity > 0) Move(before, Effects.Transform<TranslateTransform>(before).Y);
            Move(ghost, at);
            IsRolling = true;
            Effects.Rest(incoming, UIElement.OpacityProperty, 1.0);
            Effects.Run(Shift, TranslateTransform.YProperty, way, 0, time, Motion.Fold, () =>
            {
                Rest(incoming);
                done?.Invoke();
            });
        }

        /// <summary>Puts everything at its end state at once.</summary>
        internal void Rest(UIElement incoming)
        {
            IsRolling = false;
            foreach (var ghost in _ghosts) Effects.Rest(ghost, UIElement.OpacityProperty, 0.0);
            if (incoming != null) Effects.Rest(incoming, UIElement.OpacityProperty, 1.0);
            Effects.Rest(Shift, TranslateTransform.YProperty, 0.0);
        }
    }
}
