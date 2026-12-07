using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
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

        /// <summary>Waits until no runner holds the lock any more; false when one is still there after the timeout.</summary>
        bool WaitGone(TimeSpan timeout);

        /// <summary>
        /// Ends every runner process of this app in this session, for a runner that ignored the cancel signal.
        /// Returns 0 when none is left running, else the Win32 error of the last failed attempt.
        /// </summary>
        int End();
    }

    /// <summary>The names that tie the window and the runner process together.</summary>
    internal static class RunnerChannel
    {
        public const string Argument = "--runner";
        public const string LockName = @"Local\BGCoding.Shutdown.Runner";
        public const string CancelName = @"Local\BGCoding.Shutdown.Runner.Cancel";
        /// <summary>Owned by the open window; released on a clean exit, abandoned when the window is killed.</summary>
        public const string WindowLockName = @"Local\BGCoding.Shutdown.Window";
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
                // Unknown counts as alive: a cancel then makes sure, and no second runner starts beside it.
                Log.Write("runner lock not readable", ex);
                return true;
            }
        }

        public bool Start()
        {
            if (BlockedForTests) throw new InvalidOperationException("The runner is blocked in tests.");
            try
            {
                using (var process = RunnerProcess.Start(Assembly.GetEntryAssembly().Location,
                    Environment.GetFolderPath(Environment.SpecialFolder.System)))
                {
                    // The runner has taken its lock once it is waiting for the target; the window can then close at any time.
                    // A stopwatch, so a clock set meanwhile neither ends the wait early nor stretches it.
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while (waited.Elapsed < StartTimeout)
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

        public bool WaitGone(TimeSpan timeout)
        {
            // A clock change must not stretch or cut the wait.
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (IsAlive())
            {
                if (waited.Elapsed >= timeout) return false;
                Thread.Sleep(30);
            }
            return true;
        }

        public int End()
        {
            if (BlockedForTests) throw new InvalidOperationException("The runner is blocked in tests.");
            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            int error = 0;
            try
            {
                using (var search = new ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine, ExecutablePath FROM Win32_Process WHERE CommandLine LIKE '%" + RunnerChannel.Argument + "%'"))
                using (var found = search.Get())
                {
                    foreach (ManagementObject item in found)
                    {
                        using (item)
                        {
                            int id = Convert.ToInt32(item["ProcessId"]);
                            string path = item["ExecutablePath"] as string;
                            string command = item["CommandLine"] as string ?? "";
                            if (!command.TrimEnd().EndsWith(RunnerChannel.Argument, StringComparison.Ordinal) || !IsThisApp(path)) continue;
                            error = Kill(id, session, error);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is ManagementException || ex is COMException || ex is UnauthorizedAccessException)
            {
                Log.Write("runner processes could not be listed", ex);
                error = ex is ManagementException m ? (int)m.ErrorCode : ex.HResult;
            }
            return IsAlive() ? (error != 0 ? error : ErrorStillRunning) : 0;
        }

        /// <summary>The app's own marker: a runner still holds the lock but no process of it could be ended.</summary>
        public const int ErrorStillRunning = -2;

        // Another app may also take a "--runner" argument; only copies of this app are ended, whatever their file name.
        static bool IsThisApp(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                return info.ProductName == Loc.ProductName && info.CompanyName == "BGCoding";
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { return false; }
        }

        static int Kill(int id, int session, int error)
        {
            try
            {
                using (var process = Process.GetProcessById(id))
                {
                    if (process.SessionId != session) return error;
                    process.Kill();
                    process.WaitForExit(2000);
                    Log.Write("runner: ended process " + id);
                    return error;
                }
            }
            catch (ArgumentException) { return error; } // already gone
            catch (Win32Exception ex)
            {
                Log.Write("runner: process " + id + " could not be ended", ex);
                return ex.NativeErrorCode;
            }
            catch (InvalidOperationException) { return error; } // exited meanwhile
        }
    }
}
