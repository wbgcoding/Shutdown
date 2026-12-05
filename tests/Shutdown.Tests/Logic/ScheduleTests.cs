using System;
using System.Globalization;
using System.Linq;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>Boundary and regression tests for Schedule; clocks are fixed UTC instants and zones explicit.</summary>
    [Trait("Layer", "Logic")]
    public class ScheduleEdgeTests
    {
        static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

        static DateTime Utc(int y, int mo, int d, int h, int mi, int s = 0, int ms = 0) =>
            new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Utc);

        // 12:00 in Berlin (summer time, UTC+2).
        static readonly DateTime SummerNoonUtc = Utc(2026, 6, 1, 10, 0);

        [Fact]
        public void Constants_match_the_shutdown_exe_limits()
        {
            Assert.Equal(60, Schedule.MinCountdownSeconds);
            Assert.Equal(315360000, Schedule.MaxSeconds);
            Assert.Equal(3650L * 86400, Schedule.MaxSeconds);
            Assert.Equal("/a", Schedule.AbortArgs);
        }

        [Theory]
        [InlineData(0, 0, "ErrTooShort")]
        [InlineData(0, 1, null)]
        [InlineData(0, 59, null)]
        [InlineData(0, 60, null)]
        [InlineData(0, -1, "ErrTooShort")]
        [InlineData(-1, 0, "ErrTooShort")]
        [InlineData(-1, 60, "ErrTooShort")]
        [InlineData(-1, 59, "ErrTooShort")]
        [InlineData(-1, 61, null)]
        [InlineData(1, -30, null)]
        [InlineData(1, -60, "ErrTooShort")]
        [InlineData(87600, 0, null)]
        [InlineData(87599, 60, null)]
        [InlineData(87600, 1, "ErrTooLong")]
        [InlineData(87601, -59, "ErrTooLong")]
        [InlineData(int.MaxValue, 0, "ErrTooLong")]
        [InlineData(int.MaxValue, int.MaxValue, "ErrTooLong")]
        [InlineData(int.MinValue, 0, "ErrTooShort")]
        [InlineData(int.MinValue, int.MinValue, "ErrTooShort")]
        public void Countdown_bounds(int h, int m, string error)
        {
            var r = Schedule.FromCountdown(h, m, SummerNoonUtc);
            Assert.Equal(error == null, r.Ok);
            Assert.Equal(error, r.ErrorKey);
        }

        [Fact]
        public void Countdown_exact_lower_bound_is_sixty_seconds()
        {
            var r = Schedule.FromCountdown(0, 1, SummerNoonUtc);
            Assert.True(r.Ok);
            Assert.Equal(60, r.Seconds);
            Assert.Equal(Utc(2026, 6, 1, 10, 1), r.TargetUtc);
        }

        [Fact]
        public void Countdown_exact_upper_bound_is_ten_years()
        {
            var r = Schedule.FromCountdown(87600, 0, SummerNoonUtc);
            Assert.True(r.Ok);
            Assert.Equal(Schedule.MaxSeconds, r.Seconds);
            Assert.Equal(SummerNoonUtc.AddSeconds(Schedule.MaxSeconds), r.TargetUtc);
        }

        [Fact]
        public void Countdown_result_is_utc_and_target_is_its_local_time()
        {
            var r = Schedule.FromCountdown(2, 15, SummerNoonUtc);
            Assert.Equal(8100, r.Seconds);
            Assert.Equal(DateTimeKind.Utc, r.TargetUtc.Kind);
            Assert.Equal(SummerNoonUtc.AddSeconds(8100), r.TargetUtc);
            Assert.Equal(DateTimeKind.Local, r.Target.Kind);
            Assert.Equal(r.TargetUtc.ToLocalTime(), r.Target);
        }

        [Fact]
        public void Countdown_counts_from_the_instant_not_from_the_wall_clock_kind()
        {
            // The same instant given as UTC and as local must give the same target.
            var local = SummerNoonUtc.ToLocalTime();
            Assert.Equal(Schedule.FromCountdown(1, 0, SummerNoonUtc).TargetUtc, Schedule.FromCountdown(1, 0, local).TargetUtc);
        }

        [Fact]
        public void Invalid_results_carry_no_target_and_no_seconds()
        {
            var r = Schedule.FromCountdown(0, 0, SummerNoonUtc);
            Assert.False(r.Ok);
            Assert.Equal(0, r.Seconds);
            Assert.Equal(default(DateTime), r.TargetUtc);
        }

        [Fact]
        public void Valid_results_have_no_error_key()
        {
            Assert.Null(Schedule.FromCountdown(0, 5, SummerNoonUtc).ErrorKey);
            Assert.Null(Schedule.FromTarget(new DateTime(2026, 6, 1), 13, 0, SummerNoonUtc, Berlin).ErrorKey);
        }

        [Fact]
        public void Target_exactly_sixty_seconds_ahead_is_accepted_and_59_is_too_soon()
        {
            // 12:01 Berlin = 10:01 UTC.
            var ok = Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 1, SummerNoonUtc, Berlin);
            Assert.True(ok.Ok);
            Assert.Equal(60, ok.Seconds);
            Assert.Equal(Utc(2026, 6, 1, 10, 1), ok.TargetUtc);

            var soon = Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 1, SummerNoonUtc.AddSeconds(41), Berlin);
            Assert.False(soon.Ok);
            Assert.Equal("ErrTooSoon", soon.ErrorKey);
            Assert.Equal("ErrTooSoon", Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 1, SummerNoonUtc.AddSeconds(40).AddMilliseconds(1), Berlin).ErrorKey);
            Assert.True(Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 1, SummerNoonUtc.AddSeconds(40), Berlin).Ok);
        }

        [Fact]
        public void Target_seconds_use_the_ceiling()
        {
            // 60.5 s ahead -> 61.
            var r = Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 1, SummerNoonUtc.AddMilliseconds(-500), Berlin);
            Assert.Equal(61, r.Seconds);
            // 119.001 s ahead -> 120.
            r = Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 2, SummerNoonUtc.AddMilliseconds(999), Berlin);
            Assert.Equal(120, r.Seconds);
            // Exactly whole seconds stay as they are.
            r = Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 2, SummerNoonUtc, Berlin);
            Assert.Equal(120, r.Seconds);
        }

        [Fact]
        public void Target_in_the_past_and_now_are_past_not_too_soon()
        {
            Assert.Equal("ErrPast", Schedule.FromTarget(new DateTime(2026, 6, 1), 12, 0, SummerNoonUtc, Berlin).ErrorKey);
            Assert.Equal("ErrPast", Schedule.FromTarget(new DateTime(2026, 6, 1), 11, 59, SummerNoonUtc, Berlin).ErrorKey);
            Assert.Equal("ErrPast", Schedule.FromTarget(new DateTime(2026, 5, 31), 23, 59, SummerNoonUtc, Berlin).ErrorKey);
            Assert.Equal("ErrPast", Schedule.FromTarget(new DateTime(2020, 1, 1), 0, 0, SummerNoonUtc, Berlin).ErrorKey);
        }

        [Fact]
        public void Target_ignores_the_time_of_day_of_the_date_argument()
        {
            var r = Schedule.FromTarget(new DateTime(2026, 6, 1, 23, 59, 59), 13, 0, SummerNoonUtc, Berlin);
            Assert.True(r.Ok);
            Assert.Equal(3600, r.Seconds);
        }

        [Fact]
        public void Target_exact_ten_years_ok_and_one_minute_more_too_long()
        {
            // 2026-06-01 12:00 Berlin plus 3650 days is 2036-05-29 12:00 Berlin, also summer time.
            var date = new DateTime(2026, 6, 1).AddDays(3650);
            var ok = Schedule.FromTarget(date, 12, 0, SummerNoonUtc, Berlin);
            Assert.True(ok.Ok);
            Assert.Equal(Schedule.MaxSeconds, ok.Seconds);
            var far = Schedule.FromTarget(date, 12, 1, SummerNoonUtc, Berlin);
            Assert.Equal("ErrTooLong", far.ErrorKey);
        }

        [Fact]
        public void Target_result_is_utc_and_target_is_its_local_time()
        {
            var r = Schedule.FromTarget(new DateTime(2026, 6, 1), 14, 30, SummerNoonUtc, Berlin);
            Assert.Equal(Utc(2026, 6, 1, 12, 30), r.TargetUtc);
            Assert.Equal(DateTimeKind.Utc, r.TargetUtc.Kind);
            Assert.Equal(DateTimeKind.Local, r.Target.Kind);
            Assert.Equal(r.TargetUtc.ToLocalTime(), r.Target);
        }

        [Fact]
        public void Target_uses_the_offset_of_the_target_day_not_of_now()
        {
            // Now is winter time (UTC+1); the target day is in summer time (UTC+2).
            var now = Utc(2027, 3, 20, 11, 0);
            var r = Schedule.FromTarget(new DateTime(2027, 4, 1), 12, 0, now, Berlin);
            Assert.Equal(Utc(2027, 4, 1, 10, 0), r.TargetUtc);
        }

        [Fact]
        public void Target_in_a_zone_without_daylight_saving_is_plain_offset_math()
        {
            var now = Utc(2026, 6, 1, 10, 0);
            var r = Schedule.FromTarget(new DateTime(2026, 6, 1), 11, 0, now, TimeZoneInfo.Utc);
            Assert.Equal(3600, r.Seconds);
            Assert.Equal(Utc(2026, 6, 1, 11, 0), r.TargetUtc);
        }

        [Fact]
        public void Skipped_spring_time_is_reported_even_when_it_would_be_in_the_past()
        {
            // The invalid-time check comes first; the user must hear that the time does not exist.
            var now = Utc(2027, 3, 28, 12, 0);
            Assert.Equal("ErrInvalidTime", Schedule.FromTarget(new DateTime(2027, 3, 28), 2, 30, now, Berlin).ErrorKey);
            Assert.Equal("ErrInvalidTime", Schedule.FromTarget(new DateTime(2027, 3, 28), 2, 0, now, Berlin).ErrorKey);
            Assert.Equal("ErrInvalidTime", Schedule.FromTarget(new DateTime(2027, 3, 28), 2, 59, now, Berlin).ErrorKey);
        }

        [Fact]
        public void Spring_gap_edges_are_valid()
        {
            var now = Utc(2027, 3, 27, 12, 0);
            // 01:59 is the last minute before the gap, 03:00 the first after it.
            var before = Schedule.FromTarget(new DateTime(2027, 3, 28), 1, 59, now, Berlin);
            var after = Schedule.FromTarget(new DateTime(2027, 3, 28), 3, 0, now, Berlin);
            Assert.True(before.Ok);
            Assert.True(after.Ok);
            Assert.Equal(Utc(2027, 3, 28, 0, 59), before.TargetUtc);
            Assert.Equal(Utc(2027, 3, 28, 1, 0), after.TargetUtc);
            // The two are one minute apart in real time.
            Assert.Equal(60, (after.TargetUtc - before.TargetUtc).TotalSeconds);
        }

        [Fact]
        public void Repeated_hour_takes_the_second_pass_when_the_first_is_exactly_now()
        {
            // 02:30 happens at 00:30 UTC (summer) and 01:30 UTC (winter).
            var date = new DateTime(2026, 10, 25);
            var atFirst = Schedule.FromTarget(date, 2, 30, Utc(2026, 10, 25, 0, 30), Berlin);
            Assert.True(atFirst.Ok);
            Assert.Equal(Utc(2026, 10, 25, 1, 30), atFirst.TargetUtc);
            Assert.Equal(3600, atFirst.Seconds);
        }

        [Fact]
        public void Repeated_hour_first_pass_still_wins_with_exactly_a_minute_left()
        {
            var r = Schedule.FromTarget(new DateTime(2026, 10, 25), 2, 30, Utc(2026, 10, 25, 0, 29), Berlin);
            Assert.True(r.Ok);
            Assert.Equal(Utc(2026, 10, 25, 0, 30), r.TargetUtc);
            Assert.Equal(60, r.Seconds);
        }

        [Fact]
        public void Repeated_hour_is_past_once_both_passes_are_over()
        {
            // 01:31 UTC is after the second 02:30.
            var r = Schedule.FromTarget(new DateTime(2026, 10, 25), 2, 30, Utc(2026, 10, 25, 1, 31), Berlin);
            Assert.Equal("ErrPast", r.ErrorKey);
        }

        [Fact]
        public void Times_around_the_repeated_hour_are_not_ambiguous()
        {
            // 01:59 (summer, once) and 03:00 (winter, once) around the repeated 02:00 hour.
            var now = Utc(2026, 10, 24, 12, 0);
            Assert.Equal(Utc(2026, 10, 24, 23, 59), Schedule.FromTarget(new DateTime(2026, 10, 25), 1, 59, now, Berlin).TargetUtc);
            Assert.Equal(Utc(2026, 10, 25, 2, 0), Schedule.FromTarget(new DateTime(2026, 10, 25), 3, 0, now, Berlin).TargetUtc);
        }

        [Fact]
        public void Target_across_the_autumn_change_counts_the_extra_hour()
        {
            // 00:00 summer (22:00 UTC) to 04:00 winter (03:00 UTC) is five real hours.
            var r = Schedule.FromTarget(new DateTime(2026, 10, 25), 4, 0, Utc(2026, 10, 24, 22, 0), Berlin);
            Assert.Equal(5 * 3600, r.Seconds);
        }

        [Fact]
        public void Target_across_the_spring_change_loses_the_skipped_hour()
        {
            // 00:00 winter (23:00 UTC) to 04:00 summer (02:00 UTC) is three real hours.
            var r = Schedule.FromTarget(new DateTime(2027, 3, 28), 4, 0, Utc(2027, 3, 27, 23, 0), Berlin);
            Assert.Equal(3 * 3600, r.Seconds);
        }

        [Theory]
        [InlineData(PowerAction.Shutdown, 60, "/s /f /t 60 /c \"Example comment\"")]
        [InlineData(PowerAction.Shutdown, 0, "/s /f /t 0 /c \"Example comment\"")]
        [InlineData(PowerAction.Shutdown, 315360000, "/s /f /t 315360000 /c \"Example comment\"")]
        [InlineData(PowerAction.Restart, 61, "/r /f /t 61 /c \"Example comment\"")]
        [InlineData(PowerAction.Restart, 315360000, "/r /f /t 315360000 /c \"Example comment\"")]
        [InlineData(PowerAction.Hibernate, 0, "/h /f")]
        [InlineData(PowerAction.Hibernate, 3600, "/h /f")]
        [InlineData(PowerAction.Hibernate, 315360000, "/h /f")]
        public void Args_for_shutdown_exe_actions(PowerAction a, int seconds, string expected)
        {
            Assert.Equal(expected, Schedule.ArgsFor(a, seconds, "Example comment"));
        }

        [Fact]
        public void Args_are_always_forced_and_carry_no_reason()
        {
            foreach (PowerAction a in Enum.GetValues(typeof(PowerAction)))
            {
                if (a == PowerAction.Sleep) continue;
                var args = Schedule.ArgsFor(a, 90, "Example comment");
                Assert.Contains("/f", args.Split(' '));
                Assert.DoesNotContain("/d", args);
            }
        }

        [Fact]
        public void Args_use_the_invariant_number_format()
        {
            var old = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                Assert.Equal("/s /f /t 1234567 /c \"Example comment\"", Schedule.ArgsFor(PowerAction.Shutdown, 1234567, "Example comment"));
            }
            finally { CultureInfo.CurrentCulture = old; }
        }

        [Fact]
        public void App_timing_is_defined_for_every_action()
        {
            foreach (PowerAction a in Enum.GetValues(typeof(PowerAction)))
                Assert.Equal(a == PowerAction.Hibernate || a == PowerAction.Sleep, Schedule.IsAppTimed(a));
        }

        [Fact]
        public void Enum_names_match_what_settings_store()
        {
            // Settings persist these names; renaming one would orphan stored schedules.
            Assert.Equal(new[] { "Shutdown", "Restart", "Hibernate", "Sleep" }, Enum.GetNames(typeof(PowerAction)));
            Assert.Equal(new[] { "Countdown", "At" }, Enum.GetNames(typeof(TimeMode)));
        }
    }

    [Trait("Layer", "Logic")]
    public class ScheduleTests
    {
        static readonly DateTime Now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);

        [Theory]
        [InlineData(0, 0, "ErrTooShort")]
        [InlineData(0, 1, null)]
        [InlineData(1, 30, null)]
        [InlineData(999, 59, null)]
        [InlineData(87601, 0, "ErrTooLong")]
        public void Countdown_validates_range(int h, int m, string error)
        {
            var r = Schedule.FromCountdown(h, m, Now);
            Assert.Equal(error == null, r.Ok);
            Assert.Equal(error, r.ErrorKey);
            if (r.Ok)
            {
                Assert.Equal(h * 3600 + m * 60, r.Seconds);
                Assert.Equal(Now.ToUniversalTime().AddSeconds(r.Seconds), r.TargetUtc);
            }
        }

        [Fact]
        public void Target_in_the_past_or_now_is_rejected()
        {
            Assert.Equal("ErrPast", Schedule.FromTarget(Now.Date, 11, 59, Now).ErrorKey);
            Assert.Equal("ErrPast", Schedule.FromTarget(Now.Date, 12, 0, Now).ErrorKey);
        }

        [Fact]
        public void Target_seconds_round_up()
        {
            var now = Now.AddSeconds(0.4);
            var r = Schedule.FromTarget(Now.Date, 12, 2, now);
            Assert.True(r.Ok);
            Assert.Equal(120, r.Seconds);
            Assert.Equal(new DateTime(2026, 10, 16, 12, 2, 0), r.Target);
        }

        [Fact]
        public void Target_needs_a_short_lead_time()
        {
            Assert.True(Schedule.FromTarget(Now.Date, 12, 1, Now.AddSeconds(40)).Ok);
            Assert.Equal("ErrTooSoon", Schedule.FromTarget(Now.Date, 12, 1, Now.AddSeconds(41)).ErrorKey);
            Assert.True(Schedule.FromTarget(Now.Date, 12, 1, Now).Ok);
        }

        [Fact]
        public void Target_tomorrow_counts_a_full_day()
        {
            var r = Schedule.FromTarget(Now.Date.AddDays(1), 12, 0, Now);
            Assert.Equal(86400, r.Seconds);
        }

        [Fact]
        public void Target_beyond_ten_years_is_rejected()
        {
            Assert.Equal("ErrTooLong", Schedule.FromTarget(Now.Date.AddYears(11), 0, 0, Now).ErrorKey);
        }

        [Fact]
        public void Target_across_dst_end_counts_real_seconds()
        {
            // Only meaningful where the clock falls back on 2026-10-25 (Central Europe).
            if (TimeZoneInfo.Local.Id != "W. Europe Standard Time") return;
            var now = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Local);
            var r = Schedule.FromTarget(now.Date, 4, 0, now);
            Assert.Equal(4 * 3600, r.Seconds);
        }

        static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

        [Fact]
        public void Time_skipped_by_spring_clock_change_is_rejected()
        {
            var now = new DateTime(2027, 3, 27, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal("ErrInvalidTime", Schedule.FromTarget(new DateTime(2027, 3, 28), 2, 30, now, Berlin).ErrorKey);
            Assert.True(Schedule.FromTarget(new DateTime(2027, 3, 28), 3, 0, now, Berlin).Ok);
        }

        [Fact]
        public void Repeated_autumn_hour_uses_its_first_occurrence()
        {
            // 00:00 summer time = 22:00 UTC; 02:30 summer time = 00:30 UTC.
            var now = new DateTime(2026, 10, 24, 22, 0, 0, DateTimeKind.Utc);
            var r = Schedule.FromTarget(new DateTime(2026, 10, 25), 2, 30, now, Berlin);
            Assert.Equal(9000, r.Seconds);
            Assert.Equal(new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc), r.TargetUtc);
        }

        [Fact]
        public void Repeated_autumn_hour_uses_its_second_occurrence_once_the_first_passed()
        {
            // 02:10 winter time (second pass) = 01:10 UTC; 02:40 then is 01:40 UTC, 30 minutes ahead.
            var now = new DateTime(2026, 10, 25, 1, 10, 0, DateTimeKind.Utc);
            var r = Schedule.FromTarget(new DateTime(2026, 10, 25), 2, 40, now, Berlin);
            Assert.True(r.Ok);
            Assert.Equal(new DateTime(2026, 10, 25, 1, 40, 0, DateTimeKind.Utc), r.TargetUtc);
            Assert.Equal(1800, r.Seconds);
        }

        [Fact]
        public void Countdown_across_dst_end_shows_real_end_time()
        {
            if (TimeZoneInfo.Local.Id != "W. Europe Standard Time") return;
            var now = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Local);
            var r = Schedule.FromCountdown(4, 0, now);
            Assert.Equal(new DateTime(2026, 10, 25, 4, 0, 0), r.Target);
        }

        [Theory]
        [InlineData(PowerAction.Shutdown, 90, "/s /f /t 90 /c \"Example comment\"")]
        [InlineData(PowerAction.Restart, 90, "/r /f /t 90 /c \"Example comment\"")]
        [InlineData(PowerAction.Hibernate, 0, "/h /f")]
        public void Args_match_the_action(PowerAction a, int seconds, string expected)
        {
            Assert.Equal(expected, Schedule.ArgsFor(a, seconds, "Example comment"));
        }

        [Theory]
        [InlineData("An \"example\" comment", "An example comment")]
        [InlineData(@"left\right\\", @"left\right")]
        public void Args_remove_quotes_and_trailing_backslashes_from_the_comment(string comment, string expected)
        {
            Assert.Equal("/s /f /t 90 /c \"" + expected + "\"", Schedule.ArgsFor(PowerAction.Shutdown, 90, comment));
        }

        [Theory]
        [InlineData("x", 512)]
        [InlineData("\\", 511)]
        public void Args_limit_the_comment_to_512_characters(string atLimit, int expectedLength)
        {
            string comment = new string('x', 511) + atLimit + "suffix";
            Assert.Equal("/r /f /t 90 /c \"" + new string('x', expectedLength) + "\"",
                Schedule.ArgsFor(PowerAction.Restart, 90, comment));
        }

        [Fact]
        public void Only_hibernate_is_timed_by_the_app()
        {
            Assert.False(Schedule.IsAppTimed(PowerAction.Shutdown));
            Assert.False(Schedule.IsAppTimed(PowerAction.Restart));
            Assert.True(Schedule.IsAppTimed(PowerAction.Hibernate));
            Assert.True(Schedule.IsAppTimed(PowerAction.Sleep));
        }

        [Fact]
        public void Sleep_has_no_shutdown_exe_arguments() =>
            Assert.Throws<ArgumentException>("action", () => Schedule.ArgsFor(PowerAction.Sleep, 0, ""));
    }
}
