using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        const string AbortFailedKey = "ErrAbortFailed";

        /// <summary>Rounds of stopping the Windows timer; each round after a stop checks that none is left.</summary>
        const int AbortRounds = 3;

        /// <summary>How long a signalled runner gets to end on its own before its process is ended.</summary>
        internal static TimeSpan RunnerExitWait = TimeSpan.FromSeconds(3);

        static readonly TimeSpan RunnerKillWait = TimeSpan.FromSeconds(2);

        void OnAbort(object sender, RoutedEventArgs e) => AbortSchedule();

        void OnRetryAbort(object sender, RoutedEventArgs e) => AbortSchedule();

        /// <summary>
        /// Cancels whatever this app may have scheduled: the Windows timer and the background runner, both every time,
        /// so no hidden timer survives a schedule the window lost track of. Each part is checked afterwards; anything
        /// that may still run keeps its card and shows an error with the failed step, its code and a retry.
        /// Success needs no message: the pending card disappearing says it.
        /// </summary>
        void AbortSchedule()
        {
            HideMessage();
            var was = _pending;
            ClearPending(persist: false);
            // The runner ignores a cancel signal while its schedule is still saved, so the settings go first.
            bool saved = PersistRetry();
            if (!saved) Log.Write("abort: settings not saved");

            var failed = new List<string>();
            // Still saved, the schedule would come back with the next window, which restarts its runner.
            if (!saved) failed.Add(SettingsStore.FileName + ": " + Loc.I["NotSaved"]);
            bool timerStopped = StopWindowsTimer(out string timerDetail);
            if (!timerStopped) failed.Add(timerDetail);
            bool runnerStopped = StopRunnerFully(saved, out string runnerDetail);
            if (!runnerStopped) failed.Add(runnerDetail);

            if (failed.Count > 0)
            {
                // The part that may still run keeps its card, so it stays visible and can be cancelled again.
                if (was != null && (was.AppTimed ? !runnerStopped : !timerStopped))
                {
                    _pending = was;
                    StoredSchedule.Store(_settings, was.Action, was.Due, BootMarker());
                    Persist();
                }
                string detail = string.Join(Environment.NewLine, failed);
                Log.Write("abort failed: " + detail.Replace(Environment.NewLine, "; "));
                ShowError(AbortFailedKey, detail, true);
            }
            UpdateUi();
        }

        /// <summary>Saves the settings, trying again briefly when the file is busy (a virus scanner, a backup).</summary>
        bool PersistRetry()
        {
            for (int attempt = 0; ; attempt++)
            {
                if (Persist()) return true;
                if (attempt == 2) return false;
                Thread.Sleep(100);
            }
        }

        /// <summary>
        /// Stops a pending Windows timer and checks that none is left: shutdown.exe first, the API when that fails.
        /// True once Windows reports that nothing is pending.
        /// </summary>
        bool StopWindowsTimer(out string detail)
        {
            detail = null;
            string way = null;
            int code = 0;
            for (int round = 0; round < AbortRounds; round++)
            {
                way = "shutdown " + Schedule.AbortArgs;
                bool ran = TryRunQuiet(Schedule.AbortArgs, out code);
                if (!ran || !AbortSucceeded(code))
                {
                    way = "AbortSystemShutdown";
                    code = AbortByApi(code);
                }
                if (code == ShutdownRunner.ErrorNoShutdownInProgress) return true;
                // 0: a timer was stopped; the next round checks that no other one is left.
            }
            detail = way + ": " + Loc.I.F("ExitCodeFmt", code);
            return false;
        }

        bool TryRunQuiet(string args, out int code)
        {
            code = 0;
            try
            {
                code = _runner.Run(args);
                Log.Write("shutdown " + args + " -> " + code);
                return true;
            }
            catch (RunnerException ex)
            {
                Log.Write("shutdown start failed", ex);
                return false;
            }
        }

        int AbortByApi(int before)
        {
            if (!(_runner is IShutdownAbort api)) return before;
            try
            {
                int code = api.AbortByApi();
                Log.Write("AbortSystemShutdown -> " + code);
                return code;
            }
            catch (Exception ex) when (!(ex is InvalidOperationException) || !ShutdownRunner.BlockedForTests)
            {
                Log.Write("AbortSystemShutdown failed", ex);
                return before;
            }
        }

        /// <summary>
        /// Stops the runner process and checks that it is gone: the cancel signal first, then ending its process.
        /// saved: the settings no longer hold its schedule; otherwise it would ignore the signal.
        /// </summary>
        bool StopRunnerFully(bool saved, out string detail)
        {
            detail = null;
            if (!_control.IsAlive()) return true;
            if (saved)
            {
                Log.Write("runner: cancel sent");
                bool signalled;
                try { signalled = _control.Cancel(); }
                catch (InvalidOperationException ex) { Log.Write("runner stop failed", ex); signalled = false; }
                if (signalled && _control.WaitGone(RunnerExitWait)) return true;
            }

            Log.Write("runner: still running, ending its process");
            int code;
            try { code = _control.End(); }
            catch (InvalidOperationException ex) { Log.Write("runner end failed", ex); code = RunnerControl.ErrorStillRunning; }
            if (code == 0 || _control.WaitGone(RunnerKillWait)) return true;
            detail = "Shutdown.exe " + RunnerChannel.Argument + ": " + Loc.I.F("ExitCodeFmt", code);
            return false;
        }

        /// <summary>Stops the runner of a schedule the settings no longer hold. Shows an error when it keeps running.</summary>
        void StopRunner()
        {
            if (!StopRunnerFully(true, out string detail)) ShowError("ErrRunnerStop", detail, true);
        }
    }
}
