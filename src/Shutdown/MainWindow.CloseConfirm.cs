using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Shutdown
{
    /// <summary>
    /// Asks before the window closes while a schedule is pending: the schedule keeps running without the window, which
    /// a stray click on close would otherwise hide. Keep exits, cancel stops the schedule and exits, X (or Esc) stays.
    /// </summary>
    public partial class MainWindow
    {
        // Set once the close is decided (a choice in the dialog, a newer build, Windows ending the session).
        bool _closeAnswered;
        IInputElement _focusBeforeConfirm;

        internal bool IsCloseConfirmOpen => CloseConfirm.Visibility == Visibility.Visible;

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
                    if (_pending == null) return;
                    BringToFront();
                    if (IsCloseConfirmOpen) CloseKeepButton.Focus();
                    else ShowCloseConfirm();
                }));
            else if (IsCloseConfirmOpen) CloseKeepButton.Focus();
            else ShowCloseConfirm();
            return true;
        }

        void ShowCloseConfirm()
        {
            _focusBeforeConfirm = Keyboard.FocusedElement;
            CloseDontAsk.IsChecked = false;
            CloseClockBox.MinWidth = 0;
            RefreshCloseConfirm();
            // Disabled content keeps Tab, Enter and clicks inside the dialog.
            MainContent.IsEnabled = false;
            CloseConfirm.Visibility = Visibility.Visible;
            UpdateLayout();
            FitCloseButtons();
            CloseKeepButton.Focus();
        }

        /// <summary>Puts the two exits side by side when both labels fit on one line there, else one above the other.</summary>
        internal void FitCloseButtons()
        {
            double cell = (CloseButtons.ActualWidth - CloseButtons.ColumnDefinitions[1].ActualWidth) / 2;
            bool sideBySide = NaturalWidth(CloseKeepButton) <= cell && NaturalWidth(CloseCancelPlanButton) <= cell;
            Grid.SetColumnSpan(CloseKeepButton, sideBySide ? 1 : 3);
            Grid.SetColumnSpan(CloseCancelPlanButton, sideBySide ? 1 : 3);
            Grid.SetColumn(CloseCancelPlanButton, sideBySide ? 2 : 0);
            Grid.SetRow(CloseCancelPlanButton, sideBySide ? 0 : 1);
            CloseCancelPlanButton.Margin = new Thickness(0, sideBySide ? 0 : 6, 0, 0);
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

        void HideCloseConfirm()
        {
            if (!IsCloseConfirmOpen) return;
            CloseConfirm.Visibility = Visibility.Collapsed;
            MainContent.IsEnabled = true;
            var back = _focusBeforeConfirm as UIElement;
            _focusBeforeConfirm = null;
            if (back == null || !back.IsVisible || !back.Focus()) StartButton.Focus();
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

        void OnCloseKeep(object sender, RoutedEventArgs e)
        {
            RememberCloseChoice(false);
            CloseWithoutAsking();
        }

        void OnCloseCancelPlan(object sender, RoutedEventArgs e)
        {
            HideCloseConfirm();
            RememberCloseChoice(true);
            CancelPlanAndClose();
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
