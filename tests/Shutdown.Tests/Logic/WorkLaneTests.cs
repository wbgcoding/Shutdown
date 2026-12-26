using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class WorkLaneTests
    {
        static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        /// <summary>A lane on a thread of its own with a message loop, as the window has it.</summary>
        static void OnLane(Action<WorkLane> test)
        {
            Exception failed = null;
            var thread = new Thread(() =>
            {
                try { test(new WorkLane(Dispatcher.CurrentDispatcher)); }
                catch (Exception ex) { failed = ex; }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the lane hangs");
            if (failed != null) throw new InvalidOperationException(failed.Message, failed);
        }

        static void PumpUntil(Func<bool> done)
        {
            var end = DateTime.UtcNow + Patience;
            while (!done())
            {
                Assert.True(DateTime.UtcNow < end, "never got there");
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Thread.Yield();
            }
        }

        static async Task Gate(ManualResetEventSlim gate) => await Task.Run(() => gate.Wait(Patience));

        [Fact]
        public void Steps_come_back_to_the_thread_that_started_the_work() => OnLane(lane =>
        {
            int home = Thread.CurrentThread.ManagedThreadId, away = home, back = 0;
            // Held until the lane was seen busy: work that is done before the await carries on at once.
            var gate = new ManualResetEventSlim();
            lane.Run(async () =>
            {
                away = await Task.Run(() =>
                {
                    gate.Wait(TimeSpan.FromSeconds(10));
                    return Thread.CurrentThread.ManagedThreadId;
                });
                back = Thread.CurrentThread.ManagedThreadId;
            });
            Assert.True(lane.IsBusy);
            gate.Set();
            PumpUntil(() => !lane.IsBusy);
            Assert.NotEqual(home, away);
            Assert.Equal(home, back);
        });

        [Fact]
        public void Finish_does_the_rest_without_a_message_loop() => OnLane(lane =>
        {
            var steps = new List<int>();
            lane.Run(async () =>
            {
                for (int i = 0; i < 3; i++)
                {
                    await Task.Run(() => Thread.Yield());
                    steps.Add(i);
                }
            });
            lane.Finish();
            Assert.Equal(new[] { 0, 1, 2 }, steps);
            Assert.False(lane.IsBusy);
            // The posted wake-ups that are left over find nothing to do.
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(3, steps.Count);
        });

        [Fact]
        public void Only_the_newest_work_waits_for_the_running_one() => OnLane(lane =>
        {
            var ran = new List<string>();
            using (var gate = new ManualResetEventSlim())
            {
                lane.Run(async () => { await Gate(gate); ran.Add("first"); });
                lane.Run(() => { ran.Add("dropped"); return Task.CompletedTask; });
                lane.Run(() => { ran.Add("newest"); return Task.CompletedTask; });
                Assert.True(lane.HasWaiting);
                Assert.Empty(ran);
                gate.Set();
                lane.Finish();
            }
            Assert.Equal(new[] { "first", "newest" }, ran);
        });

        [Fact]
        public void An_error_surfaces_and_the_waiting_work_still_runs() => OnLane(lane =>
        {
            bool ran = false;
            using (var gate = new ManualResetEventSlim())
            {
                lane.Run(async () => { await Gate(gate); throw new InvalidOperationException("broken"); });
                lane.Run(() => { ran = true; return Task.CompletedTask; });
                gate.Set();
                Assert.Equal("broken", Assert.Throws<InvalidOperationException>(() => lane.Finish()).Message);
            }
            Assert.True(ran);
            Assert.False(lane.IsBusy);
        });

        [Fact]
        public void Work_that_fails_right_away_leaves_the_lane_free() => OnLane(lane =>
        {
            Assert.Throws<InvalidOperationException>(() => lane.Run(() => throw new InvalidOperationException()));
            Assert.False(lane.IsBusy);
            bool ran = false;
            lane.Run(() => { ran = true; return Task.CompletedTask; });
            Assert.True(ran);
        });
    }
}
