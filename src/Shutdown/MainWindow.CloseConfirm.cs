using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Shutdown
{
    /// <summary>
    /// Asks before the window closes while a schedule is pending: the schedule keeps running without the window, which
    /// a stray click on close would otherwise hide. Keep exits, cancel stops the schedule and exits, back stays.
    /// </summary>
    public partial class MainWindow
    {
        // Set once the close is decided (a choice in the dialog, a newer build, Windows ending the session).
        bool _closeAnswered;
        IInputElement _focusBeforeConfirm;

        internal bool IsCloseConfirmOpen => CloseConfirm.Visibility == Visibility.Visible;

        /// <summary>True when the close has to wait for an answer; the dialog is then shown.</summary>
        bool AskBeforeClose()
        {
            if (_closeAnswered || _pending == null || !_settings.ConfirmClose) return false;
            if (IsCloseConfirmOpen) CloseKeepButton.Focus();
            // Closing from the tray menu: the question needs a visible window, which cannot be shown while it closes.
            else if (!IsVisible || IsInTray || WindowState == WindowState.Minimized)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_pending == null || IsCloseConfirmOpen) return;
                    BringToFront();
                    ShowCloseConfirm();
                }));
            else ShowCloseConfirm();
            return true;
        }

        void ShowCloseConfirm()
        {
            _focusBeforeConfirm = Keyboard.FocusedElement;
            CloseDontAsk.IsChecked = false;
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
            CloseTitle.Text = PendingTitle.Text;
            CloseWhen.Text = PendingWhen.Text;
        }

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

        void CloseAnswered()
        {
            if (CloseDontAsk.IsChecked == true) _settings.ConfirmClose = false;
            CloseWithoutAsking();
        }

        void OnCloseKeep(object sender, RoutedEventArgs e) => CloseAnswered();

        void OnCloseCancelPlan(object sender, RoutedEventArgs e)
        {
            HideCloseConfirm();
            AbortSchedule();
            // A part that may still run stays on its card with the error and Retry; the window must not go.
            if (_msgKey == AbortFailedKey) return;
            CloseAnswered();
        }

        void OnCloseBack(object sender, RoutedEventArgs e) => HideCloseConfirm();

        // Windows logging off or shutting down must never wait for the question.
        void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => _closeAnswered = true;
    }
}
