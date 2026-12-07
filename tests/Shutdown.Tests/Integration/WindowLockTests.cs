using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>
    /// The window lock only works because Windows reports an owner that died as an abandoned mutex.
    /// These tests prove that on the raw mutex with a real child process, under a name of their own.
    /// </summary>
    [Trait("Layer", "Integration")]
    public class WindowLockTests
    {
        static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

        [Fact]
        public void The_lock_name_lives_in_the_session_namespace()
        {
            Assert.StartsWith(@"Local\", RunnerChannel.WindowLockName);
        }

        [Fact]
        public void A_child_that_releases_the_lock_ends_it_normally()
        {
            string name = @"Local\BGCoding.Shutdown.Test." + Guid.NewGuid().ToString("N");
            string ready = name + ".ready";
            using var readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ready);
            using var child = StartOwner(name, ready, "Start-Sleep -Milliseconds 300; $m.ReleaseMutex();");
            try
            {
                Assert.True(readyEvent.WaitOne(Wait), "the child never took the lock");
                using var mutex = new Mutex(false, name);
                Assert.True(mutex.WaitOne(Wait));
                mutex.ReleaseMutex();
            }
            finally { End(child); }
        }

        [Fact]
        public void A_child_that_is_killed_leaves_the_lock_abandoned()
        {
            string name = @"Local\BGCoding.Shutdown.Test." + Guid.NewGuid().ToString("N");
            string ready = name + ".ready";
            using var readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ready);
            using var child = StartOwner(name, ready, "Start-Sleep -Seconds 120;");
            try
            {
                Assert.True(readyEvent.WaitOne(Wait), "the child never took the lock");
                using var mutex = new Mutex(false, name);
                Assert.False(mutex.WaitOne(200), "the child still owns the lock");
                child.Kill();
                Assert.True(child.WaitForExit(10000));
                Assert.Throws<AbandonedMutexException>(() => mutex.WaitOne(Wait));
                // The exception still hands the lock over.
                mutex.ReleaseMutex();
            }
            finally { End(child); }
        }

        // Hidden child: takes the mutex on its main thread, announces it, then runs the given steps.
        static Process StartOwner(string name, string readyName, string steps)
        {
            string script = "$m = New-Object System.Threading.Mutex($false, '" + name + "'); [void]$m.WaitOne(); " +
                "[System.Threading.EventWaitHandle]::OpenExisting('" + readyName + "').Set(); " + steps;
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
            return Process.Start(new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -Command \"" + script + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }

        static void End(Process child)
        {
            try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { }
            child.WaitForExit(5000);
        }
    }
}
