using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;

// The portable exe often sits in Downloads: native DLLs load from System32 only, never from beside the exe.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace Shutdown
{
    public partial class App : Application
    {
        const string MutexName = @"Local\BGCoding.Shutdown.Instance";
        const string ActivateName = @"Local\BGCoding.Shutdown.Activate";

        const string AckName = @"Local\BGCoding.Shutdown.Activated";
        const string QuitName = @"Local\BGCoding.Shutdown.Quit";
        const string InfoName = @"Local\BGCoding.Shutdown.Build";
        const string CommandName = @"Local\BGCoding.Shutdown.Command";
        const string RequestName = @"Local\BGCoding.Shutdown.Request";
        const int MailboxBusyExitCode = 2;
        const int CommandNotDeliveredExitCode = 3;
        static readonly TimeSpan AckTimeout = TimeSpan.FromMilliseconds(400);
        static readonly TimeSpan RetryWait = TimeSpan.FromMilliseconds(200);
        static readonly TimeSpan ClaimTimeout = TimeSpan.FromSeconds(5);
        static readonly TimeSpan CloseMargin = TimeSpan.FromSeconds(1.5);

        static readonly TimeSpan WindowLockWait = TimeSpan.FromSeconds(2);

        Mutex _mutex;
        Mutex _windowLock;
        EventWaitHandle _activate;
        EventWaitHandle _ack;
        EventWaitHandle _quit;
        MemoryMappedFile _info;
        MemoryMappedFile _commands;
        readonly ManualResetEvent _stopListening = new ManualResetEvent(false);

        // Lets the running instance take the foreground: Windows only allows it when the process that the
        // user just started hands its right on, otherwise the window only flashes in the taskbar.
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int processId);
        const int AsfwAny = -1;
        bool _owned;

        /// <summary>Set by the window tests: only the resources are wanted, no window, settings or instance lock.</summary>
        internal bool HostedByTests { get; set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            if (HostedByTests) { base.OnStartup(e); return; }
            var trace = new StartTrace();

            DispatcherUnhandledException += OnDispatcherError;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Write("unhandled", a.ExceptionObject as Exception);
            // First, so every message from here on, even an early error, is in the user's language.
            Loc.I.Apply("system");
            trace.Mark("language");

            if (ClaimSingleInstance(e.Args) is int exitCode)
            {
                Shutdown(e.Args.Length == 0 ? 0 : exitCode);
                return;
            }

            trace.Mark("instance");
            TakeWindowLock();
            var settings = SettingsStore.LoadSettled(SettingsStore.Default, out var store);
            trace.Mark("settings");
            // The settings file can override the Windows display language; the jump list titles follow it.
            Loc.I.Apply(settings.Language);
            RegisterJumpList(JumpListSetup.Prepare());
            Theme.Override = settings.Theme;
            Theme.Apply(Resources);
            trace.Mark("theme");

            base.OnStartup(e);
            var w = new MainWindow(store, settings, new ShutdownRunner());
            trace.Mark("window");
            MainWindow = w;
            w.Closed += (s, a) => ReleaseInstance();
            if (!SessionEnd.Watch(w.EndSession)) Log.Write("session end not watched, a stopped sign-out closes the window");
            w.Loaded += OnLoaded;
            w.ContentRendered += (s, a) => trace.Done("first frame");
            w.Show();

            void OnLoaded(object sender, RoutedEventArgs args)
            {
                w.Loaded -= OnLoaded;
                trace.Mark("loaded");
                new Thread(Listen) { IsBackground = true, Name = "activate" }.Start();
                if (e.Args.Length != 0) w.ApplyCommand(CommandLine.Parse(e.Args));
            }
        }

        /// <summary>On its own thread: the taskbar can take many seconds to answer, and the window must not wait for it.</summary>
        internal static Thread RegisterJumpList(Action register)
        {
            var thread = new Thread(() =>
            {
                try { register(); }
                catch (Exception ex) { Log.Write("jump list not registered", ex); }
            }) { IsBackground = true, Name = "jump list" };
            // The shell interfaces behind the jump list need a single-threaded apartment.
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread;
        }

        // A closing instance can still own the lock for a moment after its window is gone, so a quick
        // restart would only signal a process that is about to exit. The running instance acknowledges
        // each activation; without an acknowledgement the new start keeps trying to take the lock.
        // A null result means this instance owns the lock and should continue starting up.
        int? ClaimSingleInstance(string[] args)
        {
            try
            {
                _mutex = new Mutex(false, MutexName);
                _activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
                _ack = new EventWaitHandle(false, EventResetMode.AutoReset, AckName);
                _quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName);
                using (var request = new Mutex(false, RequestName))
                {
                    // Launchers share the inbox and the reply event.
                    if (!TryOwnMutex(request, ClaimTimeout))
                    {
                        Log.Write("instance request still in progress");
                        return MailboxBusyExitCode;
                    }
                    try { return ClaimOrNotify(args); }
                    finally { request.ReleaseMutex(); }
                }
            }
            catch (UnauthorizedAccessException)
            {
                // The running copy was started as administrator; a normal start may not even signal it.
                Log.Write("another instance runs elevated");
                MessageBox.Show(Loc.I["ElevatedRunning"], Loc.ProductName, MessageBoxButton.OK, MessageBoxImage.Information);
                return CommandNotDeliveredExitCode;
            }
        }

        int? ClaimOrNotify(string[] args)
        {
            var self = BuildId.Current();
            bool takeoverTried = false;
            // A stopwatch, so a clock set meanwhile neither ends the wait early nor stretches it.
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!TryOwnMutex(_mutex, TimeSpan.Zero))
            {
                var running = BuildId.ReadPublished(InfoName, out int runningPid);
                // Only the running instance gets the right; a release that published nothing gets it the old way.
                AllowSetForegroundWindow(runningPid > 0 ? runningPid : AsfwAny);
                if (!takeoverTried && running.HasValue && self.IsNewerThan(running.Value))
                {
                    takeoverTried = true;
                    var result = TakeOver();
                    if (result == Reply.Acquired) break;
                    if (result == Reply.Acknowledged && args.Length == 0) return 0;
                }

                _ack.Reset();
                var post = args.Length == 0 ? CommandInbox.PostResult.Unavailable : CommandInbox.Post(CommandName, args, _activate);
                if (post != CommandInbox.PostResult.Unavailable)
                {
                    var result = WaitForReply(_mutex, _ack, ClaimTimeout);
                    if (result == Reply.Acquired) break;
                    if (post == CommandInbox.PostResult.Busy)
                    {
                        Log.Write("command inbox busy, command not posted");
                        return MailboxBusyExitCode;
                    }
                    if (result == Reply.TimedOut)
                    {
                        CommandInbox.Withdraw(CommandName);
                        Log.Write("running instance did not acknowledge the command");
                        return CommandNotDeliveredExitCode;
                    }
                    return 0;
                }

                // An owner may still be creating its inbox. A build that published without one can still be activated.
                if (args.Length == 0 || running.HasValue || waited.Elapsed >= ClaimTimeout)
                {
                    _activate.Set();
                    if (_ack.WaitOne(AckTimeout))
                    {
                        // A start that only brings the running window forward; logged so a missing window can be traced.
                        Log.Write("handed over to the running window, pid " + runningPid);
                        return CommandNotDeliveredExitCode;
                    }
                }
                if (TryOwnMutex(_mutex, RetryWait)) break;
                if (waited.Elapsed > ClaimTimeout)
                {
                    Log.Write("running instance did not answer");
                    return CommandNotDeliveredExitCode;
                }
            }
            _activate.Reset();
            _quit.Reset();
            _owned = true;
            try { _commands = CommandInbox.Create(CommandName); }
            catch (Exception ex) { Log.Write("command inbox not created", ex); }
            try { _info = self.Publish(InfoName, System.Diagnostics.Process.GetCurrentProcess().Id); }
            catch (Exception ex) { Log.Write("build info not published", ex); }
            return null;
        }

        /// <summary>
        /// The window lock tells the background runner whether the window ended cleanly (released) or was killed
        /// (abandoned). Taken on the UI thread, which is also the thread that releases it.
        /// </summary>
        void TakeWindowLock()
        {
            Mutex gate = null;
            try
            {
                gate = new Mutex(false, RunnerChannel.WindowLockName);
                if (TryOwnMutex(gate, WindowLockWait)) { _windowLock = gate; return; }
                Log.Write("window lock busy");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is WaitHandleCannotBeOpenedException)
            {
                Log.Write("window lock not taken", ex);
            }
            gate?.Dispose();
        }

        /// <summary>
        /// Asks an older running build to close and waits for its lock. It declines (and comes to the front
        /// instead) while a schedule exists only in its window. In that case this start only activates it.
        /// </summary>
        Reply TakeOver()
        {
            _ack.Reset();
            _quit.Set();
            var result = WaitForReply(_mutex, _ack, ClaimTimeout);
            if (result == Reply.Acquired) return result;
            _quit.Reset();
            Log.Write(result == Reply.Acknowledged ? "running instance declined to close" : "running instance did not close");
            return result;
        }

        internal static Reply WaitForReply(Mutex mutex, EventWaitHandle ack, TimeSpan wait)
        {
            int index;
            try
            {
                index = WaitHandle.WaitAny(new WaitHandle[] { mutex, ack }, wait);
            }
            catch (AbandonedMutexException) { index = 0; }
            if (index == 1) return Reply.Acknowledged;
            if (index != 0) return Reply.TimedOut;

            // The owner can acknowledge and release before the sender wakes up.
            if (!ack.WaitOne(0)) return Reply.Acquired;
            mutex.ReleaseMutex();
            return Reply.Acknowledged;
        }

        internal enum Reply { Acquired, Acknowledged, TimedOut }

        static bool TryOwnMutex(Mutex mutex, TimeSpan wait)
        {
            try { return mutex.WaitOne(wait); }
            catch (AbandonedMutexException) { return true; }
        }

        void Listen()
        {
            var handles = new WaitHandle[] { _activate, _quit, _stopListening };
            int i, activating = 0;
            while ((i = WaitHandle.WaitAny(handles)) < 2)
            {
                bool quit = i == 1;
                // A busy window gets the same activation several times. One answer is enough: a second one would reach
                // the next sender, who would take it for the answer to its own request.
                if (!quit && Interlocked.Exchange(ref activating, 1) == 1) continue;
                var signalled = System.Diagnostics.Stopwatch.StartNew();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!quit) Volatile.Write(ref activating, 0);
                    if (!_owned || !(MainWindow is MainWindow w) || !w.IsLoaded) return;
                    // A newer build takes over unless a schedule exists only in this window (a failed save).
                    // A request that waited about as long as the newer build waits (a busy window) is stale: that build
                    // gives up soon, so closing now could leave no window at all. The margin covers closing the window.
                    bool Stale() => signalled.Elapsed > ClaimTimeout - CloseMargin;
                    if (quit && !Stale() && w.CloseForNewerBuild(Stale)) return;
                    var command = quit ? null : CommandInbox.Take(CommandName, _commands);
                    if (command != null)
                    {
                        // Applying the command can block longer than the sender waits for a reply.
                        _ack.Set();
                        w.ApplyCommand(command);
                    }
                    w.BringToFront();
                    // After this long the sender has given up, and the answer would reach the next one.
                    if (command == null && signalled.Elapsed <= ClaimTimeout) _ack.Set();
                }));
            }
        }

        /// <summary>Frees the instance lock as soon as the window is gone, before the process has finished exiting.</summary>
        void ReleaseInstance()
        {
            if (!_owned) return;
            _owned = false;
            _stopListening.Set();
            _commands?.Dispose();
            _commands = null;
            _info?.Dispose();
            _info = null;
            // The window lock goes first: a newer copy only gets the instance lock after it, and waits for this one.
            if (_windowLock != null)
            {
                try { _windowLock.ReleaseMutex(); } catch (ApplicationException) { }
                _windowLock.Dispose();
                _windowLock = null;
            }
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            ReleaseInstance();
            base.OnExit(e);
        }

        void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Write("ui error", e.Exception);
            e.Handled = true;
            string detail = Log.Redact(e.Exception.Message);
            if (MainWindow is MainWindow w && w.IsLoaded)
            {
                w.ShowError("ErrUnexpected", detail, true);
                return;
            }
            // No window to report into: without one the process would linger invisibly.
            // Free the lock first, so a new start is not refused while the dialog is open.
            ReleaseInstance();
            MessageBox.Show(Loc.I["ErrUnexpected"] + Environment.NewLine + Environment.NewLine + detail,
                Loc.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
