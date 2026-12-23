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

            // A command can arrive long after the last activation; check what the PC allows now.
            ShowAvailableActions();
            bool timed = command.CountdownMinutes.HasValue || command.At.HasValue;
            if (command.Action == null && !timed) return;
            var wanted = command.Action ?? SelectedAction;
            var action = ActionButton(wanted);
            if (!IsOffered(action))
            {
                ShowError(wanted == PowerAction.Sleep ? "SleepUnavailable" : "HibernateUnavailable", null, false);
                return;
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
                    _date = CommandLine.TargetDate(at, Now());
                    AtHour.Value = at.Hours;
                    AtMinute.Value = at.Minutes;
                }
            }
            finally { _loading = false; }

            OnInputChanged(this, null);
            if (timed) OnStart(this, null);
        }
    }
}
