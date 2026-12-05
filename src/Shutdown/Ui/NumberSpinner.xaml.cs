using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shutdown.Core;

namespace Shutdown.Ui
{
    /// <summary>Large number field with up/down arrows, mouse wheel and arrow keys.</summary>
    public partial class NumberSpinner : UserControl
    {
        int _value;
        bool _rendering;
        public int Minimum { get; set; }
        public int Maximum { get; set; } = 99;
        public int? TypedMaximum { get; set; }
        public bool CarryInsteadOfWrap { get; set; }
        /// <summary>Stepping past an end continues at the other end (clock fields); typed values are clamped.</summary>
        public bool Wrap { get; set; }
        public int Digits { get; set; } = 2;
        public int WheelStep { get; set; } = 1;
        public int MaxLength { get => Box.MaxLength; set => Box.MaxLength = value; }

        public event EventHandler ValueChanged;
        public event EventHandler PendingValueChanged;
        public event EventHandler<int> Carry;
        internal Func<int, bool> TryCommitCarry { get; set; }

        public NumberSpinner()
        {
            InitializeComponent();
            foreach (var arrow in new ButtonBase[] { UpButton, DownButton })
            {
                arrow.PreviewMouseLeftButtonDown += OnArrowDown;
                arrow.PreviewMouseLeftButtonUp += (s, e) => StopRepeat();
                arrow.LostMouseCapture += (s, e) => StopRepeat();
            }
            Render();
        }

        /// <summary>The shown number; a change from code rolls in from above or below, by which way it went.</summary>
        public int Value
        {
            get => _value;
            set => SetClamped(value, Maximum, value.CompareTo(_value));
        }

        /// <summary>Sets the value and rolls it in from the given side (1: from below, as when counting up; -1: from above).</summary>
        public void RollTo(int value, int direction) => SetClamped(value, Maximum, direction);

