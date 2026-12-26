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
        bool _messageNew;
        // FollowSlide runs once per frame right now.
        internal bool IsFollowingSlide { get; private set; }

        WindowLift _lift;
        WindowEdge _edge;
        TimeSpan _shownAt;
        readonly TranslateTransform _belowShift = new TranslateTransform();
        readonly TranslateTransform _startShift = new TranslateTransform();
        readonly TranslateTransform _bottomShift = new TranslateTransform();

        internal DayRoll DayRoller => _days;
        internal DigitRoll ClockRoll { get; private set; }
        internal RollOver StartRoll { get; private set; }

        void InitializeMotion()
        {
            Motion.Follow(this);
            _lift = new WindowLift(this);
            _edge = new WindowEdge(this);
            SourceInitialized += (s, e) => _edge.Attach();
            Shell.SizeChanged += (s, e) => FitHeight();
            // On a monitor with another scale, Windows picks the height.
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FitHeight));
            ModeArea.Moving += () => Follow(true);
            ModeArea.Shifted += OnModeAreaShifted;
            BelowCard.RenderTransform = _belowShift;
            NoticeArea.Moving += () =>
            {
                Follow(true);
                SlideMessage();
            };
            NoticeArea.Shifted += offset =>
            {
                _startShift.Y = offset;
                ShiftBottomLine();
            };
            StartButton.RenderTransform = _startShift;
            BottomLine.RenderTransform = _bottomShift;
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

        /// <summary>The height of the content once everything has come to rest.</summary>
        internal double RestHeight => Shell.ActualHeight;

        /// <summary>The height of the content as it is drawn right now: everything below an area moves with its offset.</summary>
        double DrawnHeight => RestHeight + ModeArea.Offset + NoticeArea.Offset;

        // The card's bottom edge and everything below it follow the drawn bottom of the mode area.
        void OnModeAreaShifted(double offset)
        {
            MainCard.Extend = offset;
            _belowShift.Y = offset;
            ShiftBottomLine();
        }

        // Only there on Windows 10, where the window draws its own frame.
        void ShiftBottomLine() => _bottomShift.Y = ModeArea.Offset + NoticeArea.Offset;

        void Follow(bool on)
        {
            if (on == IsFollowingSlide) return;
            IsFollowingSlide = on;
            if (on) CompositionTarget.Rendering += FollowSlide;
            else CompositionTarget.Rendering -= FollowSlide;
        }

        // Once per frame: the bottom edge goes with the rows, down and up.
        void FollowSlide(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _shownAt) return;
            _shownAt = now;
            bool behind = _edge.Follow(DrawnHeight, now);
            if (behind || ModeArea.IsMoving || NoticeArea.IsMoving) return;
            Follow(false);
            KeepOnScreen();
        }

        // The content has another height at rest. A slide takes the edge there; without one it goes there at once.
        void FitHeight()
        {
            if (WindowState == WindowState.Minimized) return;
            if (!IsFollowingSlide) _edge.Put(RestHeight);
            KeepOnScreen();
        }

        /// <summary>Keeps the window above the taskbar, for the height it has once everything has come to rest.</summary>
        void KeepOnScreen() => _lift.Fit(RestHeight, !IsFollowingSlide);
    }
}
