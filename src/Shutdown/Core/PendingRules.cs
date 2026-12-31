using System;

namespace Shutdown.Core
{
    /// <summary>What the window's tick decides about a schedule; all times are Windows uptime.</summary>
    internal static class PendingRules
    {
        // The window ticks every second; a last tick this close to the target means the PC was awake until then.
        static readonly TimeSpan TickSlack = TimeSpan.FromSeconds(10);

        // A runner that ends again this soon after a restart is not started a third time.
        static readonly TimeSpan ReviveQuiet = TimeSpan.FromMinutes(1);

        /// <summary>
        /// Whether a target that has passed was slept through: the runner skips one this late, and the window was
        /// not awake to see it come up.
        /// </summary>
        internal static bool Missed(TimeSpan now, TimeSpan lastTick, TimeSpan due) =>
            now - due > ScheduleRunner.MissedGrace && lastTick < due - TickSlack;

        /// <summary>Whether a runner that has ended was restarted only just before.</summary>
        internal static bool EndedAgain(TimeSpan now, TimeSpan? revivedAt) =>
            revivedAt is TimeSpan at && now - at < ReviveQuiet;
    }
}
