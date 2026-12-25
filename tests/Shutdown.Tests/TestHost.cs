using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;

namespace Shutdown.Tests
{
    sealed class FakeRunner : IShutdownRunner, IShutdownAbort
    {
        public readonly List<string> Calls = new List<string>();
        /// <summary>Like Windows: a timer call sets a pending timer, /a stops it (0) or finds none (1116).</summary>
        public bool TimerPending;
        public Func<string, int> Result;
        public int ApiCalls;
        /// <summary>The API way to stop a timer; null behaves like Windows.</summary>
        public Func<int> ApiResult;

        public int Run(string args)
        {
            Calls.Add(args);
            if (Result != null) return Result(args);
            if (args == Schedule.AbortArgs) return StopTimer();
            if (args.StartsWith("/s") || args.StartsWith("/r")) TimerPending = true;
            return 0;
        }

        public int AbortByApi()
        {
            ApiCalls++;
            return ApiResult != null ? ApiResult() : StopTimer();
        }

        int StopTimer()
        {
            if (!TimerPending) return ShutdownRunner.ErrorNoShutdownInProgress;
            TimerPending = false;
            return 0;
        }
    }

    /// <summary>A runner that also moves a pending timer in one call, like the real one.</summary>
    sealed class FakeOverrideRunner : IShutdownRunner, IShutdownOverride, IShutdownAbort
    {
        public readonly FakeRunner Inner = new FakeRunner();
        public readonly List<string> Overrides = new List<string>();

        public int Run(string args) => Inner.Run(args);
        public int AbortByApi() => Inner.AbortByApi();

        public int Override(PowerAction action, int seconds, string comment)
        {
            Overrides.Add(action + " " + seconds);
            Inner.TimerPending = true;
            return 0;
        }
    }

    sealed class FakeSuspendRunner : ISuspendRunner
    {
        public int Calls { get; private set; }
        public string Result { get; set; }
        public string Run() { Calls++; return Result; }
    }

    sealed class FakeRunnerControl : IRunnerControl
    {
        /// <summary>What the runner lock says; Start sets it, Cancel clears it.</summary>
        public bool Alive;
        public int Starts;
        public int Cancels;
        public bool StartWorks = true;
        public bool CancelWorks = true;
        /// <summary>The settings file as it was when the runner was started (a real runner reads it then).</summary>
        public Action OnStart = () => { };

        public bool IsAlive() => Alive;

        public bool Start()
        {
            Starts++;
            OnStart();
            if (StartWorks) Alive = true;
            return StartWorks;
        }

        public bool Cancel()
        {
            Cancels++;
            if (CancelWorks) Alive = false;
            return CancelWorks;
        }

        /// <summary>A runner that ignores the signal (stuck, or the settings still held its schedule).</summary>
        public bool EndWorks = true;
        public int Ends;
        public int EndError = 5;

        public bool WaitGone(TimeSpan timeout) => !Alive;

        public int End()
        {
            Ends++;
            if (EndWorks) Alive = false;
            return Alive ? EndError : 0;
        }
    }

    static class TestEnvironment
    {
        static Func<TimeSpan> _uptime;
        static Func<string> _bootMarker;

        /// <summary>Puts back what every window test replaces: the clock seams and the language. Call on the window thread.</summary>
        internal static void RestoreWindowSeams()
        {
            MainWindow.Uptime = _uptime;
            MainWindow.BootMarker = _bootMarker;
            MainWindow.ShownByMonitor = Shutdown.Ui.Monitors.Cover;
            MainWindow.PixelShown = Shutdown.Ui.Monitors.CoverPixel;
            MainWindow.HeldKeys = () => System.Windows.Input.ModifierKeys.None;
            Loc.I.Apply("en");
        }

        /// <summary>Runs before any test: nothing a test does may reach the real log or shut the PC down.</summary>
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void Init()
        {
            ShutdownRunner.BlockedForTests = true;
            SuspendRunner.BlockedForTests = true;
            RunnerControl.BlockedForTests = true;
            _uptime = MainWindow.Uptime;
            _bootMarker = MainWindow.BootMarker;
            MainWindow.Flash = _ => { };
            MainWindow.ShowNoActivate = _ => { };
            MainWindow.InputSaveDelay = TimeSpan.Zero;
            WorkLane.Inline = true;
            // Someone typing a capital letter while the tests run must not turn a postpone into a shorten.
            MainWindow.HeldKeys = () => System.Windows.Input.ModifierKeys.None;
            // CI runners and VMs often lack hibernate or modern sleep; tests that need it off say so.
            MainWindow.HibernateAllowed = () => true;
            MainWindow.SleepAllowed = () => true;
            string logs = Path.Combine(Path.GetTempPath(), "ShutdownTestLog");
            Log.Dir = logs;
            AppDomain.CurrentDomain.ProcessExit += (s, e) => { try { Directory.Delete(logs, true); } catch { } };
        }
    }

    /// <summary>The one way a test shows a window: nothing a test run does appears on the screen or the taskbar.</summary>
    static class OffScreen
    {
        const double Far = -30000;
        const int Hidden = -20000;
        const int WmWindowPosChanging = 0x0046;
        const uint SwpNoMove = 0x0002;

        public static void Show(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = Far;
            w.Top = Far;
            w.ShowInTaskbar = false;
            // Windows parks a minimised window without a taskbar button as a small bar at the bottom of the screen;
            // every move that would show it is sent far off screen instead.
            w.SourceInitialized += (s, e) =>
                HwndSource.FromHwnd(new WindowInteropHelper(w).Handle).AddHook(KeepAway);
            w.Show();
        }

        static IntPtr KeepAway(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmWindowPosChanging)
            {
                var pos = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((pos.Flags & SwpNoMove) == 0 && (pos.X > Hidden || pos.Y > Hidden))
                {
                    pos.X = (int)Far;
                    pos.Y = (int)Far;
                    Marshal.StructureToPtr(pos, lParam, false);
                }
            }
            return IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WindowPos
        {
            public IntPtr Hwnd, InsertAfter;
            public int X, Y, Width, Height;
            public uint Flags;
        }
    }

    /// <summary>One STA thread with one Application for all window tests.</summary>
    static class Sta
    {
        static readonly Dispatcher D;

        static Sta()
        {
            ShutdownRunner.BlockedForTests = true;
            Dispatcher d = null;
            var ready = new ManualResetEventSlim();
            var t = new Thread(() =>
            {
                // Dispatcher.Run would otherwise run App.OnStartup: the real window, settings and single-instance lock.
                var app = new App { HostedByTests = true };
                app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Theme.Apply(app.Resources);
                d = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ready.Wait();
            D = d;
        }

        public static void Run(Action a) => D.Invoke(a);
    }
}

namespace System.Runtime.CompilerServices
{
    // Not part of .NET Framework; the compiler only needs the type to exist.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    sealed class ModuleInitializerAttribute : Attribute { }
}
