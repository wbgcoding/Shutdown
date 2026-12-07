using System;
using System.IO;
using System.Threading;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>Setting up the killed-window notification must never take the hibernate or sleep run down with it.</summary>
    [Collection("window")]
    [Trait("Layer", "Logic")]
    public class RunnerNoticeStartTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownTests-" + Guid.NewGuid().ToString("N"));
        readonly string _before = Log.Dir;

        public RunnerNoticeStartTests() { Log.Dir = Path.Combine(_dir, "logs"); }

        public void Dispose()
        {
            Log.Dir = _before;
            try { Directory.Delete(_dir, true); } catch { }
        }

        static RunnerNotice Notice() => new RunnerNotice(null, () => null, () => TimeSpan.Zero, () => DateTime.Now,
            null, s => false, () => { }, s => { });

        [Fact]
        public void A_notification_that_cannot_be_created_is_logged_and_the_run_goes_on_without_it()
        {
            var notice = RunnerEntry.StartNotice(() => throw new InvalidOperationException("no toast"), n => () => { });
            Assert.Null(notice);
            string log = File.ReadAllText(Log.FilePath);
            Assert.Contains("runner: notice unavailable", log);
            Assert.Contains("no toast", log);
        }

        [Fact]
        public void A_watch_that_cannot_be_created_is_logged_and_the_run_goes_on_without_it()
        {
            Assert.Null(RunnerEntry.StartNotice(Notice, n => throw new InvalidOperationException("no watch")));
            Assert.Contains("runner: notice unavailable", File.ReadAllText(Log.FilePath));
        }

        [Fact]
        public void A_working_setup_returns_the_notification_and_runs_the_watch_on_its_own_thread()
        {
            using (var ran = new ManualResetEvent(false))
            {
                int callerThread = Thread.CurrentThread.ManagedThreadId, watchThread = 0;
                var made = Notice();
                var notice = RunnerEntry.StartNotice(() => made, n => () => { watchThread = Thread.CurrentThread.ManagedThreadId; ran.Set(); });
                Assert.Same(made, notice);
                Assert.True(ran.WaitOne(TimeSpan.FromSeconds(10)));
                Assert.NotEqual(callerThread, watchThread);
            }
        }
    }
}
