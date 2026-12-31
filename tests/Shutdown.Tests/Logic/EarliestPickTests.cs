using System;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class EarliestPickTests
    {
        static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

        static DateTime Utc(int y, int mo, int d, int h, int mi, int s = 0) =>
            new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc);

        static DateTime? Earliest(DateTime date, int hour, int minute, DateTime now, TimeZoneInfo zone) =>
            Schedule.TryEarliestPick(date, hour, minute, now, zone, out var e) ? e : (DateTime?)null;

        [Theory]
        // Past, the current minute, and 29 s ahead move up; 30 s ahead stays.
        [InlineData(0, 11, 0, "12:01")]
        [InlineData(0, 12, 0, "12:01")]
        [InlineData(30, 12, 1, null)]
        [InlineData(31, 12, 1, "12:02")]
        [InlineData(50, 12, 1, "12:02")]
        [InlineData(0, 12, 5, null)]
        public void A_pick_closer_than_the_lead_moves_up_to_the_first_minute_that_meets_it(int second, int hour, int minute, string expected)
        {
            var e = Earliest(new DateTime(2026, 6, 1), hour, minute, Utc(2026, 6, 1, 12, 0, second), TimeZoneInfo.Utc);
            Assert.Equal(expected, e?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void The_date_follows_past_midnight()
        {
            var e = Earliest(new DateTime(2026, 6, 1), 1, 0, Utc(2026, 6, 1, 23, 59, 50), TimeZoneInfo.Utc);
            Assert.Equal(new DateTime(2026, 6, 2, 0, 1, 0), e);
        }

        [Fact]
        public void A_time_that_is_wrong_for_another_reason_stays()
        {
            var now = Utc(2026, 6, 1, 12, 0);
            // More than ten years ahead.
            Assert.Null(Earliest(new DateTime(2037, 6, 1), 12, 0, now, TimeZoneInfo.Utc));
            // Skipped by the spring clock change.
            Assert.Null(Earliest(new DateTime(2027, 3, 28), 2, 30, now, Berlin));
        }

        [Fact]
        public void The_earliest_minute_skips_the_spring_gap()
        {
            // 01:59:20 in Berlin, 40 s before the clocks jump to 03:00.
            var e = Earliest(new DateTime(2027, 3, 28), 1, 0, Utc(2027, 3, 28, 0, 59, 20), Berlin);
            Assert.Equal(new DateTime(2027, 3, 28, 3, 0, 0), e);
        }

        [Fact]
        public void The_earliest_minute_stays_in_the_repeated_hour()
        {
            // 02:10 in Berlin for the second time (winter).
            var e = Earliest(new DateTime(2026, 10, 25), 2, 0, Utc(2026, 10, 25, 1, 10), Berlin);
            Assert.Equal(new DateTime(2026, 10, 25, 2, 11, 0), e);
        }

        [Fact]
        public void A_time_of_the_repeated_hour_with_a_second_pass_to_come_stays()
        {
            // 02:10 summer time: 02:00 is still ahead, in winter time.
            Assert.Null(Earliest(new DateTime(2026, 10, 25), 2, 0, Utc(2026, 10, 25, 0, 10), Berlin));
        }

        [Theory]
        [InlineData(-60000, 1)]
        [InlineData(0, 1)]
        [InlineData(30000, 1)]
        [InlineData(89999, 1)]
        [InlineData(90000, 2)]
        [InlineData(149999, 2)]
        [InlineData(150000, 3)]
        [InlineData(10769999, 179)]
        [InlineData(10770000, 180)]
        public void Time_left_reads_the_nearest_minute_and_never_less_than_one(int leftMs, int minutes)
        {
            Assert.Equal(TimeSpan.FromMinutes(minutes), Schedule.NearestMinute(TimeSpan.FromMilliseconds(leftMs)));
        }
    }
}
