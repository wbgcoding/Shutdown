using System;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class ScheduleAdjustTests
    {
        static TimeSpan Seconds(long s) => TimeSpan.FromSeconds(s);

        [Theory]
        // Adding time is never limited here.
        [InlineData(1800, 900, 900)]
        [InlineData(60, 900, 900)]
        [InlineData(1800, 3600, 3600)]
        // Taking off: lands above, on and below the five minute floor.
        [InlineData(1800, -900, -900)]
        [InlineData(1201, -900, -900)]
        [InlineData(1200, -900, -900)]
        [InlineData(1199, -900, -899)]
        [InlineData(420, -900, -120)]
        [InlineData(1800, -3600, -1500)]
        // At or below the floor nothing changes.
        [InlineData(301, -900, -1)]
        [InlineData(300, -900, 0)]
        [InlineData(299, -900, 0)]
        [InlineData(240, -3600, 0)]
        public void A_click_changes_the_time_left_but_not_past_the_floor(long left, long span, long change)
        {
            Assert.Equal(Seconds(change), ScheduleAdjust.Change(Seconds(left), Seconds(span)));
        }

        [Fact]
        public void Repeated_clicks_stop_at_five_minutes()
        {
            var left = TimeSpan.FromMinutes(90);
            left += ScheduleAdjust.Change(left, TimeSpan.FromHours(-1));
            Assert.Equal(TimeSpan.FromMinutes(30), left);
            left += ScheduleAdjust.Change(left, TimeSpan.FromHours(-1));
            Assert.Equal(TimeSpan.FromMinutes(5), left);
            left += ScheduleAdjust.Change(left, TimeSpan.FromMinutes(-15));
            left += ScheduleAdjust.Change(left, TimeSpan.FromHours(-1));
            Assert.Equal(TimeSpan.FromMinutes(5), left);
        }

        [Theory]
        [InlineData(315359999, false)]
        [InlineData(315360000, false)]
        [InlineData(315360001, true)]
        public void Ten_years_is_the_longest_schedule(long newLeft, bool tooLong)
        {
            Assert.Equal(tooLong, ScheduleAdjust.TooLong(Seconds(newLeft)));
        }

        [Theory]
        [InlineData(-1000, true)]
        [InlineData(14999, true)]
        [InlineData(15000, true)]
        [InlineData(15001, false)]
        public void A_change_is_handed_over_at_once_from_fifteen_seconds_left(long heldLeftMs, bool atOnce)
        {
            Assert.Equal(atOnce, ScheduleAdjust.TooCloseToWait(TimeSpan.FromMilliseconds(heldLeftMs)));
        }

        [Theory]
        [InlineData(true, 1001, true)]
        [InlineData(true, 1000, false)]
        [InlineData(true, 999, false)]
        [InlineData(false, 1001, false)]
        [InlineData(false, 999, false)]
        public void Only_a_later_target_of_a_runner_is_picked_up_without_a_replacement(bool appTimed, long due, bool readIt)
        {
            Assert.Equal(readIt, ScheduleAdjust.RunnerCanReadIt(appTimed, Seconds(due), Seconds(1000)));
        }
    }
}
