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
        /// <param name="incoming">Fades in on the way; null when the new text only moves.</param>
        internal void Start(double distance, UIElement incoming, Duration time, System.Action done)
        {
            var ghost = Next;
            _turn = 1 - _turn;
            var ghostShift = Effects.Transform<TranslateTransform>(ghost);
            double opacity = incoming?.Opacity ?? 1;
            IsRolling = true;
            Effects.Run(ghostShift, TranslateTransform.YProperty, Shift.Y, -distance, time, Motion.Standard);
            Effects.Run(ghost, UIElement.OpacityProperty, opacity, 0, time, Motion.Standard);
            if (incoming != null) Effects.Run(incoming, UIElement.OpacityProperty, 0, 1, time, Motion.Standard);
            Effects.Run(Shift, TranslateTransform.YProperty, distance, 0, time, Motion.Standard, () =>
            {
                IsRolling = false;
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
