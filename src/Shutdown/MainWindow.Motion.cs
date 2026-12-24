using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;

namespace Shutdown
{
    // The window's own animations: the mode switch, the day between the arrows, and the frame rate they run at.
    public partial class MainWindow
    {
        DayRoll _days;
        TimeMode? _shownMode;
        bool _heldHeight;
        // While the window's height follows a slide: the height around both areas.
        double _aroundAreas;
        DispatcherOperation _shrinkAsked;
        readonly System.Diagnostics.Stopwatch _shrinkWait = new System.Diagnostics.Stopwatch();
        bool _messageNew;

        /// <summary>How long the window's edge may lag behind on a busy PC before it goes ahead of input.</summary>
        const int MaxShrinkWaitMs = 30;

        /// <summary>One in so many steps of the window's edge lets waiting input go first.</summary>
        const int StepsPerInputTurn = 2;

        int _shrinkSteps;

        /// <summary>The next step of the window's edge while it waits for its turn; a test holds it back.</summary>
        internal DispatcherOperation ShrinkAsked => _shrinkAsked;

        WindowLift _lift;
        readonly TranslateTransform _belowShift = new TranslateTransform();
        readonly TranslateTransform _startShift = new TranslateTransform();

        internal DayRoll DayRoller => _days;
        internal DigitRoll ClockRoll { get; private set; }
        internal RollOver StartRoll { get; private set; }

        void InitializeMotion()
        {
            Motion.Follow(this);
            _lift = new WindowLift(this);
            ModeArea.Moving += (previous, drawn, height) => OnAreaMoving(ModeArea, previous, Math.Max(drawn, height));
            ModeArea.Shifted += OnModeAreaShifted;
            ModeArea.Settled += OnAreaSettled;
            ModeArea.HeldBack = NoticeArea.HeldBack = StepWithWindow;
            BelowCard.RenderTransform = _belowShift;
            NoticeArea.Moving += (previous, drawn, height) =>
            {
                OnAreaMoving(NoticeArea, previous, Math.Max(drawn, height));
                SlideMessage();
            };
            NoticeArea.Shifted += offset => _startShift.Y = offset;
            NoticeArea.Settled += OnAreaSettled;
            StartButton.RenderTransform = _startShift;
            ArrowClip.Attach(DateHost, PrevDayIcon, NextDayIcon, Orientation.Horizontal);
            ClockRoll = new DigitRoll(PendingClock, ClockGhostA, ClockGhostB);
            StartRoll = new RollOver(StartGhostA, StartGhostB);
            StartLabel.RenderTransform = StartRoll.Shift;
            _days = new DayRoll(DateLabel, DateGhost, d => Loc.I.DateText(d), () => DateHost.Clip?.Bounds.Width ?? 0);
        }

        /// <summary>A switch between countdown and date fades the new rows in while the area slides to its new height.</summary>
        void ShowMode()
        {
            if (_shownMode is TimeMode shown && shown != SelectedMode) ModeArea.FadeIn();
            _shownMode = SelectedMode;
        }

