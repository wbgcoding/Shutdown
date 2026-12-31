using System;
using System.Runtime.InteropServices;

namespace Shutdown.Core
{
    /// <summary>Time since Windows started; it keeps counting when the wall clock is set.</summary>
    internal static class SystemUptime
    {
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        public static TimeSpan Now() => TimeSpan.FromMilliseconds(GetTickCount64());
    }

    /// <summary>The pending schedule as the settings file holds it: what the window shows and the background runner waits for.</summary>
    internal sealed class StoredSchedule
    {
        /// <summary>Stored when the event log could not be read while scheduling.</summary>
        public const string UnknownBoot = "unknown";

        public PowerAction Action { get; }
        /// <summary>Windows uptime at the target.</summary>
        public TimeSpan Due { get; }

        StoredSchedule(PowerAction action, TimeSpan due)
        {
            Action = action;
            Due = due;
        }

        /// <summary>
        /// The schedule in the settings; null when there is none, it is unreadable or it was made before the
        /// last Windows start (its uptime no longer means anything).
        /// </summary>
        public static StoredSchedule Read(Settings settings, Func<string> bootMarker)
        {
            // A value outside the time span range is a damaged file, not a schedule. FromMilliseconds rounds to the
            // nearest millisecond on top, so the largest whole value overflows too.
            if (settings == null || !settings.PendingDue.HasValue || settings.PendingDue.Value < 0 ||
                settings.PendingDue.Value >= (long)TimeSpan.MaxValue.TotalMilliseconds ||
                !SameBoot(settings.PendingBoot, bootMarker) ||
                !Enum.TryParse(settings.PendingAction, out PowerAction action) ||
                !Enum.IsDefined(typeof(PowerAction), action)) return null;
            return new StoredSchedule(action, TimeSpan.FromMilliseconds(settings.PendingDue.Value));
        }

        /// <summary>Whether the target is still to come and no further away than a schedule can be set.</summary>
        public bool IsAhead(TimeSpan uptime)
        {
            var left = Due - uptime;
            return left > TimeSpan.Zero && left.TotalSeconds <= Schedule.MaxSeconds;
        }

        /// <summary>Writes the schedule into the settings (not to disk).</summary>
        public static void Store(Settings settings, PowerAction action, TimeSpan due, string boot)
        {
            settings.PendingAction = action.ToString();
            settings.PendingDue = (long)due.TotalMilliseconds;
            settings.PendingBoot = boot ?? UnknownBoot;
        }

        /// <summary>
        /// Whether the saved schedule provably belongs to this boot. Reading keeps an unverifiable one, but only a
        /// verified one may get a new runner: from an earlier boot, its uptime target would fire at a random time.
        /// </summary>
        public static bool BootVerified(Settings settings, Func<string> bootMarker)
        {
            string stored = settings?.PendingBoot;
            if (string.IsNullOrEmpty(stored) || stored == UnknownBoot) return false;
            string current = bootMarker();
            return current != null && stored == current;
        }

        static bool SameBoot(string stored, Func<string> bootMarker)
        {
            if (string.IsNullOrEmpty(stored)) return false;
            string current = bootMarker();
            // Keep the schedule when the boot marker cannot be verified.
            if (stored == UnknownBoot || current == null) return true;
            return stored == current;
        }
    }
}
