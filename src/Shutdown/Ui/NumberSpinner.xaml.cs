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

        /// <summary>The shown number comes from the keyboard and is not committed yet: owners hold back anything that would rewrite the box.</summary>
        public bool IsTyping { get; private set; }

        /// <summary>Typing ended (commit, or a value set from outside) without a value change event of its own.</summary>
        public event EventHandler TypingEnded;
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
            ArrowClip.Attach(Roller, UpIcon, DownIcon, Orientation.Vertical);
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
            bool changed = v != _value, wasTyping = IsTyping;
            IsTyping = false;
            string before = Box.Text;
            _value = v;
            Render();
            if (changed && roll != 0) Roll(before, Math.Sign(roll));
            if (changed) ValueChanged?.Invoke(this, EventArgs.Empty);
            else if (wasTyping) TypingEnded?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Commits typed text that is still open (before an action that reads the value).</summary>
        internal void CommitTyping()
        {
            if (IsTyping) Commit();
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

        internal void Step(int delta, bool commitText = false)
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
                bool wasTyping = IsTyping;
                IsTyping = false;
                Render();
                bool carried = TryCommitCarry(value - _value);
                if (wasTyping) TypingEnded?.Invoke(this, EventArgs.Empty);
                return carried;
            }
            SetClamped(value, TypedMaximum ?? Maximum);
            return true;
        }

        // A single step takes RollTime; steps that follow faster (a held arrow, a quick wheel) roll in the time
        // since the last one, never under MinRollTime, so the numbers keep up instead of lagging behind.
        internal static readonly TimeSpan RollTime = Motion.DigitTime;
        internal static readonly TimeSpan MinRollTime = TimeSpan.FromMilliseconds(70);
        static readonly IEasingFunction RollEase = Frozen.Of(new CubicEase { EasingMode = EasingMode.EaseOut });

        readonly TranslateTransform _textShift = new TranslateTransform();
        readonly TranslateTransform[] _ghostShift = { new TranslateTransform(), new TranslateTransform() };
        // Two leaving numbers take turns: a step during a roll starts the next one while the one before fades on.
        int _ghostTurn;
        readonly System.Diagnostics.Stopwatch _sinceRoll = new System.Diagnostics.Stopwatch();

        /// <summary>The time a roll gets when the one before started this long ago (null: none is running).</summary>
        internal static TimeSpan RollTimeAfter(TimeSpan? sinceLast)
        {
            if (sinceLast == null || sinceLast >= RollTime) return RollTime;
            return sinceLast < MinRollTime ? MinRollTime : sinceLast.Value;
        }

        /// <summary>
        /// How far a number travels to leave the field: from the middle until it is fully past the clip at the arrow
        /// icons, so it disappears behind them rather than fading out in the open.
        /// </summary>
        internal double RollDistance
        {
            get
            {
                var clip = ArrowClip.For(Roller, UpIcon, DownIcon, Orientation.Vertical);
                double middle = Roller.ActualHeight / 2;
                double reach = Math.Max(middle - clip.Top, clip.Bottom - middle);
                return reach + Box.ActualHeight / 2;
            }
        }

        /// <summary>The leaving number of the latest roll.</summary>
        internal Glyph Ghost => (_ghostTurn & 1) == 0 ? GhostB : GhostA;

        /// <summary>Both leaving numbers are gone.</summary>
        internal bool GhostsHidden => GhostA.Opacity == 0 && GhostB.Opacity == 0;

        /// <summary>
        /// The old number slides out under one arrow while the new one slides in from under the other, like a
        /// counter wheel. A step during a roll carries on from where the number is: the one on its way in turns
        /// around and leaves from there, so fast repeats run as one fluid motion.
        /// </summary>
        void Roll(string before, int direction)
        {
            if (!Motion.On(this) || !(Box.Template?.FindName("PART_ContentHost", Box) is FrameworkElement text)) return;
            double distance = RollDistance * direction;
            var time = new Duration(RollTimeAfter(_sinceRoll.IsRunning ? _sinceRoll.Elapsed : (TimeSpan?)null));
            _sinceRoll.Restart();
            text.RenderTransform = _textShift;
            int turn = _ghostTurn++ & 1;
            var ghost = turn == 0 ? GhostA : GhostB;
            ghost.RenderTransform = _ghostShift[turn];
            // Where the shown number stands now: mid-roll, or at rest in the middle.
            double y = _textShift.Y, opacity = text.Opacity;
            ghost.Text = before;
            _ghostShift[turn].BeginAnimation(TranslateTransform.YProperty, Motion.Move(y, -distance, time, RollEase));
            ghost.BeginAnimation(OpacityProperty, Motion.Move(opacity, 0, time, RollEase));
            _textShift.BeginAnimation(TranslateTransform.YProperty, Motion.Move(distance, 0, time, RollEase));
            text.BeginAnimation(OpacityProperty, Motion.Move(0, 1, time, RollEase));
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
            // Off the arrow the repeat waits at its pace, so coming back does not race on at full speed.
            if (!IsHeld(_held)) return;
            Step(_heldDelta);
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
            // The box cuts text past MaxLength, so "00015" would arrive as "0001": drop the leading zeros first
            // (behind other digits they count), and refuse a number that still does not fit next to the digits
            // that stay, instead of keeping only its first digits.
            if (Box.SelectionStart == 0) text = text.TrimStart('0');
            if (text.Length == 0) text = "0";
            int staying = Box.Text.Length - Box.SelectionLength;
            if (Box.MaxLength > 0 && staying + text.Length > Box.MaxLength) e.CancelCommand();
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
            IsTyping = true;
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
