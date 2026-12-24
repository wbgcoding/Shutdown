using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// A figure whose changed digits roll to the new value while the others stand still. The text block keeps the
    /// whole new text from the first moment on, so screen readers and the layout never see anything in between.
    /// </summary>
    internal sealed class DigitRoll
    {
        readonly TextBlock _text;
        readonly RollOver _roll;
        // Places counted from the end, so the seconds stay the seconds when the figure gets a digit more or less.
        readonly HashSet<int> _moving = new HashSet<int>();

        internal DigitRoll(TextBlock text, TextBlock ghost, TextBlock otherGhost)
        {
            _text = text;
            _roll = new RollOver(ghost, otherGhost);
        }

        internal bool IsRolling => _roll.IsRolling;

        internal TranslateTransform Shift => _roll.Shift;

        /// <summary>The places that roll, counted from the end of the text.</summary>
        internal IEnumerable<int> Moving => _moving;

        /// <summary>A second went by: the text changes in place. A roll on its way goes on with the new digits.</summary>
        internal void Tick(string next)
        {
            if (_text.Text == next) return;
            bool longer = _text.Text.Length != next.Length;
            _text.Text = next;
            if (IsRolling && longer) Mark();
        }

        /// <summary>Rolls to a new figure: a later one from below, an earlier one from above.</summary>
        internal void Roll(string next, bool later)
        {
            string before = _text.Text;
            _text.Text = next;
            // A card that has just come up is not laid out yet: there is no way to roll.
            if (!Motion.On(_text) || _text.ActualHeight <= 0)
            {
                _roll.Rest(null);
                Finish();
                return;
            }
            var changed = Changed(before, next);
            if (changed.Count == 0) return;
            // Digits still on their way keep moving along with the newly changed ones.
            _moving.UnionWith(changed);

            var ghost = (TextBlock)_roll.Next;
            ghost.Text = before;
            ghost.Foreground = _text.Foreground;
            var still = new TextEffectCollection();
            for (int i = 0; i < before.Length; i++)
                if (!_moving.Contains(before.Length - 1 - i))
                    still.Add(new TextEffect { PositionStart = i, PositionCount = 1, Foreground = Brushes.Transparent });
            ghost.TextEffects = still;
            Mark();
            _roll.Start(later ? _text.ActualHeight : -_text.ActualHeight, null, Motion.SmallTime, Finish);
        }

        /// <summary>The places that differ, counted from the end.</summary>
        internal static HashSet<int> Changed(string before, string next) => new HashSet<int>(
            Enumerable.Range(0, System.Math.Max(before.Length, next.Length)).Where(i =>
                i >= before.Length || i >= next.Length || before[before.Length - 1 - i] != next[next.Length - 1 - i]));

        void Mark()
        {
            int length = _text.Text.Length;
            var effects = new TextEffectCollection();
            foreach (int place in _moving.Where(p => p < length))
                effects.Add(new TextEffect { PositionStart = length - 1 - place, PositionCount = 1, Transform = _roll.Shift });
            _text.TextEffects = effects;
        }

        void Finish()
        {
            _moving.Clear();
            _text.ClearValue(TextBlock.TextEffectsProperty);
        }
    }
}