        public int PendingValue => int.TryParse(Box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? Clamp(value, TypedMaximum ?? Maximum)
            : _value;

        void SetClamped(int value, int maximum, int roll = 0)
        {
            int v = Clamp(value, maximum);
            bool changed = v != _value;
            string before = Box.Text;
            _value = v;
            Render();
            if (changed && roll != 0) Roll(before, Math.Sign(roll));
            if (changed) ValueChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Sets AutomationIds of the field (key) and arrows (keyUp, keyDown).</summary>
        public string AutomationKey
        {
            set
            {
                // The container would otherwise inherit x:Name as a duplicate id.
                AutomationProperties.SetAutomationId(this, value + "Spinner");
                AutomationProperties.SetAutomationId(Box, value);
                AutomationProperties.SetAutomationId(UpButton, value + "Up");
                AutomationProperties.SetAutomationId(DownButton, value + "Down");
            }
        }

        /// <summary>Visible caption under the field; also the accessible name.</summary>
        public string Caption
        {
            set
            {
                CaptionText.Text = value;
                AutomationProperties.SetName(Box, value);
                AutomationProperties.SetName(UpButton, Loc.I.F("IncreaseFmt", value));
                AutomationProperties.SetName(DownButton, Loc.I.F("DecreaseFmt", value));
            }
        }

        int Clamp(int v, int maximum) => Math.Max(Minimum, Math.Min(maximum, v));

        void Render()
        {
            string text = _value.ToString(new string('0', Math.Max(1, Digits)), CultureInfo.InvariantCulture);
            if (Box.Text == text) return;
            _rendering = true;
            try { Box.Text = text; }
            finally { _rendering = false; }
        }

        void Step(int delta, bool commitText = false)
        {
            if ((commitText || TypedMaximum.HasValue) && !Commit()) return;

            int v = _value + delta;
            if (CarryInsteadOfWrap && (v < Minimum || v > Maximum))
            {
                Carry?.Invoke(this, delta);
                return;
            }

            if (Wrap && !CarryInsteadOfWrap)
            {
                int span = Maximum - Minimum + 1;
                v = ((v - Minimum) % span + span) % span + Minimum;
            }
            // Rolls the way the arrow points, also where the clock wraps from 59 to 00.
            SetClamped(v, Maximum, delta);
        }

        internal bool Commit()
        {
            int value = PendingValue;
            if (TryCommitCarry != null && value > Maximum)
            {
                Render();
                return TryCommitCarry(value - _value);
            }
            SetClamped(value, TypedMaximum ?? Maximum);
            return true;
        }

        /// <summary>Off in tests that read the field right after a change.</summary>
        internal static bool Animations = true;

        static readonly Duration RollTime = new Duration(TimeSpan.FromMilliseconds(170));
        static readonly IEasingFunction RollEase = Frozen.Of(new CubicEase { EasingMode = EasingMode.EaseOut });
        const double RollDistance = 16;

        readonly TranslateTransform _textShift = new TranslateTransform();
        readonly TranslateTransform _ghostShift = new TranslateTransform();

        bool AnimateRoll => Animations && SystemParameters.ClientAreaAnimation && IsLoaded && IsVisible;

        /// <summary>
        /// The old number slides out and fades while the new one slides in from the other side, like a counter
        /// wheel. Held arrows restart it every step, so fast repeats read as a quick flicker through the numbers.
        /// </summary>
        void Roll(string before, int direction)
        {
            if (!AnimateRoll || !(Box.Template?.FindName("PART_ContentHost", Box) is FrameworkElement text)) return;
            double from = RollDistance * direction;
            text.RenderTransform = _textShift;
            Ghost.RenderTransform = _ghostShift;
            Ghost.Text = before;
            _textShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, RollTime) { EasingFunction = RollEase });
            text.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, RollTime));
            _ghostShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -from, RollTime) { EasingFunction = RollEase });
            Ghost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, RollTime));
        }

        void OnUp(object sender, RoutedEventArgs e) => Step(1);
        void OnDown(object sender, RoutedEventArgs e) => Step(-1);

        // Holding an arrow repeats it, faster the longer it is held, like a clock or timer: the press itself
        // steps once (ClickMode Press), the repeat starts after a short pause.
        internal static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400);
        internal static readonly TimeSpan RepeatStart = TimeSpan.FromMilliseconds(120);
        internal static readonly TimeSpan RepeatFastest = TimeSpan.FromMilliseconds(30);
        const double RepeatSpeedUp = 0.88;

        DispatcherTimer _repeat;
        ButtonBase _held;
        int _heldDelta;

        /// <summary>Pressed only while the pointer is on the arrow; dragging off pauses the repeat like a scroll bar.</summary>
        internal Func<ButtonBase, bool> IsHeld = arrow => arrow.IsPressed;

        internal TimeSpan? RepeatInterval => _repeat?.Interval;

        void OnArrowDown(object sender, MouseButtonEventArgs e) => BeginRepeat((ButtonBase)sender);

        internal void BeginRepeat(ButtonBase arrow)
        {
            StopRepeat();
            _held = arrow;
            _heldDelta = arrow == UpButton ? 1 : -1;
            _repeat = new DispatcherTimer(DispatcherPriority.Input) { Interval = RepeatDelay };
            _repeat.Tick += (s, a) => RepeatTick();
            _repeat.Start();
        }

        internal void RepeatTick()
        {
            if (_held == null) return;
            if (IsHeld(_held)) Step(_heldDelta);
            if (_repeat == null) return;
            var next = _repeat.Interval == RepeatDelay ? RepeatStart
                : TimeSpan.FromTicks((long)(_repeat.Interval.Ticks * RepeatSpeedUp));
            _repeat.Interval = next < RepeatFastest ? RepeatFastest : next;
        }

        internal void StopRepeat()
        {
            _repeat?.Stop();
            _repeat = null;
            _held = null;
        }

        int _wheel;

        // Precision touchpads send many small deltas per swipe: one step per notch (120), like a mouse wheel.
        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            _wheel += e.Delta;
            int notches = _wheel / Mouse.MouseWheelDeltaForOneLine;
            _wheel %= Mouse.MouseWheelDeltaForOneLine;
            if (notches != 0) Step(notches * WheelStep);
            e.Handled = true;
        }

        // ASCII only: char.IsDigit also accepts other scripts' digits, which the parser rejects.
        static bool IsDigits(string s) => s.Length > 0 && s.All(c => c >= '0' && c <= '9');

        void OnPreviewText(object sender, TextCompositionEventArgs e) => e.Handled = !IsDigits(e.Text);

        void OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            // A copied cell or line carries spaces or a line break around the number.
            var text = (e.SourceDataObject.GetData(DataFormats.UnicodeText) as string)?.Trim();
            if (text == null || !IsDigits(text)) { e.CancelCommand(); return; }
            // The box cuts text past MaxLength, so "00015" would arrive as "0001": drop the leading zeros first,
            // and refuse a number that still does not fit instead of keeping only its first digits.
            text = text.TrimStart('0');
            if (text.Length == 0) text = "0";
            if (Box.MaxLength > 0 && text.Length > Box.MaxLength) e.CancelCommand();
            else e.DataObject = new DataObject(DataFormats.UnicodeText, text);
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Up: Step(1, commitText: true); e.Handled = true; break;
                case Key.Down: Step(-1, commitText: true); e.Handled = true; break;
                case Key.PageUp: Step(10, commitText: true); e.Handled = true; break;
                case Key.PageDown: Step(-10, commitText: true); e.Handled = true; break;
                case Key.Enter: e.Handled = !Commit(); Box.SelectAll(); break;
                // Space raises no PreviewTextInput, so the digit filter never sees it.
                case Key.Space: e.Handled = true; break;
            }
        }

        // Preview edits that can carry, and wait for commit before changing the other field.
        void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_rendering) return;
            int v = PendingValue;
            if (v > Maximum || v == _value)
            {
                if (TypedMaximum.HasValue) PendingValueChanged?.Invoke(this, EventArgs.Empty);
                return;
            }
            _value = v;
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }

        // The right-click menu takes the focus while open; reformatting then would drop the selection it acts on.
        bool InMenu(object element) => element is DependencyObject d && Box.ContextMenu != null &&
                                       (d == Box.ContextMenu || Box.ContextMenu.IsAncestorOf(d));

        void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!InMenu(e.NewFocus)) Commit();
        }

        void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!InMenu(e.OldFocus)) Dispatcher.BeginInvoke(new Action(Box.SelectAll));
        }
    }
}
