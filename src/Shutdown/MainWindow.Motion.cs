using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        // While the window holds its height during a slide: the height around both areas, and the room each one takes.
        double _aroundAreas, _modeRoom, _noticeRoom;
        readonly TranslateTransform _belowShift = new TranslateTransform();
        readonly TranslateTransform _startShift = new TranslateTransform();

        internal DayRoll DayRoller => _days;

        void InitializeMotion()
        {
            Motion.Follow(this);
            ModeArea.Moving += (previous, drawn, height) => OnAreaMoving(ModeArea, previous, Math.Max(drawn, height));
            ModeArea.Shifted += OnModeAreaShifted;
            ModeArea.Settled += OnAreaSettled;
            BelowCard.RenderTransform = _belowShift;
            NoticeArea.Moving += (previous, drawn, height) => OnAreaMoving(NoticeArea, previous, Math.Max(drawn, height));
            NoticeArea.Shifted += offset => _startShift.Y = offset;
            NoticeArea.Settled += OnAreaSettled;
            StartButton.RenderTransform = _startShift;
            ArrowClip.Attach(DateHost, PrevDayIcon, NextDayIcon, Orientation.Horizontal);
            _days = new DayRoll(DateLabel, DateGhost, d => Loc.I.DateText(d), () => DateHost.Clip?.Bounds.Width ?? 0);
        }

        /// <summary>A switch between countdown and date fades the new rows in while the area slides to its new height.</summary>
        void ShowMode()
        {
            if (_shownMode is TimeMode shown && shown != SelectedMode) ModeArea.FadeIn();
            _shownMode = SelectedMode;
        }

        /// <summary>Shows or hides a card above the start button. The card is there or gone at once; only its picture fades.</summary>
        void ShowNotice(FrameworkElement card, bool show)
        {
            if (show == (card.Visibility == Visibility.Visible)) return;
            if (!show) NoticeArea.FadeOut(card);
            card.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) Effects.Arrive(card, Motion.Rise, Motion.ContentTime);
        }

        const double FigureRise = 6;

        /// <summary>A figure that jumped comes in from the side it came from: a later time from below, an earlier one from above.</summary>
        static void ShowJump(UIElement figure, bool later) =>
            Effects.Arrive(figure, later ? FigureRise : -FigureRise, Motion.SmallTime);

        /// <summary>The start button's words and icon; another action or a pending schedule fades them over.</summary>
        void ShowStartLabel(string text, string icon)
        {
            if (StartText.Text == text && StartIcon.Text == icon) return;
            StartText.Text = text;
            StartIcon.Text = icon;
            Effects.Arrive(StartLabel, 0, Motion.SmallTime);
        }

        /// <summary>The picked day between the arrows; a change rolls there through every day in between.</summary>
        void ShowDate() => _days.Show(_date, Motion.On(DateRow));

        // Resizing the window every frame stutters and makes Windows paint the new strip black for a moment: the
        // window takes the taller of the old and new height at once, the rows slide inside it, and it fits the
        // content again when the slide has ended (by then the strip it drops is empty).
        void OnAreaMoving(SmoothHeight area, double previous, double room)
        {
            if (WindowState != WindowState.Normal) return;
            if (!_heldHeight)
            {
                _heldHeight = true;
                _modeRoom = area == ModeArea ? previous : ModeArea.ActualHeight;
                _noticeRoom = area == NoticeArea ? previous : NoticeArea.ActualHeight;
                _aroundAreas = ActualHeight - _modeRoom - _noticeRoom;
                SizeToContent = SizeToContent.Manual;
            }
            if (area == ModeArea) _modeRoom = room; else _noticeRoom = room;
            Height = _aroundAreas + _modeRoom + _noticeRoom;
        }

        // The card's bottom edge and everything below it follow the drawn bottom of the mode area.
        void OnModeAreaShifted(double offset)
        {
            MainCard.Extend = offset;
            _belowShift.Y = offset;
        }

        void OnAreaSettled(object sender, EventArgs e)
        {
            if (!_heldHeight || ModeArea.IsMoving || NoticeArea.IsMoving) return;
            _heldHeight = false;
            SizeToContent = SizeToContent.Height;
        }
    }
}
