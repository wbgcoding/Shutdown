using System;
using System.Threading;

namespace Shutdown.Core
{
    /// <summary>The hidden background process (Shutdown.exe --runner): no window, no console, no UI library.</summary>
    internal static class RunnerEntry
    {
        // A runner that was just cancelled can still be closing its lock; the new one waits for it this long.
        static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);

        const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;

        public static int Run()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Write("runner: unhandled", a.ExceptionObject as Exception);
            try
            {
                // The cancel event first, so a cancel signal sent while this process starts up is not lost.
                using (var cancel = new EventWaitHandle(false, EventResetMode.ManualReset, RunnerChannel.CancelName))
                using (var gate = new Mutex(false, RunnerChannel.LockName))
                {
                    if (!TryOwn(gate)) { Log.Write("runner: another runner holds the lock"); return 0; }
                    try
                    {
                        // A signal sent before the lock was ours was meant for the runner before this one.
                        cancel.Reset();
                        Log.Write("runner: started");
                        var outcome = Create(cancel).Run();
                        Log.Write("runner: " + outcome);
                        return 0;
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                Log.Write("runner failed", ex);
                return 1;
            }
        }

        internal static ScheduleRunner Create(EventWaitHandle cancel) => new ScheduleRunner(
            LoadSchedule, SystemUptime.Now,
            wait => cancel.WaitOne(wait),
            () => cancel.Reset(),
            // SetThreadExecutionState belongs to the thread that calls it, so Run must stay on this thread.
            on => SetThreadExecutionState(on ? EsContinuous | EsSystemRequired : EsContinuous),
            new ShutdownRunner(), new SuspendRunner(), what => Log.Write("runner: " + what));

        static bool TryOwn(Mutex gate)
        {
            try { return gate.WaitOne(LockWait); }
            catch (AbandonedMutexException) { return true; }
        }

        // The window replaces the file while it saves; a read that hits that moment is repeated.
        static StoredSchedule LoadSchedule()
        {
            for (int attempt = 0; ; attempt++)
            {
                var store = SettingsStore.Default();
                var settings = store.Load();
                if (!store.KeepFile || attempt >= 5) return StoredSchedule.Read(settings, BootInfo.ReadMarker);
                Thread.Sleep(100);
            }
        }
    }
}
