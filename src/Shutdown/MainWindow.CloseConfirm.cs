using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Shutdown.Ui;

namespace Shutdown
{
    /// <summary>
    /// Asks before the window closes while a schedule is pending: the schedule keeps running without the window, which
    /// a stray click on close would otherwise hide. One button quits; the timer switch decides whether the schedule
    /// goes on (on) or is cancelled first (off). X (or Esc) only hides the question.
    /// </summary>
    public partial class MainWindow
    {
        // Set once the close is decided (a choice in the dialog, a newer build, Windows ending the session).
        bool _closeAnswered;
        IInputElement _focusBeforeConfirm;

        // The question counts as open from the moment it is asked until the moment it is dismissed; the fade out that
        // follows is only a picture of it going away.
        bool _closeConfirmOpen;

        // The card rises and fades in over the dimmed window; leaving it only fades, quicker. A newer start or stop
        // of the fade makes the one before it end without a trace.
        static readonly Duration CloseShowTime = new Duration(TimeSpan.FromMilliseconds(220));
        static readonly Duration CloseHideTime = new Duration(TimeSpan.FromMilliseconds(140));
        const double CloseRise = 8;
        int _closeFade;
        readonly TranslateTransform _closeShift = new TranslateTransform();

        internal bool IsCloseConfirmOpen => _closeConfirmOpen;

        bool IsHiddenOrMinimized => !IsVisible || IsInTray || WindowState == WindowState.Minimized;

        /// <summary>The remembered cancel waits for the next dispatcher turn.</summary>
        bool _cancelQueued;

        bool _isClosed;

