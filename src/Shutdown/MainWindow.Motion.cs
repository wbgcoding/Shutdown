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
        // The window height minus the mode area's, while the window holds its height during a slide.
        double _aroundModeArea;
        readonly TranslateTransform _belowShift = new TranslateTransform();
        readonly TranslateTransform _pendingRise = new TranslateTransform();
        const double PendingRise = 8;
        int _pendingFade;

        internal DayRoll DayRoller => _days;

        void InitializeMotion()
        {
            Motion.Follow(this);
            ModeArea.Moving += OnModeAreaMoving;
            ModeArea.Shifted += OnModeAreaShifted;
            ModeArea.Settled += OnModeAreaSettled;
            BelowCard.RenderTransform = _belowShift;
            ArrowClip.Attach(DateHost, PrevDayIcon, NextDayIcon, Orientation.Horizontal);
            _days = new DayRoll(DateLabel, DateGhost, d => Loc.I.DateText(d), () => DateHost.Clip?.Bounds.Width ?? 0);
        }

        /// <summary>A switch between countdown and date fades the new rows in while the area slides to its new height.</summary>
        void ShowMode()
        {
            if (_shownMode is TimeMode shown && shown != SelectedMode) ModeArea.FadeIn();
            _shownMode = SelectedMode;
        }

        /// <summary>
        /// The card of a new schedule rises a few units and fades in, like new content in the mode area. It takes its
        /// room at once; only the picture eases in. The animations are taken off when they end, so no clock is left
        /// holding a value and the text is drawn sharp at rest.
        /// </summary>
        void FadeInPendingCard()
        {
            if (!Motion.On(PendingCard)) return;
            int fadeIn = ++_pendingFade;
            PendingCard.RenderTransform = _pendingRise;
            var fade = Motion.Move(0, 1, SmoothHeight.FadeTime, Motion.Standard);
            var rise = Motion.Move(PendingRise, 0, SmoothHeight.FadeTime, Motion.Standard);
            fade.Completed += (s, e) =>
            {
                if (fadeIn != _pendingFade) return;
                PendingCard.BeginAnimation(OpacityProperty, null);
                _pendingRise.BeginAnimation(TranslateTransform.YProperty, null);
            };
            PendingCard.BeginAnimation(OpacityProperty, fade);
            _pendingRise.BeginAnimation(TranslateTransform.YProperty, rise);
        }

        /// <summary>The picked day between the arrows; a change rolls there through every day in between.</summary>
        void ShowDate() => _days.Show(_date, Motion.On(DateRow));

        // Resizing the window every frame stutters and makes Windows paint the new strip black for a moment: the
        // window takes the taller of the old and new height at once, the rows slide inside it, and it fits the
        // content again when the slide has ended (by then the strip it drops is empty).
        void OnModeAreaMoving(double previous, double drawn, double height)
        {
            if (WindowState != WindowState.Normal) return;
            if (!_heldHeight)
            {
                _heldHeight = true;
                _aroundModeArea = ActualHeight - previous;
                SizeToContent = SizeToContent.Manual;
            }
            Height = _aroundModeArea + Math.Max(drawn, height);
        }

        // The card's bottom edge and everything below it follow the drawn bottom of the mode area.
        void OnModeAreaShifted(double offset)
        {
            MainCard.Extend = offset;
            _belowShift.Y = offset;
        }

        void OnModeAreaSettled(object sender, EventArgs e)
        {
            if (!_heldHeight) return;
            _heldHeight = false;
            SizeToContent = SizeToContent.Height;
        }
    }
}
