using System;
using System.Collections.Generic;
using System.Threading;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class WindowWatchTests
    {
        /// <summary>A lock that answers each wait from a script; null in it means a window still owns the lock.</summary>
        sealed class FakeLock : IWindowLock
        {
            readonly Queue<WindowEnd?> _answers;
            public bool Disposed;
            public FakeLock(params WindowEnd?[] answers) { _answers = new Queue<WindowEnd?>(answers); }
            public WindowEnd? Wait(TimeSpan timeout) => _answers.Count == 0 ? (WindowEnd?)null : _answers.Dequeue();
            public void Dispose() => Disposed = true;
        }

        /// <summary>Opens each scripted lock in turn (null = no window), then stops the watch.</summary>
        sealed class Rig
        {
            public readonly List<string> Events = new List<string>();
            public readonly Queue<FakeLock> Locks = new Queue<FakeLock>();
            public int Opens, Pauses;
            /// <summary>Ends the watch at the Nth pause (a wait for the next poll or a stop check).</summary>
            public int StopAtPause = 50;
            public Action OnKilled = () => { };

            public void Run()
            {
                new WindowWatch(
                    () => { Opens++; return Locks.Count == 0 ? null : Locks.Dequeue(); },
                    wait => ++Pauses >= StopAtPause,
                    () => { Events.Add("killed"); OnKilled(); },
                    () => Events.Add("present")).Run();
            }
        }

        [Fact]
        public void No_window_means_polling_without_any_report()
        {
            var rig = new Rig { StopAtPause = 4 };
            rig.Locks.Enqueue(null);
            rig.Run();
            Assert.Empty(rig.Events);
            Assert.Equal(4, rig.Opens);
        }

        [Fact]
        public void A_clean_exit_reports_the_window_but_never_a_kill()
        {
            var window = new FakeLock(null, null, WindowEnd.Clean);
            var rig = new Rig { StopAtPause = 3 };
            rig.Locks.Enqueue(window);
            rig.Run();
            Assert.Equal(new[] { "present" }, rig.Events);
            Assert.True(window.Disposed);
        }

        [Fact]
        public void An_abandoned_lock_reports_one_kill()
        {
            var window = new FakeLock(null, null, WindowEnd.Killed);
            var rig = new Rig { StopAtPause = 4 };
            rig.Locks.Enqueue(window);
            rig.Run();
            Assert.Equal(new[] { "present", "killed" }, rig.Events);
            Assert.True(window.Disposed);
        }

        [Fact]
        public void A_window_that_was_already_dead_at_the_first_look_is_a_kill_without_presence()
        {
            var rig = new Rig { StopAtPause = 2 };
            rig.Locks.Enqueue(new FakeLock(WindowEnd.Killed));
            rig.Run();
            Assert.Equal(new[] { "killed" }, rig.Events);
        }

        [Fact]
        public void A_window_that_comes_back_is_reported_again_and_the_next_kill_too()
        {
            var rig = new Rig { StopAtPause = 8 };
            rig.Locks.Enqueue(new FakeLock(null, WindowEnd.Killed));
            rig.Locks.Enqueue(null);
            rig.Locks.Enqueue(new FakeLock(null, null, WindowEnd.Killed));
            rig.Run();
            Assert.Equal(new[] { "present", "killed", "present", "killed" }, rig.Events);
        }

        [Fact]
        public void Stopping_while_a_window_runs_ends_the_watch_without_a_report_and_lets_go_of_the_lock()
        {
            var window = new FakeLock();
            var rig = new Rig { StopAtPause = 1 };
            rig.Locks.Enqueue(window);
            rig.Run();
            Assert.Equal(new[] { "present" }, rig.Events);
            Assert.True(window.Disposed);
        }

        [Fact]
        public void A_failing_report_or_lock_does_not_end_the_watch()
        {
            var rig = new Rig { StopAtPause = 6, OnKilled = () => throw new InvalidOperationException("toast failed") };
            rig.Locks.Enqueue(new FakeLock(WindowEnd.Killed));
            rig.Locks.Enqueue(new FakeLock(WindowEnd.Killed));
            rig.Run();
            Assert.Equal(new[] { "killed", "killed" }, rig.Events);
            int opens = 0;
            new WindowWatch(() => { if (++opens < 3) throw new UnauthorizedAccessException(); return null; },
                wait => opens >= 3, () => { }, () => { }).Run();
            Assert.Equal(3, opens);
        }

        [Fact]
        public void A_disposed_stop_signal_ends_the_watch_instead_of_throwing()
        {
            // The runner disposes its stop signal as the run ends; a watch still waiting on it must just stop.
            int pauses = 0;
            var gone = new Func<TimeSpan, bool>(wait => ++pauses >= 2 ? throw new ObjectDisposedException("stop") : false);
            new WindowWatch(() => null, gone, () => { }, () => { }).Run();
            Assert.Equal(2, pauses);

            // The same inside the wait on a window's lock.
            int inner = 0;
            var window = new FakeLock(null, null, null, null);
            new WindowWatch(() => window, wait => ++inner >= 2 ? throw new ObjectDisposedException("stop") : false,
                () => { }, () => { }).Run();
            Assert.Equal(2, inner);
            Assert.True(window.Disposed);
        }

        // The real lock on a mutex of the test's own name: a thread that ends while owning it abandons it.
        static string NewName() => @"Local\BGCoding.Shutdown.Test." + Guid.NewGuid().ToString("N");

        [Fact]
        public void The_real_lock_is_absent_without_a_mutex()
        {
            Assert.Null(MutexWindowLock.Open(NewName()));
        }

        [Fact]
        public void The_real_lock_reports_a_held_release_and_leaves_nothing_owned()
        {
            string name = NewName();
            using var owner = new Mutex(false, name);
            var held = new ManualResetEvent(false);
            var release = new ManualResetEvent(false);
            var thread = new Thread(() =>
            {
                owner.WaitOne();
                held.Set();
                release.WaitOne();
                owner.ReleaseMutex();
            });
            thread.Start();
            Assert.True(held.WaitOne(10000));
            using (var window = MutexWindowLock.Open(name))
            {
                Assert.Null(window.Wait(TimeSpan.Zero));
                release.Set();
                Assert.Equal(WindowEnd.Clean, window.Wait(TimeSpan.FromSeconds(10)));
            }
            thread.Join();
            Assert.True(owner.WaitOne(0), "the watch kept the lock");
            owner.ReleaseMutex();
        }

        [Fact]
        public void The_real_lock_reports_an_owner_that_ended_without_releasing_as_killed()
        {
            string name = NewName();
            using var owner = new Mutex(false, name);
            var held = new ManualResetEvent(false);
            var thread = new Thread(() => { owner.WaitOne(); held.Set(); });
            thread.Start();
            Assert.True(held.WaitOne(10000));
            thread.Join();
            using (var window = MutexWindowLock.Open(name))
            {
                Assert.Equal(WindowEnd.Killed, window.Wait(TimeSpan.FromSeconds(10)));
                // Let go at once: the next wait finds an ordinary free lock.
                Assert.Equal(WindowEnd.Clean, window.Wait(TimeSpan.Zero));
            }
        }
    }
}