        /// <summary>Shows or hides a card above the start button. The card is there or gone at once; only its picture fades.</summary>
        internal void ShowNotice(FrameworkElement card, bool show)
        {
            if (show == (card.Visibility == Visibility.Visible)) return;
            if (!show) NoticeArea.FadeOut(card);
            card.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && card == MessageCard)
            {
                // It has no earlier place to come from until the next layout pass is over.
                _messageNew = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => _messageNew = false));
            }
            if (show) Effects.Arrive(card, Motion.Rise, Motion.ContentTime);
        }

        // The timer card comes and goes above the message: the message slides to its new place with the area.
        // Runs while the area is measured, so the message is still arranged where it was.
        void SlideMessage()
        {
            if (_messageNew || MessageCard.Visibility != Visibility.Visible || !Motion.On(MessageCard)) return;
            var shift = Effects.Transform<TranslateTransform>(MessageCard);
            double before = VisualTreeHelper.GetOffset(MessageCard).Y, after = PendingCard.DesiredSize.Height;
            if (Math.Abs(before - after) < 0.5) return;
            bool closes = before > after;
            Effects.Run(shift, TranslateTransform.YProperty, before + shift.Y - after, 0,
                closes ? SmoothHeight.FoldTime : SmoothHeight.ResizeTime, closes ? Motion.Fold : Motion.Standard);
        }

        /// <summary>The start button's words and icon; another action or a pending schedule rolls them over.</summary>
        void ShowStartLabel(string text, string icon)
        {
            if (StartText.Text == text && StartIcon.Text == icon) return;
            var ghost = (Panel)StartRoll.Next;
            ((IconGlyph)ghost.Children[0]).Text = StartIcon.Text;
            ((Glyph)ghost.Children[1]).Text = StartText.Text;
            StartText.Text = text;
            StartIcon.Text = icon;
            if (Motion.On(StartLabel)) StartRoll.Turn(StartFace.ActualHeight, StartLabel, Motion.LabelTime, ClearStartGhosts);
            else
            {
                StartRoll.Rest(StartLabel);
                ClearStartGhosts();
            }
        }

        // Invisible words would still take their width.
        void ClearStartGhosts()
        {
            foreach (var ghost in new Panel[] { StartGhostA, StartGhostB })
            {
                ((IconGlyph)ghost.Children[0]).Text = "";
                ((Glyph)ghost.Children[1]).Text = "";
            }
        }

        /// <summary>The picked day between the arrows; a change rolls there through every day in between.</summary>
        void ShowDate() => _days.Show(_date, Motion.On(DateRow));

        // Windows paints the new strip of a growing window black for a moment, so the window takes a taller height at
        // once and the rows slide inside it. A window that gets smaller uncovers nothing of its own: its bottom edge
        // follows the slide (AskToShrink).
        void OnAreaMoving(SmoothHeight area, double previous, double room)
        {
            if (WindowState != WindowState.Normal) return;
            var other = area == ModeArea ? NoticeArea : ModeArea;
            if (!_heldHeight)
            {
                _heldHeight = true;
                _aroundAreas = ActualHeight - previous - other.ActualHeight;
                SizeToContent = SizeToContent.Manual;
            }
            Height = _aroundAreas + room + other.Room;
        }

        // The card's bottom edge and everything below it follow the drawn bottom of the mode area.
        void OnModeAreaShifted(double offset)
        {
            MainCard.Extend = offset;
            _belowShift.Y = offset;
        }

        // While the window gets smaller, the rows wait for its edge and both take the step together. Moved by their
        // own clock, the rows were a frame ahead of the edge in one picture and level with it in the next, so the
        // gap below the start button flickered.
        bool StepWithWindow()
        {
            if (!_heldHeight || WindowState != WindowState.Normal || Math.Max(ModeArea.Offset, NoticeArea.Offset) <= 0) return false;
            AskToShrink();
            return true;
        }

        // Called while a frame is being built, where the window must not be resized: the step follows right after.
        // Resizing draws the window at once, so rows moved just before are in the same picture as the new edge.
        void AskToShrink()
        {
            if (!_heldHeight) return;
            if (_shrinkAsked != null)
            {
                // On a busy PC frame follows frame and nothing below them gets a turn: the edge would follow in
                // coarse steps.
                if (_shrinkWait.ElapsedMilliseconds > MaxShrinkWaitMs) _shrinkAsked.Priority = DispatcherPriority.Render;
                return;
            }
            _shrinkWait.Restart();
            // Resizing already waits for the screen. Behind the next frame as well, only every other frame would move;
            // always ahead of input, a click would wait until the window is at rest.
            bool inputFirst = ++_shrinkSteps % StepsPerInputTurn == 0;
            _shrinkAsked = Dispatcher.BeginInvoke(inputFirst ? DispatcherPriority.Input : DispatcherPriority.Render, new Action(() =>
            {
                _shrinkAsked = null;
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
                ModeArea.Follow(scale);
                NoticeArea.Follow(scale);
                if (!_heldHeight || WindowState != WindowState.Normal) return;
                double height = Math.Ceiling((_aroundAreas + ModeArea.Room + NoticeArea.Room) * scale - 0.01) / scale;
                if (height < Height) Height = height;
            }));
        }

        /// <summary>Keeps the window above the taskbar, for the height it has once everything has come to rest.</summary>
        void KeepOnScreen() =>
            _lift.Fit(_heldHeight ? _aroundAreas + ModeArea.Target + NoticeArea.Target : ActualHeight, !_heldHeight);

        void OnAreaSettled(object sender, EventArgs e)
        {
            if (!_heldHeight) return;
            if (ModeArea.IsMoving || NoticeArea.IsMoving)
            {
                // One area is done; the window gives back its room while the other still moves.
                AskToShrink();
                return;
            }
            _heldHeight = false;
            SizeToContent = SizeToContent.Height;
            // The height may already fit, and then nothing else tells the window that it has its room back.
            UpdateLayout();
            KeepOnScreen();
        }
    }
}
