using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Threading;

namespace Shutdown.Core
{
    /// <summary>What the window needs from the background runner process.</summary>
    internal interface IRunnerControl
    {
        /// <summary>True while a runner process exists (it holds the runner lock).</summary>
        bool IsAlive();

        /// <summary>Starts the runner for the schedule in the settings file; false when it did not come up.</summary>
        bool Start();

        /// <summary>
        /// Tells a running runner to stop. The caller has already removed the schedule from the settings file.
        /// False when a runner exists but could not be reached.
        /// </summary>
        bool Cancel();
    }

    /// <summary>The names that tie the window and the runner process together.</summary>
    internal static class RunnerChannel
    {
        public const string Argument = "--runner";
        public const string LockName = @"Local\BGCoding.Shutdown.Runner";
        public const string CancelName = @"Local\BGCoding.Shutdown.Runner.Cancel";
    }

    internal sealed class RunnerControl : IRunnerControl
    {
        static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Set by the test suite so no test can ever start a real process.</summary>
        public static bool BlockedForTests { get; set; }

        public bool IsAlive()
        {
            try
            {
                if (!Mutex.TryOpenExisting(RunnerChannel.LockName, MutexRights.Synchronize, out var existing)) return false;
                existing.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                // A runner started with more rights exists; it just cannot be opened from here.
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("runner lock not readable", ex);
                return false;
            }
        }

        public bool Start()
        {
            if (BlockedForTests) throw new InvalidOperationException("The runner is blocked in tests.");
            try
            {
                var psi = new ProcessStartInfo(Assembly.GetEntryAssembly().Location, RunnerChannel.Argument)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
                };
                using (var process = Process.Start(psi))
                {
                    // The runner has taken its lock once it is waiting for the target; the window can then close at any time.
                    var giveUp = DateTime.UtcNow + StartTimeout;
                    while (DateTime.UtcNow < giveUp)
                    {
                        if (IsAlive()) return true;
                        if (process.WaitForExit(15)) break;
                    }
                    Log.Write("runner did not take its lock" + (process.HasExited ? ", exit code " + process.ExitCode : ""));
                    return IsAlive();
                }
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
            {
                Log.Write("runner start failed", ex);
                return false;
            }
        }

        public bool Cancel()
        {
            if (BlockedForTests) throw new InvalidOperationException("The runner is blocked in tests.");
            try
            {
                if (!EventWaitHandle.TryOpenExisting(RunnerChannel.CancelName, EventWaitHandleRights.Modify, out var cancel))
                    return !IsAlive();
                using (cancel) cancel.Set();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("runner could not be cancelled", ex);
                return !IsAlive();
            }
        }
    }
}
