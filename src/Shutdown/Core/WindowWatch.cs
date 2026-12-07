using System;
using System.Security.AccessControl;
using System.Threading;

namespace Shutdown.Core
{
    /// <summary>How the window let go of its lock.</summary>
    internal enum WindowEnd
    {
        /// <summary>The window released it: a normal exit.</summary>
        Clean,
        /// <summary>The window's process died holding it (Windows reports the lock as abandoned).</summary>
        Killed
    }

    /// <summary>An opened window lock. It is never held: a wait that gets it lets go at once.</summary>
    internal interface IWindowLock : IDisposable
    {
        /// <summary>Waits up to the given time for the lock; null while a window still owns it. Always on the same thread.</summary>
        WindowEnd? Wait(TimeSpan timeout);
    }

    /// <summary>The window lock as a named mutex of this session.</summary>
    internal sealed class MutexWindowLock : IWindowLock
    {
        readonly Mutex _mutex;

        MutexWindowLock(Mutex mutex) { _mutex = mutex; }

        /// <summary>Opens the lock; null while no window exists (or one runs with more rights and cannot be watched).</summary>
        public static IWindowLock Open() => Open(RunnerChannel.WindowLockName);

        internal static IWindowLock Open(string name)
        {
            try
            {
                if (!Mutex.TryOpenExisting(name, MutexRights.Synchronize | MutexRights.Modify, out var mutex)) return null;
                return new MutexWindowLock(mutex);
            }
            catch (UnauthorizedAccessException) { return null; }
        }

        public WindowEnd? Wait(TimeSpan timeout)
        {
            bool abandoned = false;
            try
            {
                if (!_mutex.WaitOne(timeout)) return null;
            }
            catch (AbandonedMutexException) { abandoned = true; }
            // Owned now, either way: let go at once, a window starting up waits for it.
            _mutex.ReleaseMutex();
            return abandoned ? WindowEnd.Killed : WindowEnd.Clean;
        }

        public void Dispose() => _mutex.Dispose();
    }

    /// <summary>
    /// Watches the window's lock from the background runner and tells when the window was killed. While a window runs,
    /// the watch waits on its lock; a clean exit releases it, a killed process leaves it abandoned.
    /// </summary>
    internal sealed class WindowWatch
    {
        public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        readonly Func<IWindowLock> _open;
        readonly Func<TimeSpan, bool> _pause;
        readonly Action _killed;
        readonly Action _present;

        /// <param name="open">Opens the lock; null while there is no window.</param>
        /// <param name="pause">Waits up to the given time; true when the watch must end.</param>
        /// <param name="killed">A window was killed (once per window).</param>
        /// <param name="present">A window owns the lock (every time one is found).</param>
        public WindowWatch(Func<IWindowLock> open, Func<TimeSpan, bool> pause, Action killed, Action present)
        {
            _open = open;
            _pause = pause;
            _killed = killed;
            _present = present;
        }

        /// <summary>Runs on its own thread until the pause says stop.</summary>
        public void Run()
        {
            while (true)
            {
                if (WatchOne()) return;
                if (Stopped(PollInterval)) return;
            }
        }

        // The runner may dispose its stop signal while a watch still sits in a wait of the lock: that is the end too.
        bool Stopped(TimeSpan wait)
        {
            try { return _pause(wait); }
            catch (ObjectDisposedException) { return true; }
        }

        // True when the watch was told to end meanwhile.
        bool WatchOne()
        {
            IWindowLock window;
            try { window = _open(); }
            catch (Exception ex) { Log.Write("runner: window lock not readable", ex); return false; }
            if (window == null) return false;
            using (window)
            {
                try
                {
                    var end = window.Wait(TimeSpan.Zero);
                    if (end == null)
                    {
                        _present();
                        while ((end = window.Wait(PollInterval)) == null)
                            if (Stopped(TimeSpan.Zero)) return true;
                    }
                    if (end == WindowEnd.Killed) _killed();
                }
                catch (Exception ex)
                {
                    // The watch must never take the runner down with it: the schedule matters more than the notice.
                    Log.Write("runner: window watch failed", ex);
                }
            }
            return false;
        }
    }
}