        /// <summary>
        /// True when the window has to stay: the question is shown, or the remembered "cancel" failed and its error
        /// is shown. Without the question the exit chosen with "Don't ask again" applies.
        /// </summary>
        bool AskBeforeClose()
        {
            if (_closeAnswered || _pending == null) return false;
            if (!_settings.ConfirmClose)
            {
                if (!_settings.CloseCancelsPlan) return false;
                // Hide() is not allowed while Closing runs, so this close stops and the cancel follows one turn later
                // with the window already gone, as with the question's own cancel button. A second close meanwhile
                // queues nothing more, and a close that needs no answer (a newer build) comes first.
                if (_cancelQueued) return true;
                _cancelQueued = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _cancelQueued = false;
                    if (_isClosed || _closeAnswered) return;
                    if (_pending == null) CloseWithoutAsking();
                    else CancelPlanAndClose();
                }));
                return true;
            }
            // Closing from the tray menu: the question needs a visible window, which cannot be shown while it closes.
            // A question left open when the window went to the tray comes back with it.
            if (IsHiddenOrMinimized)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isClosed || _closeAnswered) return;
                    // The schedule ended meanwhile: nothing left to ask about, and the stopped close must not leave
                    // the window hidden.
                    if (_pending == null) { CloseWithoutAsking(); return; }
                    BringToFront();
                    if (IsCloseConfirmOpen) CloseQuitButton.Focus();
                    else ShowCloseConfirm();
                }));
            else if (IsCloseConfirmOpen) CloseQuitButton.Focus();
            else ShowCloseConfirm();
            return true;
        }

        void ShowCloseConfirm()
        {
            _focusBeforeConfirm = Keyboard.FocusedElement;
            CloseDontAsk.IsChecked = false;
            CloseTimerToggle.IsChecked = true;
            CloseClockBox.MinWidth = 0;
            RefreshCloseConfirm();
            // Disabled content keeps Tab, Enter and clicks inside the dialog.
            MainContent.IsEnabled = false;
            _closeConfirmOpen = true;
            // A question still fading out comes back from where it is.
            bool leaving = CloseConfirm.Visibility == Visibility.Visible;
            CloseConfirm.Visibility = Visibility.Visible;
            CloseConfirm.IsHitTestVisible = true;
            UpdateLayout();
            FadeCloseConfirmIn(leaving);
            CloseQuitButton.Focus();
        }

        void FadeCloseConfirmIn(bool fromCurrent)
        {
            int fade = ++_closeFade;
            if (!Motion.On(CloseConfirm))
            {
                SettleCloseConfirm();
                return;
            }
            double opacity = fromCurrent ? CloseConfirm.Opacity : 0;
            double rise = fromCurrent ? _closeShift.Y : CloseRise;
            CloseCard.RenderTransform = _closeShift;
            var show = Motion.Move(opacity, 1, CloseShowTime, Motion.Standard);
            show.Completed += (s, e) =>
            {
                if (fade == _closeFade) SettleCloseConfirm();
            };
            CloseConfirm.Opacity = opacity;
            CloseConfirm.BeginAnimation(OpacityProperty, show);
            _closeShift.BeginAnimation(TranslateTransform.YProperty, Motion.Move(rise, 0, CloseShowTime, Motion.Standard));
        }

        // The question at rest: no animation left holding a value, so the text is drawn sharp.
        void SettleCloseConfirm()
        {
            CloseConfirm.BeginAnimation(OpacityProperty, null);
            CloseConfirm.Opacity = 1;
            _closeShift.BeginAnimation(TranslateTransform.YProperty, null);
            _closeShift.Y = 0;
        }

        static double NaturalWidth(UIElement element)
        {
            element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return element.DesiredSize.Width;
        }

        void RefreshCloseConfirm()
        {
            CloseIcon.Text = ActionIcon(_pending.Action);
            // The action alone: "Hibernate scheduled" beside a running clock wrapped back and forth as the digits changed.
            CloseTitle.Text = Core.Loc.I["Act" + _pending.Action];
            CloseWhen.Text = PendingWhen.Text;
            // The countdown runs on here as on the card behind, with the days on a line of their own above the time,
            // so the row stays two lines high; under one day the time alone gets the bigger size.
            TimeSpan left = _pending.Due - Uptime();
            string days = Core.Loc.I.ClockDayCount(left);
            CloseDays.Text = days ?? "";
            CloseDays.Visibility = days == null ? Visibility.Collapsed : Visibility.Visible;
            CloseClock.Text = Core.Loc.I.ClockTime(left);
            CloseClock.FontSize = days == null ? CloseClockSizeAlone : CloseClockSizeUnderDays;
            CloseClock.LineHeight = Math.Round(CloseClock.FontSize * 1.15);
            CloseClock.Foreground = PendingClock.Foreground;
            CloseDays.Foreground = PendingClock.Foreground;
            AutomationProperties.SetName(CloseClockBox, AutomationProperties.GetName(PendingClock));
            AutomationProperties.SetName(CloseClock, AutomationProperties.GetName(PendingClock));
            // The clock column only grows while the question is open, so the text beside it never re-wraps per tick.
            // DesiredSize holds the margin too; MinWidth does not.
            double text = NaturalWidth(CloseClockBox) - CloseClockBox.Margin.Left - CloseClockBox.Margin.Right;
            CloseClockBox.MinWidth = Math.Max(CloseClockBox.MinWidth, text);
        }

        const double CloseClockSizeAlone = 22, CloseClockSizeUnderDays = 16;

        /// <summary>
        /// Dismisses the question: at once as far as state and focus go, with a short fade as the picture. A window that
        /// is about to hide passes <paramref name="instant"/>, as a fade cannot run in a hidden window.
        /// </summary>
        void HideCloseConfirm(bool instant = false)
        {
            if (!IsCloseConfirmOpen) return;
            _closeConfirmOpen = false;
            int fade = ++_closeFade;
            MainContent.IsEnabled = true;
            var back = _focusBeforeConfirm as UIElement;
            _focusBeforeConfirm = null;
            if (back == null || !back.IsVisible || !back.Focus()) StartButton.Focus();

            if (instant || !Motion.On(CloseConfirm))
            {
                CloseConfirm.Visibility = Visibility.Collapsed;
                SettleCloseConfirm();
                return;
            }
            // Clicks go through to the window while the question fades out.
            CloseConfirm.IsHitTestVisible = false;
            var hide = Motion.Move(CloseConfirm.Opacity, 0, CloseHideTime, Motion.Exit);
            hide.Completed += (s, e) =>
            {
                if (fade != _closeFade) return;
                CloseConfirm.Visibility = Visibility.Collapsed;
                CloseConfirm.IsHitTestVisible = true;
                SettleCloseConfirm();
            };
            CloseConfirm.BeginAnimation(OpacityProperty, hide);
        }

        /// <summary>Closes without the question; the schedule stays as it is.</summary>
        internal void CloseWithoutAsking()
        {
            _closeAnswered = true;
            Close();
        }

        // "Don't ask again" makes the chosen exit the one every later close takes.
        void RememberCloseChoice(bool cancelsPlan)
        {
            if (CloseDontAsk.IsChecked != true) return;
            _settings.ConfirmClose = false;
            _settings.CloseCancelsPlan = cancelsPlan;
        }

        // Timer on: the schedule goes on without the window. Off: it is cancelled with the quit.
        void OnCloseQuit(object sender, RoutedEventArgs e)
        {
            if (CloseTimerToggle.IsChecked == true)
            {
                RememberCloseChoice(false);
                CloseWithoutAsking();
                return;
            }
            HideCloseConfirm(instant: true);
            RememberCloseChoice(true);
            CancelPlanAndClose();
        }

        void OnCloseTimerChanged(object sender, RoutedEventArgs e)
        {
            CloseTile.Opacity = CloseTimerToggle.IsChecked == true ? 1 : 0.5;
            Ui.ToggleSwitch.Slide(CloseTimerToggle);
        }

        /// <summary>
        /// Cancels the schedule and closes. The window goes first: cancelling waits for shutdown.exe and the runner,
        /// and a window that stops drawing meanwhile looks frozen. A part that may still run brings it back with
        /// the error and Retry on the card.
        /// </summary>
        void CancelPlanAndClose()
        {
            Hide();
            AbortSchedule();
            if (_msgKey == AbortFailedKey)
            {
                BringToFront();
                return;
            }
            CloseWithoutAsking();
        }

        void OnCloseBack(object sender, RoutedEventArgs e) => HideCloseConfirm();

        // Windows logging off or shutting down must never wait for the question.
        void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => _closeAnswered = true;
    }
}
