using System;

namespace Shutdown.Core
{
    internal enum WarnStep { None, Warn, StopStayingOnTop }

    /// <summary>What the window's tick decides about a schedule; all times are Windows uptime.</summary>
    internal static class PendingRules
    {
        /// <summary>From this long before the target on, the window warns.</summary>
        internal static readonly TimeSpan LastMinute = TimeSpan.FromMinutes(1);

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

        internal static WarnStep LastMinuteStep(bool warned, bool onTop, TimeSpan left)
        {
            // A Windows-timed card can outlive its target (aborted elsewhere): stop staying on top once it is due.
            if (warned && onTop && left <= TimeSpan.Zero) return WarnStep.StopStayingOnTop;
            return warned || left > LastMinute ? WarnStep.None : WarnStep.Warn;
        }
    }
}
