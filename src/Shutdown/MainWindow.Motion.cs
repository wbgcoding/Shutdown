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
        bool _messageNew;
        // FollowSlide runs once per frame right now.
        internal bool IsFollowingSlide { get; private set; }

        WindowLift _lift;
        WindowEdge _edge;
        // The room both areas took in the frame before, and when that was.
        double _shownRoom;
        TimeSpan _shownAt;
        readonly TranslateTransform _belowShift = new TranslateTransform();
        readonly TranslateTransform _startShift = new TranslateTransform();

        internal DayRoll DayRoller => _days;
        internal DigitRoll ClockRoll { get; private set; }
        internal RollOver StartRoll { get; private set; }

        void InitializeMotion()
        {
            Motion.Follow(this);
            _lift = new WindowLift(this);
            _edge = new WindowEdge(this);
            ModeArea.Moving += (previous, drawn, height) => OnAreaMoving(ModeArea, previous, Math.Max(drawn, height));
            ModeArea.Shifted += OnModeAreaShifted;
            ModeArea.Settled += OnAreaSettled;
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
        // follows the slide (FollowSlide).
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
            Follow(true);
            double height = _aroundAreas + room + other.Room;
            // A slide that turns around needs the part that was cut off again.
            if (!double.IsNaN(Height) && height >= Height) _edge.Release();
            Height = height;
            _shownRoom = room + other.Room;
        }

        // The card's bottom edge and everything below it follow the drawn bottom of the mode area.
        void OnModeAreaShifted(double offset)
        {
            MainCard.Extend = offset;
            _belowShift.Y = offset;
        }

        void Follow(bool on)
        {
            if (on == IsFollowingSlide) return;
            IsFollowingSlide = on;
            if (on) CompositionTarget.Rendering += FollowSlide;
            else CompositionTarget.Rendering -= FollowSlide;
        }

        // Once per frame. A window's edge is on the screen a frame earlier than what is drawn inside it, so it takes the
        // place the rows had in the frame before; that also keeps it from ever cutting them off.
        void FollowSlide(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _shownAt) return;
            _shownAt = now;
            if (WindowState == WindowState.Normal)
                _edge.Pull(_aroundAreas + Math.Max(_shownRoom, ModeArea.Target + NoticeArea.Target + 1));
            _shownRoom = ModeArea.Room + NoticeArea.Room;
        }

        /// <summary>Keeps the window above the taskbar, for the height it has once everything has come to rest.</summary>
        void KeepOnScreen() =>
            _lift.Fit(_heldHeight ? _aroundAreas + ModeArea.Target + NoticeArea.Target : ActualHeight, !_heldHeight);

        void OnAreaSettled(object sender, EventArgs e)
        {
            // A minimized window is a narrow stub: sized to its content now, it would come back with rows wrapped to
            // that width. It is fitted when it is back; until then, nothing follows areas that stand still.
            if (WindowState != WindowState.Minimized) Settle();
            else if (!ModeArea.IsMoving && !NoticeArea.IsMoving) Follow(false);
        }

        void Settle()
        {
            if (!_heldHeight || ModeArea.IsMoving || NoticeArea.IsMoving) return;
            _heldHeight = false;
            Follow(false);
            SizeToContent = SizeToContent.Height;
            // The height may already fit, and then nothing else tells the window that it has its room back.
            UpdateLayout();
            _edge.Forget();
            KeepOnScreen();
        }

        void FitAfterRestore()
        {
            Settle();
            // Still not settled: a slide is running, and the edge follows it again.
            if (_heldHeight) Follow(true);
            KeepOnScreen();
        }
    }
}
