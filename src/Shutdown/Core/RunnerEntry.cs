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
                        var outcome = RunWithNotice(cancel);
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

        // The run itself stays on this thread; the window watch and the notification's buttons use others.
        static RunnerOutcome RunWithNotice(EventWaitHandle cancel)
        {
            RunnerNotice notice = null;
            var runner = Create(cancel, () => notice?.Stop());
            using (var stop = new ManualResetEvent(false))
            {
                notice = StartNotice(
                    () => new RunnerNotice(new Toast(), () => ScheduleToShow(LoadSchedule, () => runner.Pending), SystemUptime.Now, LocalNow,
                        NoticeTextsFromSettings, runner.CancelFromNotification, OpenWindow, what => Log.Write("runner: " + what)),
                    n => new WindowWatch(MutexWindowLock.Open, wait => stop.WaitOne(wait), n.WindowKilled, n.WindowPresent).Run);
                try { return runner.Run(); }
                finally
                {
                    notice?.Stop();
                    stop.Set();
                }
            }
        }

        // This process outlives a change of the Windows time zone, and .NET keeps the zone it read first.
        static DateTime LocalNow()
        {
            TimeZoneInfo.ClearCachedData();
            return DateTime.Now;
        }

        // The notification is a courtesy: when it or the watch cannot be set up, the run goes on without it, because
        // the hibernate or sleep must still happen. Null when unavailable.
        internal static RunnerNotice StartNotice(Func<RunnerNotice> createNotice, Func<RunnerNotice, Action> createWatch)
        {
            try
            {
                var notice = createNotice();
                var watch = createWatch(notice);
                new Thread(() => watch()) { IsBackground = true, Name = "window watch" }.Start();
                return notice;
            }
            catch (Exception ex)
            {
                Log.Write("runner: notice unavailable", ex);
                return null;
            }
        }

        internal static ScheduleRunner Create(EventWaitHandle cancel, Action settle = null) => new ScheduleRunner(
            LoadSchedule, SystemUptime.Now,
            wait => cancel.WaitOne(wait),
            () => cancel.Reset(),
            // SetThreadExecutionState belongs to the thread that calls it, so Run must stay on this thread.
            on => SetThreadExecutionState(on ? EsContinuous | EsSystemRequired : EsContinuous),
            new ShutdownRunner(), new SuspendRunner(), what => Log.Write("runner: " + what),
            schedule => ClearStored(SettingsStore.Default, BootInfo.ReadMarker, schedule), () => cancel.Set(), settle);

        // The notification speaks the language of the window: the setting, else the Windows display language.
        static NoticeTexts NoticeTextsFromSettings(StoredSchedule schedule, DateTime target, DateTime now)
        {
            Loc.I.Apply(SettingsStore.LoadSettled(SettingsStore.Default, out _).Language);
            return NoticeTexts.From(Loc.I, schedule.Action, target, now);
        }

        // The window is gone, so the runner drops its own schedule after the notification's cancel. The file is read
        // again first, and before every further try: a copy loaded earlier would write back whatever the window changed
        // since. A virus scanner or a backup can hold the file for a moment, so one failed save is not the end.
        internal static bool ClearStored(Func<SettingsStore> open, Func<string> bootMarker, StoredSchedule expected)
        {
            for (int attempt = 1; ; attempt++)
            {
                var settings = SettingsStore.LoadSettled(open, out var store);
                var saved = StoredSchedule.Read(settings, bootMarker);
                if (saved == null || saved.Action != expected.Action || saved.Due != expected.Due) return false;
                settings.ClearPending();
                if (store.Save(settings)) return true;
                if (store.KeepFile || attempt >= 3) return false;
                Thread.Sleep(100);
            }
        }

        // The window can postpone a pending schedule without telling the runner, so the notification reports what is
        // saved now; the runner's own schedule only stands in when nothing readable is saved.
        internal static StoredSchedule ScheduleToShow(Func<StoredSchedule> load, Func<StoredSchedule> running)
        {
            try
            {
                var saved = load();
                if (saved != null && Schedule.IsAppTimed(saved.Action)) return saved;
            }
            catch (Exception) { }
            return running();
        }

        // A normal start without arguments: the window opens, or an open one comes to the front.
        static void OpenWindow()
        {
            string exe = System.Reflection.Assembly.GetEntryAssembly().Location;
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System)
            })) { }
        }

        static bool TryOwn(Mutex gate)
        {
            try { return gate.WaitOne(LockWait); }
            catch (AbandonedMutexException) { return true; }
        }

        // The window replaces the file while it saves; a read that hits that moment is repeated. A file that stays
        // unreadable is told apart from one without a schedule: the runner must not take it for a cancel.
        static StoredSchedule LoadSchedule()
        {
            var settings = SettingsStore.LoadSettled(SettingsStore.Default, out var store);
            if (store.ReadFailed) throw new SettingsUnreadableException();
            return StoredSchedule.Read(settings, BootInfo.ReadMarker);
        }
    }
}
