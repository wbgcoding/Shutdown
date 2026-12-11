using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Shell;
using Shutdown.Core;
using Shutdown.Ui;

namespace Shutdown
{
    public partial class MainWindow
    {
        internal static string ClockBrushKey(TimeSpan left) => TaskbarState.StateFor(left) switch
        {
            TaskbarItemProgressState.Error => "Urgent",
            TaskbarItemProgressState.Paused => "Warn",
            _ => "Text"
        };

        /// <summary>
        /// The tray icon's tooltip: the action and the time left while a schedule is pending, else the product name.
        /// The window title always shows only the product name; the card shows the time.
        /// </summary>
        internal string TrayText { get; private set; } = Loc.ProductName;

        void UpdatePending(DateTime now)
        {
            var pending = _pending;
            TimeSpan? left = pending == null ? null : pending.Due - Uptime();
            var (progressValue, progressState) = TaskbarState.For(left, pending?.Total ?? TimeSpan.Zero);
            TaskbarItemInfo.ProgressValue = progressValue;
            TaskbarItemInfo.ProgressState = progressState;

            if (pending == null)
            {
                TrayText = Loc.ProductName;
                // Move focus before the card collapses so Tab can continue from Start.
                if (PendingCard.IsKeyboardFocusWithin && !StartButton.Focus())
                    ActionButton(SelectedAction).Focus();
                PendingCard.Visibility = Visibility.Collapsed;
                // Nothing left to keep or cancel: the question is moot.
                HideCloseConfirm();
                return;
            }

            var L = Loc.I;
            var clock = L.Clock(left.Value);
            var (titleKey, pendingKey) = pending.Action switch
            {
                PowerAction.Restart => ("TitlePendingRestart", "PendingRestart"),
                PowerAction.Hibernate => ("TitlePendingHibernate", "PendingHibernate"),
                PowerAction.Sleep => ("TitlePendingSleep", "PendingSleep"),
                _ => ("TitlePendingShutdown", "PendingShutdown")
            };
            TrayText = L.F(titleKey, clock);
            bool appears = PendingCard.Visibility != Visibility.Visible;
            PendingCard.Visibility = Visibility.Visible;
            if (appears) FadeInPendingCard();
            PendingTitle.Text = L[pendingKey];
            PendingWhen.Text = L.F("SummaryAt", L.RelativeDateText(pending.Target, now), L.TimeText(pending.Target));
            PendingClock.Text = clock;
            SetBrush(PendingClock, ClockBrushKey(left.Value));
            AutomationProperties.SetName(PendingClock, L.F("PendingRemaining", clock));
            if (IsCloseConfirmOpen) RefreshCloseConfirm();
        }
    }
}
