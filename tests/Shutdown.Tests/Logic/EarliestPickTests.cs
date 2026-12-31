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

        [Theory]
        // Berlin: 40 s and 15 s before the clocks jump from 02:00 to 03:00.
        [InlineData(20, "03:00")]
        [InlineData(45, "03:01")]
        public void The_earliest_minute_skips_the_spring_gap(int second, string expected)
        {
            var e = Earliest(new DateTime(2027, 3, 28), 1, 0, Utc(2027, 3, 28, 0, 59, second), Berlin);
            Assert.Equal("2027-03-28 " + expected, e?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        }

        [Theory]
        // Berlin, 25 October 2026: 02:00 to 03:00 happens twice, first from 00:00 UTC, then from 01:00 UTC.
        // First pass: seconds past the minute, exactly the lead, one second past it. Then the second pass.
        [InlineData(0, 10, 15, "02:11", 0, 11)]
        [InlineData(0, 10, 30, "02:11", 0, 11)]
        [InlineData(0, 10, 31, "02:12", 0, 12)]
        [InlineData(1, 10, 15, "02:11", 1, 11)]
        public void The_earliest_minute_of_the_repeated_hour_is_the_one_just_ahead(
            int utcHour, int utcMinute, int second, string expected, int targetUtcHour, int targetUtcMinute)
        {
            var date = new DateTime(2026, 10, 25);
            var now = Utc(2026, 10, 25, utcHour, utcMinute, second);
            var e = Earliest(date, 1, 0, now, Berlin);
            Assert.Equal(expected, e?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            var target = Schedule.FromTarget(date, e.Value.Hour, e.Value.Minute, now, Berlin);
            Assert.Equal(Utc(2026, 10, 25, targetUtcHour, targetUtcMinute), target.TargetUtc);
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
