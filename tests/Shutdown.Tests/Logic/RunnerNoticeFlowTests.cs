using System;
using System.Collections.Generic;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>The notification wired to a real <see cref="ScheduleRunner"/>, the way <c>RunnerEntry</c> builds them.</summary>
    [Trait("Layer", "Logic")]
    public class RunnerNoticeFlowTests
    {
        const string Marker = "boot:7";
        static readonly DateTime Clock = new DateTime(2026, 12, 7, 12, 0, 0);

        sealed class FakeToast : IToast
        {
            public string Body;
            public Action<string> Press;
            public void Show(string title, string body, IReadOnlyList<ToastButton> buttons, Action<string> onActivated)
            {
                Body = body;
                Press = onActivated;
            }
            public void Hide() { }
        }

        static StoredSchedule Saved(PowerAction action, TimeSpan due)
        {
            var settings = new Settings();
            StoredSchedule.Store(settings, action, due, Marker);
            return StoredSchedule.Read(settings, () => Marker);
        }

        [Fact]
        public void A_schedule_postponed_before_the_window_died_is_shown_and_cancelled_as_the_saved_one()
        {
            TimeSpan uptime = TimeSpan.FromHours(10);
            StoredSchedule stored = Saved(PowerAction.Sleep, uptime + TimeSpan.FromMinutes(5));
            var toast = new FakeToast();
            ScheduleRunner runner = null;
            bool cancelled = false, signalled = false;
            int waits = 0;

            runner = new ScheduleRunner(
                () => stored, () => uptime,
                wait =>
                {
                    if (++waits == 1)
                    {
                        // The window adds 15 minutes (no signal to the runner), then is killed; the user presses Cancel.
                        stored = Saved(PowerAction.Sleep, uptime + TimeSpan.FromMinutes(20));
                        notice.WindowKilled();
                        toast.Press(RunnerNotice.CancelArgument);
                        return signalled;
                    }
                    uptime += wait;
                    return signalled;
                },
                () => signalled = false, on => { }, new FakeRunner(), new FakeSuspendRunner(), s => { },
                expected =>
                {
                    // Like ClearStored: only the exact saved schedule is removed.
                    if (stored == null || stored.Action != expected.Action || stored.Due != expected.Due) return false;
                    stored = null;
                    cancelled = true;
                    return true;
                },
                () => signalled = true);
            notice = new RunnerNotice(toast, () => RunnerEntry.ScheduleToShow(() => stored, () => runner.Pending),
                () => uptime, () => Clock,
                (s, target, now) => new NoticeTexts { Title = "T", Body = target.ToString("HH:mm"), CancelLabel = "C", OpenLabel = "O" },
                runner.CancelFromNotification, () => { }, s => { });

            Assert.Equal(RunnerOutcome.Cancelled, runner.Run());
            Assert.Equal("12:20", toast.Body);
            Assert.True(cancelled);
            Assert.Null(stored);
        }

        RunnerNotice notice;

        [Fact]
        public void Without_a_readable_saved_schedule_the_runners_own_one_is_shown()
        {
            var running = Saved(PowerAction.Hibernate, TimeSpan.FromHours(11));
            Assert.Same(running, RunnerEntry.ScheduleToShow(() => throw new InvalidOperationException("locked"), () => running));
            Assert.Same(running, RunnerEntry.ScheduleToShow(() => null, () => running));
            // Windows times a saved shutdown itself, so the runner still speaks for its own schedule.
            var windowsTimed = Saved(PowerAction.Shutdown, TimeSpan.FromHours(12));
            Assert.Same(running, RunnerEntry.ScheduleToShow(() => windowsTimed, () => running));
            var saved = Saved(PowerAction.Sleep, TimeSpan.FromHours(12));
            Assert.Same(saved, RunnerEntry.ScheduleToShow(() => saved, () => running));
        }
    }
}
