using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Shutdown.Core
{
    /// <summary>
    /// Starts the hidden runner process outside the job object the window may run in. A launcher that puts its
    /// children into a job (a terminal, an IDE, a script host) ends every process in it when it closes, which would
    /// silently take the waiting runner, and with it the schedule, along long after the window is gone.
    /// </summary>
    internal sealed class RunnerProcess : IDisposable
    {
        const uint CreateNoWindow = 0x08000000;
        const uint CreateBreakawayFromJob = 0x01000000;
        const uint CreateUnicodeEnvironment = 0x00000400;
        const uint WaitObject0 = 0;
        const uint StillActive = 259;
        const int ErrorAccessDenied = 5;

        readonly SafeWaitHandle _process;

        RunnerProcess(SafeWaitHandle process) { _process = process; }

        /// <summary>The flags used for a start; the second try drops the breakaway a job may forbid.</summary>
        internal static uint Flags(bool breakaway) => CreateNoWindow | CreateUnicodeEnvironment | (breakaway ? CreateBreakawayFromJob : 0);

        /// <summary>Starts exe with the runner argument; throws Win32Exception when Windows refuses both ways.</summary>
        public static RunnerProcess Start(string exe, string workingDirectory)
        {
            if (RunnerControl.BlockedForTests) throw new InvalidOperationException("The runner is blocked in tests.");
            return Launch("\"" + exe + "\" " + RunnerChannel.Argument, workingDirectory);
        }

        /// <summary>Starts a hidden process from a full command line, outside the current job where allowed.</summary>
        internal static RunnerProcess Launch(string command, string workingDirectory)
        {
            if (TryCreate(command, workingDirectory, Flags(true), out var handle, out int error)) return new RunnerProcess(handle);
            // A job without the breakaway right refuses the flag; the runner then lives as long as that job.
            if (error != ErrorAccessDenied || !TryCreate(command, workingDirectory, Flags(false), out handle, out error))
                throw new Win32Exception(error);
            Log.Write("runner started inside the launcher's job");
            return new RunnerProcess(handle);
        }

        static bool TryCreate(string command, string workingDirectory, uint flags, out SafeWaitHandle process, out int error)
        {
            var startup = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfo)) };
            // CreateProcess may write into the command line buffer.
            var line = new StringBuilder(command);
            if (!CreateProcess(null, line, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, workingDirectory, ref startup, out var info))
            {
                error = Marshal.GetLastWin32Error();
                process = null;
                return false;
            }
            CloseHandle(info.hThread);
            process = new SafeWaitHandle(info.hProcess, true);
            error = 0;
            return true;
        }

        /// <summary>True once the process has ended; waits up to ms milliseconds.</summary>
        public bool WaitForExit(int ms) => WaitForSingleObject(_process, (uint)ms) == WaitObject0;

        public bool HasExited => WaitForExit(0);

        public int ExitCode => GetExitCodeProcess(_process, out uint code) && code != StillActive ? (int)code : -1;

        /// <summary>True when the process belongs to a job object (the tests check the breakaway with it).</summary>
        internal bool InJob => IsProcessInJob(_process, IntPtr.Zero, out bool result) && result;

        public void Dispose() => _process.Dispose();

        [DllImport("kernel32.dll")]
        static extern bool IsProcessInJob(SafeWaitHandle process, IntPtr job, out bool result);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string currentDirectory,
            ref StartupInfo startup, out ProcessInformation info);

        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(SafeWaitHandle handle, uint ms);

        [DllImport("kernel32.dll")]
        static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint code);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
    }
}
