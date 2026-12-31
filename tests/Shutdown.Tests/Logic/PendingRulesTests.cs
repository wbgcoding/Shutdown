using System;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class PendingRulesTests
    {
        static TimeSpan Ms(long ms) => TimeSpan.FromMilliseconds(ms);

        [Theory]
        // More than two minutes late, and the last tick more than ten seconds before the target.
        [InlineData(1119999, 900000, false)]
        [InlineData(1120000, 900000, false)]
        [InlineData(1120001, 900000, true)]
        [InlineData(1600000, 989999, true)]
        [InlineData(1600000, 990000, false)]
        [InlineData(1600000, 990001, false)]
        [InlineData(1600000, 999000, false)]
        public void A_target_is_missed_only_when_the_pc_slept_through_it(long now, long lastTick, bool missed)
        {
            Assert.Equal(missed, PendingRules.Missed(Ms(now), Ms(lastTick), Ms(1000000)));
        }

        [Theory]
        [InlineData(100000, true)]
        [InlineData(159999, true)]
        [InlineData(160000, false)]
        [InlineData(160001, false)]
        public void A_runner_that_ends_within_a_minute_of_its_restart_ended_again(long now, bool again)
        {
            Assert.Equal(again, PendingRules.EndedAgain(Ms(now), Ms(100000)));
        }

        [Theory]
        // Not warned yet: from one minute before the target on, on top or not.
        [InlineData(false, false, 60001, "None")]
        [InlineData(false, false, 60000, "Warn")]
        [InlineData(false, true, 60000, "Warn")]
        [InlineData(false, false, 59999, "Warn")]
        [InlineData(false, false, 0, "Warn")]
        [InlineData(false, true, -1, "Warn")]
        // Warned: only a due card that still stays on top changes.
        [InlineData(true, true, 30000, "None")]
        [InlineData(true, true, 1, "None")]
        [InlineData(true, true, 0, "StopStayingOnTop")]
        [InlineData(true, true, -1, "StopStayingOnTop")]
        [InlineData(true, false, 0, "None")]
        [InlineData(true, false, 30000, "None")]
        public void The_last_minute_warns_once_and_stops_staying_on_top_when_due(bool warned, bool onTop, long leftMs, string step)
        {
            Assert.Equal(step, PendingRules.LastMinuteStep(warned, onTop, Ms(leftMs)).ToString());
        }

        [Fact]
        public void A_runner_that_was_never_restarted_did_not_end_again()
        {
            Assert.False(PendingRules.EndedAgain(Ms(100000), null));
        }
    }
}
