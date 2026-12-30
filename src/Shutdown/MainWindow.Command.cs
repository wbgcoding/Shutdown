using System;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        internal void ApplyCommand(Command command)
        {
            // A command answers a close question that is still open, and its result shows in the window behind it.
            HideCloseConfirm(instant: true);
            if (command.Error != null)
            {
                ShowError("ErrCommandLine", command.Error, false);
                return;
            }
            if (command.Abort)
            {
                AbortFromCommand();
                return;
            }

            // A command can arrive long after the last activation; check what the PC allows now. The selection moves off
            // an action that is gone, and a command that meant it is refused.
            var wanted = command.Action ?? SelectedAction;
            RefreshActionAvailability();
            bool timed = command.CountdownMinutes.HasValue || command.At.HasValue;
            if (command.Action == null && !timed) return;
            var action = ActionButton(wanted);
            if (!IsOffered(action))
            {
                ShowError(wanted == PowerAction.Sleep ? "SleepUnavailable" : "HibernateUnavailable", null, false);
                return;
            }

            DateTime day = default;
            if (command.At is TimeSpan wantedTime)
            {
                // Too close to start: say so before anything changes. Moving on to a later minute would be a time
                // nobody asked for.
                var now = Now();
                day = CommandLine.TargetDate(wantedTime, now);
                if (Schedule.FromTarget(day, wantedTime.Hours, wantedTime.Minutes, now).ErrorKey == "ErrTooSoon")
                {
                    ShowError("ErrTooSoon", null, false);
                    return;
                }
            }

            // Save only after the action, mode and fields agree.
            _loading = true;
            try
            {
                action.IsChecked = true;
                if (command.CountdownMinutes is int countdown)
                {
                    ModeCountdown.IsChecked = true;
                    int hours = Math.DivRem(countdown, 60, out int minutes);
                    if (hours > DurHours.Maximum) AllowLongCountdown();
                    SetCountdown(hours, minutes);
                }
                else if (command.At is TimeSpan at)
                {
                    ModeAt.IsChecked = true;
                    _date = day;
                    AtHour.Value = at.Hours;
                    AtMinute.Value = at.Minutes;
                }
            }
            finally { _loading = false; }

            // The fields move a minute that is about to come along to the next one; a command gets the minute it names.
            _keepingAhead = command.At.HasValue;
            try
            {
                OnInputChanged(this, null);
                if (timed) OnStart(this, null);
            }
            finally { _keepingAhead = false; }
        }
    }
}
