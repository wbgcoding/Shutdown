using System;

namespace Shutdown.Core
{
    /// <summary>The rules for moving a running schedule with the +15 min and +1 h buttons.</summary>
    internal static class ScheduleAdjust
    {
        /// <summary>Taking time off stops this far before the target, so a click never makes it fire at once.</summary>
        internal static readonly TimeSpan ShortenFloor = TimeSpan.FromMinutes(5);

        // Too close to the target to wait: the old timer would fire before the new one is set.
        static readonly TimeSpan AdjustNoWaitLeft = TimeSpan.FromSeconds(15);

        /// <summary>What a click of span really changes with left to go (negative span: not past the floor).</summary>
        internal static TimeSpan Change(TimeSpan left, TimeSpan span)
        {
            var newLeft = left + span;
            if (span < TimeSpan.Zero && newLeft < ShortenFloor) newLeft = left > ShortenFloor ? ShortenFloor : left;
            return newLeft - left;
        }

        internal static bool TooLong(TimeSpan newLeft) => newLeft.TotalSeconds > Schedule.MaxSeconds;

        /// <summary>heldLeft: what the schedule Windows or the runner holds has left.</summary>
        internal static bool TooCloseToWait(TimeSpan heldLeft) => heldLeft <= AdjustNoWaitLeft;

        /// <summary>A waiting runner reads a later target in time; an earlier one it would only see too late.</summary>
        internal static bool RunnerCanReadIt(bool appTimed, TimeSpan due, TimeSpan heldDue) => appTimed && due > heldDue;
    }
}
