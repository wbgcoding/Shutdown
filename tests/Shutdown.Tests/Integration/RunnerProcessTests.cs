using System;
using System.Runtime.InteropServices;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Integration")]
    public class RunnerProcessTests
    {
        static string Cmd => Environment.GetFolderPath(Environment.SpecialFolder.System) + @"\cmd.exe";

        [Fact]
        public void Launch_runs_hidden_and_reports_the_exit_code()
        {
            using var process = RunnerProcess.Launch("\"" + Cmd + "\" /c exit 7", Environment.GetFolderPath(Environment.SpecialFolder.System));
            Assert.True(process.WaitForExit(10000), "the process did not end");
            Assert.True(process.HasExited);
            Assert.Equal(7, process.ExitCode);
        }

        [Fact]
        public void Launch_leaves_a_job_that_allows_it()
        {
            // The window may run inside a launcher's job; the runner must not end when that job is closed. A job that
            // forbids leaving it still gets a runner, which then stays inside.
            bool? allows = CurrentJobAllowsBreakaway(out bool inJob);
            Assert.True(allows != null, "the job limits are not readable, so nothing below would be checked");
            using var process = RunnerProcess.Launch("\"" + Cmd + "\" /c ping -n 3 127.0.0.1 >nul", Environment.GetFolderPath(Environment.SpecialFolder.System));
            try
            {
                if (!inJob || allows == true) Assert.False(process.InJob, "the child stayed in the test host's job");
                else if (allows == false) Assert.True(process.InJob, "the fallback start should stay in the job");
            }
            finally { process.WaitForExit(10000); }
        }

        [Fact]
        public void Start_is_blocked_in_tests()
        {
            Assert.Throws<InvalidOperationException>(() => RunnerProcess.Start(Cmd, null));
        }

        // No job at all counts as allowed: the child then has none either. Null: the job's limits are not readable.
        static bool? CurrentJobAllowsBreakaway(out bool inJob)
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            IsProcessInJob(self.Handle, IntPtr.Zero, out inJob);
            if (!inJob) return true;
            var info = Marshal.AllocHGlobal(144);
            try
            {
                if (!QueryInformationJobObject(IntPtr.Zero, 9, info, IntPtr.Size == 8 ? 144 : 112, IntPtr.Zero)) return null;
                int flags = Marshal.ReadInt32(info, 16);
                return (flags & 0x800) != 0;
            }
            finally { Marshal.FreeHGlobal(info); }
        }

        [DllImport("kernel32.dll")]
        static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

        [DllImport("kernel32.dll")]
        static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, int length, IntPtr returned);
    }
}
