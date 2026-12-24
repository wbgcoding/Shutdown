using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Shutdown.Core
{
    public interface IShutdownRunner
    {
        /// <summary>Runs shutdown.exe with the given arguments and returns its exit code.</summary>
        int Run(string args);
    }

    /// <summary>
    /// Moves a pending shutdown or restart timer to a new time without aborting it first. An abort makes Windows
    /// show a "cancelled" notice, so a change of time would otherwise show two notices.
    /// </summary>
    public interface IShutdownOverride
    {
        /// <summary>Returns 0 when the new timer replaced the old one, else a Win32 error code.</summary>
        int Override(PowerAction action, int seconds, string comment);
    }

    /// <summary>Second way to stop a pending Windows timer, for when shutdown.exe fails or cannot be started.</summary>
    public interface IShutdownAbort
    {
        /// <summary>Returns 0 when a pending timer was stopped, 1116 when none was pending, else a Win32 error code.</summary>
        int AbortByApi();
    }

    public sealed class ShutdownRunner : IShutdownRunner, IShutdownOverride, IShutdownAbort
    {
        // Win32 codes shutdown.exe returns.
        public const int ErrorAccessDenied = 5;
        public const int ErrorNoShutdownInProgress = 1116;
        /// <summary>The app's own marker for a shutdown.exe that did not finish in time.</summary>
        public const int TimeoutCode = -1;

        static string ExePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");

        /// <summary>Set by the test suite so no test can ever shut the machine down.</summary>
        public static bool BlockedForTests { get; set; }

        public int Override(PowerAction action, int seconds, string comment)
        {
            if (BlockedForTests) throw new InvalidOperationException("Shutdown override is blocked in tests: " + action);
            if (Schedule.IsAppTimed(action)) throw new ArgumentException("Only shutdown and restart have a Windows timer.", nameof(action));
            return NativeShutdown.Override(action, seconds, Schedule.CleanComment(comment));
        }

        public int AbortByApi()
        {
            if (BlockedForTests) throw new InvalidOperationException("Shutdown abort is blocked in tests.");
            return NativeShutdown.Abort();
        }

        public int Run(string args)
        {
            if (BlockedForTests) throw new InvalidOperationException("shutdown.exe is blocked in tests: " + args);
            var psi = new ProcessStartInfo(ExePath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            try
            {
                using (var p = Process.Start(psi))
                {
                    // It answers within a fraction of a second; a click that comes meanwhile waits for it, so keep it short.
                    if (!p.WaitForExit(5000))
                    {
                        // A hung shutdown.exe must not linger and act later.
                        try { p.Kill(); } catch (Exception) { }
                        return TimeoutCode;
                    }
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                throw new RunnerException(ExePath, ex);
            }
        }
    }

    internal static class NativeShutdown
    {
        // Both force flags, as shutdown.exe /f: without FORCE_SELF the own session closes interactively and an
        // unsaved document stops a moved shutdown.
        const uint ShutdownForceOthers = 0x1;
        const uint ShutdownForceSelf = 0x2;
        const uint ShutdownRestart = 0x4;
        const uint ShutdownPowerOff = 0x8;
        // Lets a new call replace a pending timer; without it Windows answers ERROR_SHUTDOWN_IS_SCHEDULED (1190).
        const uint ShutdownGraceOverride = 0x20;
        // SHTDN_REASON_FLAG_PLANNED | SHTDN_REASON_MAJOR_OTHER, as logged for a planned shutdown.
        const uint ReasonPlannedOther = 0x80000000;

        const uint TokenAdjustPrivileges = 0x20;
        const uint TokenQuery = 0x8;
        const uint SePrivilegeEnabled = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        struct Luid { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint InitiateShutdownW(string machine, string message, uint gracePeriod, uint flags, uint reason);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool LookupPrivilegeValueW(string system, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        public static int Override(PowerAction action, int seconds, string comment)
        {
            EnableShutdownPrivilege();
            return (int)InitiateShutdownW(null, comment, (uint)seconds, OverrideFlags(action), ReasonPlannedOther);
        }

        internal static uint OverrideFlags(PowerAction action) =>
            ShutdownForceOthers | ShutdownForceSelf | ShutdownGraceOverride | (action == PowerAction.Restart ? ShutdownRestart : ShutdownPowerOff);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool AbortSystemShutdownW(string machine);

        public static int Abort()
        {
            EnableShutdownPrivilege();
            return AbortSystemShutdownW(null) ? 0 : Marshal.GetLastWin32Error();
        }

        // shutdown.exe enables the privilege for itself; a direct call has to do the same. Standard users hold it.
        static void EnableShutdownPrivilege()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out IntPtr token)) return;
            try
            {
                if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out Luid luid)) return;
                var state = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SePrivilegeEnabled };
                AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(token); }
        }
    }

    public sealed class RunnerException : Exception
    {
        public RunnerException(string path, Exception inner) : base(path + ": " + inner.Message, inner) { }
    }
}
