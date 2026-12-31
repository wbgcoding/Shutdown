using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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

        /// <summary>A cancel that takes longer than this leaves a line with the time per part.</summary>
        const long SlowAbortMs = 250;

        static string FileNotSaved => SettingsStore.FileName + ": " + Loc.I["NotSaved"];

        void OnAbort(object sender, RoutedEventArgs e) => Hand(null, AbortSchedule);

        void OnRetryAbort(object sender, RoutedEventArgs e)
        {
            // After a start that failed, "Try again" must not look as if that start had now worked.
            bool afterStart = _msgKey != AbortFailedKey && _msgKey != "MsgRunnerGone";
            Hand(null, async () =>
            {
                await AbortSchedule();
                if (afterStart && _msgKind == MessageKind.None) ShowInfo("MsgOldCancelled");
            });
        }

        /// <summary>
        /// Cancel from the command line or the taskbar: runs even without a card, since a timer the window lost track
        /// of must stop too. Says so when nothing was scheduled at all.
        /// </summary>
        void AbortFromCommand() => Hand(null, async () =>
        {
            if (!await AbortSchedule()) ShowInfo("NothingScheduled");
        });

        /// <summary>
        /// Cancels whatever this app may have scheduled: the Windows timer and the background runner, both every time,
        /// so no hidden timer survives a schedule the window lost track of. Each part is checked afterwards; anything
        /// that may still run keeps its card and shows an error with the failed step, its code and a retry.
        /// Success needs no message: the pending card disappearing says it.
        /// Returns false only when nothing was scheduled: no card, no Windows timer and no runner.
        /// </summary>
        async Task<bool> AbortSchedule()
        {
            HideMessage();
            var was = _pending;
            // A +/- not handed over yet: if the timer cannot be stopped, the card shows what Windows or the runner holds.
            var handed = _handed;
            // Only a schedule that reached the settings file can come back from it.
            bool inFile = _fileAction != null;
            ClearPending(persist: false);
            // The runner ignores a cancel signal while its schedule is still saved, so the settings go first.
            bool saved = await PersistAway(3);
            if (!saved) Log.Write("abort: settings not saved");

            var failed = new List<string>();
            // Still saved, the schedule would come back with the next window, which restarts its runner.
            if (!saved && inFile) failed.Add(FileNotSaved);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (timerStopped, timerDetail, timerFound) = await WorkLane.Slow(() =>
                (StopWindowsTimer(out string why, out bool found), why, found));
            if (!timerStopped) failed.Add(timerDetail);
            long timerMs = watch.ElapsedMilliseconds;
            var (runnerFound, runnerStopped, runnerDetail) = await WorkLane.Slow(() =>
                (_control.IsAlive(), StopRunnerFully(saved, out string why), why));
            if (!runnerStopped) failed.Add(runnerDetail);
            if (watch.ElapsedMilliseconds > SlowAbortMs)
                Log.Write("slow abort " + watch.ElapsedMilliseconds + " ms: timer " + timerMs + " ms, runner " + (watch.ElapsedMilliseconds - timerMs) + " ms");

            if (failed.Count > 0)
            {
                // The part that may still run keeps its card, so it stays visible and can be cancelled again. A
                // schedule the settings still hold counts as running: the next window would carry it on.
                if (was != null && ((!saved && inFile) || (was.AppTimed ? !runnerStopped : !timerStopped)))
                {
                    // Saved again, so the card stays true: a runner that would not stop carries out what it shows.
                    _pending = was;
                    if (handed != null) Revert(was, handed);
                    StoredSchedule.Store(_settings, was.Action, was.Due, await WorkLane.Slow(() => BootMarker()));
                    await PersistAway();
                }
                string detail = string.Join(Environment.NewLine, failed);
                Log.Write("abort failed: " + detail.Replace(Environment.NewLine, "; "));
                ShowError(AbortFailedKey, detail, true);
            }
            UpdateUi();
            return was != null || timerFound || runnerFound || failed.Count > 0;
        }

        /// <summary>
        /// Stops a pending Windows timer and checks that none is left: shutdown.exe first, the API when that fails.
        /// True once Windows reports that nothing is pending; found: a timer was pending at first.
        /// </summary>
        bool StopWindowsTimer(out string detail, out bool found)
        {
            detail = null;
            found = false;
            string way = null;
            int code = 0;
            for (int round = 0; round < AbortRounds; round++)
            {
                way = "shutdown " + Schedule.AbortArgs;
                bool ran = TryRunQuiet(Schedule.AbortArgs, out code);
                if (!ran || !AbortSucceeded(code))
                {
                    if (_runner is IShutdownAbort)
                    {
                        way = "AbortSystemShutdown";
                        code = AbortByApi(ran ? code : RunnerControl.ErrorStillRunning);
                    }
                    else if (!ran) code = RunnerControl.ErrorStillRunning;
                }
                if (code == ShutdownRunner.ErrorNoShutdownInProgress) return true;
                // 0: a timer was stopped; the next round checks that no other one is left. A failed round says
                // nothing about whether one was pending.
                if (code == 0) found = true;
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
            var api = (IShutdownAbort)_runner;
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

        /// <summary>
        /// Stops the runner of a schedule the settings no longer hold (saved: that change reached the file). Shows an
        /// error and returns false when it keeps running.
        /// </summary>
        async Task<bool> StopRunner(bool saved = true)
        {
            var (stopped, detail) = await WorkLane.Slow(() => (StopRunnerFully(saved, out string why), why));
            if (stopped) return true;
            ShowError("ErrRunnerStop", detail, true);
            return false;
        }
    }
}
