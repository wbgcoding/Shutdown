using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>
    /// Measures every animation of a real window (shown far off every screen, animations on): on each rendered frame
    /// it samples the animated values and compares them with the eased expectation, counts layout passes and the time
    /// the UI thread spends per frame. Figures go to the file named by the environment variable
    /// SHUTDOWN_FRAME_REPORT (when set); the assertions are strict for values (continuous, monotonic, exact end,
    /// no layout pass per frame) and loose for frame intervals, which depend on the load of the host.
    /// </summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class FrameTimingTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownFrameTests-" + Guid.NewGuid().ToString("N"));
        readonly DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 7, 0, 0, DateTimeKind.Local).ToUniversalTime();
        static readonly DateTime Day = new DateTime(2026, 10, 16);
        readonly List<MainWindow> _windows = new List<MainWindow>();
        readonly bool _animations = Motion.Animations;
        readonly Func<bool> _systemAllows = Motion.SystemAllows;
        readonly int _frameRate = Motion.FrameRate;

        public FrameTimingTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.Close();
                Motion.Animations = _animations;
                Motion.SystemAllows = _systemAllows;
                SetFrameRate(_frameRate);
                TestEnvironment.RestoreWindowSeams();
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

        static void SetFrameRate(int rate)
        {
            foreach (var name in new[] { "<FrameRate>k__BackingField", "<ShownRate>k__BackingField" })
                typeof(Motion).GetField(name, BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, rate);
        }

        // ---- window ----

        /// <summary>A window far off every screen and out of the taskbar; animations are on when it returns.</summary>
        MainWindow Shown()
        {
            Loc.I.Apply("en");
            MainWindow.Uptime = () => _now.ToUniversalTime() - Boot;
            MainWindow.BootMarker = () => "boot:7";
            var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(store, new Settings(), new FakeRunner(), new FakeRunnerControl(), () => _now);
            _windows.Add(w);
            w.ShowActivated = false;
            Motion.Animations = false;
            bool rendered = false;
            w.ContentRendered += (s, e) => rendered = true;
            OffScreen.Show(w);
            w.UpdateLayout();
            // Nothing slides before the first frame is on screen, which comes late on a busy machine.
            for (int i = 0; i < 100 && !rendered; i++) Pump(50);
            Assert.True(rendered, "the window never drew its first frame");
            Motion.Animations = true;
            Motion.SystemAllows = () => true;
            return w;
        }

        /// <summary>Changes the window without animation (the state a case starts from).</summary>
        void Quietly(MainWindow w, Action change)
        {
            Motion.Animations = false;
            change();
            w.UpdateLayout();
            Motion.Animations = true;
            Pump(150);
        }

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
                (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        // ---- recording ----

        sealed class Probe
        {
            public string Name;
            public Func<double> Get;
            /// <summary>The fastest the value may move, per millisecond; 0: not checked.</summary>
            public double Vmax;
            /// <summary>+1: only up, -1: only down, 0: either way.</summary>
            public int Dir;
            /// <summary>The value the case must end on.</summary>
            public double? Final;
            /// <summary>Counts frames in which the value stands still while it is still on its way.</summary>
            public bool CountStalls = true;
        }

        static Probe P(string name, Func<double> get, double vmax = 0, int dir = 0, double? final = null) =>
            new Probe { Name = name, Get = get, Vmax = vmax, Dir = dir, Final = final };

        sealed class Frame
        {
            public double Wall, Rt;
            /// <summary>The time the animations of this frame were computed for, from the start on.</summary>
            public double Clock;
            public int Layouts;
            public double[] V;
        }

        sealed class Rec
        {
            public string Name;
            public Probe[] Probes;
            public readonly List<Frame> Frames = new List<Frame>();
            public readonly List<int> Events = new List<int>();
            public readonly List<double> RenderOps = new List<double>();
            public int Duplicates;
            public bool TimedOut;
            public string Exit;
            public double[] Series(string name)
            {
                int i = Array.FindIndex(Probes, p => p.Name == name);
                return Frames.Select(f => f.V[i]).ToArray();
            }
            public double[] Rts => Frames.Select(f => f.Rt).ToArray();
        }

        /// <summary>
        /// Runs <paramref name="start"/> like a click handler and samples every frame until <paramref name="done"/> holds
        /// (and every scripted action ran). <paramref name="script"/> actions run at the given millisecond after the start,
        /// as input-priority timer ticks like the real key repeat.
        /// </summary>
        Rec Record(string name, Action start, Func<bool> done, Probe[] probes, int timeoutMs = 10000, int minMs = 100,
            params (int Ms, Action Act)[] script)
        {
            var rec = new Rec { Name = name, Probes = probes };
            var dispatcher = Dispatcher.CurrentDispatcher;
            var wall = Stopwatch.StartNew();
            int layouts = 0, remaining = script.Length, settle = 0;
            bool armed = false;
            double lastRt = double.NaN;
            // A straight animation of our own, begun together with the case's: its value is the time all of them are
            // computed for. RenderingTime is when the picture is meant to show, which runs beside it, by whole frames
            // on a busy PC, so a speed measured against it reads too high.
            var ruler = new TranslateTransform();
            var frame = new DispatcherFrame();

            Frame Sample(double rt) => new Frame
            {
                Wall = wall.Elapsed.TotalMilliseconds, Rt = rt, Clock = ruler.X, Layouts = layouts,
                V = probes.Select(p => { try { return p.Get(); } catch { return double.NaN; } }).ToArray()
            };

            EventHandler onLayout = (s, e) => layouts++;
            EventHandler onRender = (s, e) =>
            {
                double rt = ((RenderingEventArgs)e).RenderingTime.TotalMilliseconds;
                if (rt == lastRt) { rec.Duplicates++; return; }
                lastRt = rt;
                rec.Frames.Add(Sample(rt));
                if (armed && remaining == 0 && wall.Elapsed.TotalMilliseconds >= minMs && done()) { if (++settle >= 3) frame.Continue = false; }
                else settle = 0;
            };

            long opStart = 0;
            DispatcherHookEventHandler started = (s, e) =>
            {
                if (e.Operation.Priority == DispatcherPriority.Render) opStart = Stopwatch.GetTimestamp();
            };
            DispatcherHookEventHandler completed = (s, e) =>
            {
                if (e.Operation.Priority == DispatcherPriority.Render && opStart != 0)
                {
                    rec.RenderOps.Add((Stopwatch.GetTimestamp() - opStart) * 1000.0 / Stopwatch.Frequency);
                    opStart = 0;
                }
            };

            var timers = new List<DispatcherTimer>();
            foreach (var (ms, act) in script)
            {
                var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
                var action = act;
                timer.Tick += (s, e) =>
                {
                    ((DispatcherTimer)s).Stop();
                    rec.Events.Add(rec.Frames.Count);
                    action();
                    remaining--;
                };
                timers.Add(timer);
            }
            var limit = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(timeoutMs) };
            limit.Tick += (s, e) => { rec.TimedOut = true; frame.Continue = false; };

            System.Windows.Media.CompositionTarget.Rendering += onRender;
            dispatcher.Hooks.OperationStarted += started;
            dispatcher.Hooks.OperationCompleted += completed;
            try
            {
                Pump(60);
                // Only what happens from the start counts, not the idle frames before it.
                rec.Frames.Clear();
                rec.RenderOps.Clear();
                rec.Duplicates = 0;
                var baseline = Sample(double.NaN);
                // The window under test lays out on its own dispatcher frames; count from here.
                foreach (Window w in Application.Current.Windows) w.LayoutUpdated += onLayout;
                layouts = 0;
                wall.Restart();
                settle = 0;
                armed = true;
                ruler.BeginAnimation(TranslateTransform.XProperty, Motion.Move(0, 60000, new Duration(TimeSpan.FromMinutes(1))));
                start();
                rec.Frames.Add(baseline);
                foreach (var t in timers) t.Start();
                limit.Start();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                rec.Exit = $"left after {wall.Elapsed.TotalMilliseconds:0} ms, settle {settle}, scripted left {remaining}, continue {frame.Continue}, timer {limit.IsEnabled}";
                limit.Stop();
                foreach (var t in timers) t.Stop();
                System.Windows.Media.CompositionTarget.Rendering -= onRender;
                dispatcher.Hooks.OperationStarted -= started;
                dispatcher.Hooks.OperationCompleted -= completed;
                foreach (Window w in Application.Current.Windows) w.LayoutUpdated -= onLayout;
            }
            if (rec.Frames.Count > 1) rec.Frames[0].Rt = rec.Frames[1].Rt - Median(Diffs(rec.Frames.Skip(1).Select(f => f.Rt).ToArray()));
            return rec;
        }

        // ---- analysis ----

        /// <summary>
        /// A start that changes the layout first lays out (the content may measure twice), and the frame callback can
        /// run before that: the frames up to the first layout pass show a state that is never drawn. Drops them.
        /// </summary>
        static void SkipUntilLaidOut(Rec rec)
        {
            int k = 1;
            while (k < rec.Frames.Count && rec.Frames[k].Layouts == rec.Frames[0].Layouts) k++;
            if (k > 1 && k < rec.Frames.Count) rec.Frames.RemoveRange(1, k - 1);
            if (rec.Frames.Count > 1) rec.Frames[0].Rt = rec.Frames[1].Rt - 16.7;
        }

        static double[] Diffs(double[] v) => v.Skip(1).Select((x, i) => x - v[i]).ToArray();

        static double Median(double[] v)
        {
            if (v.Length == 0) return double.NaN;
            var s = v.OrderBy(x => x).ToArray();
            return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
        }

        sealed class SeriesStats
        {
            public string Name;
            public double First, Last, FirstStep, MaxStep, MaxRatio;
            public int Backward, Stalls, Moving, Beats;
        }

        sealed class Stats
        {
            public int FrameCount, SlowFrames, LayoutFrames, LayoutTotal;
            public double MeanDt, MedianDt, MaxDt, SecondDt, MaxWallDt, MeanOp, MaxOp, Duration;
            public int Ops;
            public readonly Dictionary<string, SeriesStats> Series = new Dictionary<string, SeriesStats>();
        }

        /// <summary>The frames that belong to the animation: from the start until the last value changed.</summary>
        static int ActiveEnd(Rec rec)
        {
            int last = 0;
            for (int k = 1; k < rec.Frames.Count; k++)
                for (int i = 0; i < rec.Probes.Length; i++)
                    if (rec.Probes[i].Vmax > 0 && rec.Frames[k].V[i] != rec.Frames[k - 1].V[i]) last = k;
            return Math.Max(last, 1);
        }

        Stats Analyze(Rec rec, Func<int, double> vmaxScale = null)
        {
            var st = new Stats();
            Assert.True(rec.Frames.Count > 1, $"{rec.Name}: only {rec.Frames.Count} frames recorded (timed out {rec.TimedOut}, duplicates {rec.Duplicates}; {rec.Exit})");
            int end = ActiveEnd(rec);
            var frames = rec.Frames.Take(end + 1).ToList();
            st.FrameCount = frames.Count - 1;
            var rts = frames.Skip(1).Select(f => f.Rt).ToArray();
            var dts = Diffs(rts);
            if (dts.Length > 0)
            {
                st.MeanDt = dts.Average();
                st.MedianDt = Median(dts);
                st.MaxDt = dts.Max();
                st.SecondDt = dts.Length > 1 ? dts.OrderByDescending(d => d).ElementAt(1) : 0;
                st.SlowFrames = dts.Count(d => d > 1.5 * st.MedianDt);
                st.MaxWallDt = Diffs(frames.Skip(1).Select(f => f.Wall).ToArray()).Max();
            }
            st.Duration = frames[frames.Count - 1].Rt - frames[1].Rt;
            // A scripted click may lay out once in the frame it lands in; what counts is layout while values only move.
            // Counting the click frames too made the share depend on the frame rate: a slow host draws fewer frames
            // between the same clicks.
            for (int k = 1; k < frames.Count; k++)
                if (frames[k].Layouts > frames[k - 1].Layouts && !rec.Events.Contains(k)) st.LayoutFrames++;
            st.LayoutTotal = frames[frames.Count - 1].Layouts - frames[0].Layouts;
            var ops = rec.RenderOps;
            st.Ops = ops.Count;
            if (ops.Count > 0) { st.MeanOp = ops.Average(); st.MaxOp = ops.Max(); }

            for (int i = 0; i < rec.Probes.Length; i++)
            {
                var p = rec.Probes[i];
                var s = new SeriesStats { Name = p.Name, First = frames[0].V[i], Last = rec.Frames[rec.Frames.Count - 1].V[i] };
                s.FirstStep = frames.Count > 1 ? frames[1].V[i] - frames[0].V[i] : 0;
                bool moved = false;
                // The time a step had: since the frame the value last changed in. A frame the renderer adds between two
                // animation ticks (half an interval, no new value) belongs to the step that follows it.
                int since = 1;
                for (int k = 2; k < frames.Count; k++)
                {
                    double dv = frames[k].V[i] - frames[k - 1].V[i];
                    double dt = frames[k].Clock - frames[since].Clock;
                    // The first step starts at a tick no frame shows: it had at least one interval.
                    if (!moved) dt = Math.Max(dt, 1000.0 / Motion.FrameRate);
                    if (double.IsNaN(dv)) continue;
                    if (Math.Abs(dv) > 1e-12) { moved = true; s.Moving++; }
                    if (Math.Abs(dv) > 1e-12 || double.IsNaN(frames[since].V[i])) since = k;
                    else if (moved && p.CountStalls && k < frames.Count - 1) s.Stalls++;
                    // The frame an input restarts the animation in hands a number over to another element: reported apart, not a step.
                    if (rec.Events.Contains(k)) continue;
                    if (Math.Abs(dv) > s.MaxStep) s.MaxStep = Math.Abs(dv);
                    if (p.Dir != 0 && dv * p.Dir < -1e-9) s.Backward++;
                    double vmax = p.Vmax * (vmaxScale?.Invoke(k) ?? 1);
                    if (vmax > 0)
                    {
                        // A value that moves while the clock stands still jumped: counted against one millisecond.
                        double ratio = Math.Abs(dv) / (vmax * Math.Max(dt, 1));
                        s.MaxRatio = Math.Max(s.MaxRatio, ratio);
                        if (ratio > 1.25) s.Beats++;
                    }
                }
                st.Series[p.Name] = s;
            }
            return st;
        }

        static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        void Write(Rec rec, Stats st, string extra = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"== {rec.Name}");
            sb.AppendLine($"  frames {st.FrameCount} over {F(st.Duration)} ms; dt mean {F(st.MeanDt)} median {F(st.MedianDt)} max {F(st.MaxDt)} ms (wall max {F(st.MaxWallDt)}); " +
                          $"slow(>1.5x median) {st.SlowFrames}; layout passes {st.LayoutTotal} in {st.LayoutFrames} frames; " +
                          $"UI render ops {st.Ops} mean {F(st.MeanOp)} max {F(st.MaxOp)} ms; duplicates {rec.Duplicates}{(rec.TimedOut ? "; TIMED OUT" : "")}");
            foreach (var s in st.Series.Values)
                sb.AppendLine($"  {s.Name,-12} first {F(s.First)} last {F(s.Last)} firstStep {F(s.FirstStep)} maxStep {F(s.MaxStep)} " +
                              $"ratio {F(s.MaxRatio)} backward {s.Backward} stalls {s.Stalls} moving {s.Moving} over1.25x {s.Beats}");
            if (extra != null) sb.Append(extra);
            var path = Environment.GetEnvironmentVariable("SHUTDOWN_FRAME_REPORT");
            if (!string.IsNullOrEmpty(path)) File.AppendAllText(path, sb.ToString());
            // Every frame of every case, for looking at a defect by eye.
            var dump = Environment.GetEnvironmentVariable("SHUTDOWN_FRAME_DUMP");
            if (!string.IsNullOrEmpty(dump))
            {
                var table = new StringBuilder($"== {rec.Name} (frame rate asked {Motion.FrameRate})\n  k  dt(ms)  wall  layouts  {string.Join("  ", rec.Probes.Select(p => p.Name))}\n");
                for (int k = 0; k < rec.Frames.Count; k++)
                {
                    var f = rec.Frames[k];
                    double dt = k > 0 ? f.Rt - rec.Frames[k - 1].Rt : 0;
                    table.AppendLine($"  {k}  {F(dt)}  {F(f.Wall)}  {f.Layouts}  {string.Join("  ", f.V.Select(F))}");
                }
                File.AppendAllText(dump, table.ToString());
            }
        }

        /// <summary>Loose frame-interval bounds plus the strict value checks every case shares.</summary>
        void CheckCommon(Rec rec, Stats st, int minFrames, double maxLayoutFramesShare = 0.25)
        {
            Assert.False(rec.TimedOut, rec.Name + " never settled");
            Assert.True(st.FrameCount >= minFrames, $"{rec.Name}: only {st.FrameCount} frames");
            // A busy host may stall one frame for as long as it likes; a stutter of our own comes back, so the second
            // longest frame is bounded.
            Assert.True(st.SecondDt < 250, $"{rec.Name}: two frames took {st.SecondDt:0} ms or more (longest {st.MaxDt:0} ms)");
            Assert.True(st.MedianDt < 60, $"{rec.Name}: median frame {st.MedianDt:0.0} ms");
            Assert.True(st.LayoutFrames <= Math.Max(3, st.FrameCount * maxLayoutFramesShare),
                $"{rec.Name}: {st.LayoutFrames} of {st.FrameCount} frames ran a layout pass");
            foreach (var s in st.Series.Values)
            {
                // One animation tick more than frames now and then (the clock's rate against the display's) makes a step twice as long.
                Assert.True(s.MaxRatio <= 2.6, $"{rec.Name}/{s.Name}: moved {s.MaxRatio:0.00}x faster than its easing allows in one frame");
                Assert.True(s.Backward == 0, $"{rec.Name}/{s.Name}: {s.Backward} steps backwards");
            }
        }

        void Final(Rec rec, string name, double expected)
        {
            double last = rec.Series(name).Last();
            Assert.True(last == expected, $"{rec.Name}/{name} ends on {last}, not {expected}");
        }

        // ---- the window's animated values ----

        static double TranslateX(UIElement e) => (e.RenderTransform as TranslateTransform)?.X ?? 0;
        static double TranslateY(UIElement e) => (e.RenderTransform as TranslateTransform)?.Y ?? 0;

        static T Ancestor<T>(DependencyObject d) where T : DependencyObject
        {
            for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d is T t) return t;
            return null;
        }

        static FrameworkElement RollText(NumberSpinner s) => (FrameworkElement)s.Box.Template.FindName("PART_ContentHost", s.Box);

        // SineEase out: the steepest slope is pi/2 times the average one; CubicEase out starts three times as steep;
        // the standard curve (0.2, 0, 0, 1) peaks at 4.045 times the average (measured on 200000 steps), rounded up.
        const double SineSlope = Math.PI / 2;
        const double CubicSlope = 3;
        const double StandardSlope = 4.05;
        // The front edge of the selection pill runs the same curve in less of the time.
        const double PillSlope = StandardSlope / PillGlide.FrontArrives;

        static double Ms(Duration time) => time.TimeSpan.TotalMilliseconds;

        static void Tune(Rec rec, string name, double vmax, int dir)
        {
            var p = rec.Probes.First(x => x.Name == name);
            p.Vmax = vmax;
            p.Dir = dir;
        }

        static int Sign(double v) => v > 0 ? 1 : v < 0 ? -1 : 0;

        /// <summary>Wall time and frames from the start until the first animated value changed.</summary>
        static string Latency(Rec rec)
        {
            for (int k = 1; k < rec.Frames.Count; k++)
                for (int i = 0; i < rec.Probes.Length; i++)
                    if (rec.Probes[i].Vmax > 0 && rec.Frames[k].V[i] != rec.Frames[0].V[i])
                        return $"  first value change in frame {k} at {F(rec.Frames[k].Wall)} ms after the start\n";
            return "  no value ever changed\n";
        }

        // ---- mode switch ----

        Probe[] ModeProbes(MainWindow w)
        {
            var slider = Ancestor<SelectionSlider>(w.ModeAt);
            var below = (TranslateTransform)w.BelowCard.RenderTransform;
            return new[]
            {
                P("offset", () => w.ModeArea.Offset, 1),
                P("extend", () => w.MainCard.Extend, 1),
                P("belowY", () => below.Y, 1),
                P("winActual", () => ShownHeight(w)),
                P("fade", () => (w.ModeArea.Child as UIElement)?.Opacity ?? 1, StandardSlope / Ms(SmoothHeight.FadeTime), 1, 1),
                P("riseY", () => TranslateY(w.ModeArea.Child), StandardSlope * 8 / Ms(SmoothHeight.FadeTime), -1, 0),
                P("sliderX", () => slider.IndicatorRect.X),
                P("sliderTo", () => slider.IndicatorTarget.X),
            };
        }

        // The height as Windows shows it; WPF does not hear of an edge that is still moving.
        static double ShownHeight(Window w)
        {
            Assert.True(GetWindowRect(new System.Windows.Interop.WindowInteropHelper(w).Handle, out var r));
            return (r.Bottom - r.Top) / VisualTreeHelper.GetDpi(w).DpiScaleY;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetWindowRect(IntPtr window, out ScreenRect rect);

        void ModeCase(string name, MainWindow w, Action start, bool shrinks = false)
        {
            var slider = Ancestor<SelectionSlider>(w.ModeAt);
            var rec = Record(name, start,
                () => !w.ModeArea.IsMoving && w.ModeArea.Offset == 0 && TranslateY(w.ModeArea.Child) == 0 &&
                      slider.IndicatorRect == slider.IndicatorTarget && !w.IsFollowingSlide,
                ModeProbes(w), minMs: 150);
            SkipUntilLaidOut(rec);
            var offset = rec.Series("offset");
            double distance = offset.Select(Math.Abs).Max();
            int dir = distance == 0 ? 0 : -Sign(offset.First(x => x != 0));
            double vmax = StandardSlope * distance / Ms(SmoothHeight.ResizeTime);
            foreach (var n in new[] { "offset", "extend", "belowY" }) Tune(rec, n, vmax, dir);
            double sliderDistance = Math.Abs(rec.Series("sliderTo").Last() - rec.Series("sliderX").First());
            Tune(rec, "sliderX", PillSlope * sliderDistance / Ms(SelectionSlider.SlideTime), Sign(rec.Series("sliderTo").Last() - rec.Series("sliderX").First()));
            var st = Analyze(rec);
            var win = rec.Series("winActual");
            var changes = new List<string>();
            for (int k = 1; k < win.Length; k++)
                if (win[k] != win[k - 1])
                    changes.Add($"frame {k}: {F(win[k - 1])} -> {F(win[k])} (dt {F(rec.Frames[k].Rt - rec.Frames[k - 1].Rt)} ms)");
            Write(rec, st, $"  slide distance {F(distance)} px, slider distance {F(sliderDistance)} px\n  window height changes: {string.Join("; ", changes)}\n" + Latency(rec));
            CheckCommon(rec, st, 8, 0.25);
            Assert.True(distance > 0, "no slide happened");
            Final(rec, "offset", 0);
            Final(rec, "extend", 0);
            Final(rec, "belowY", 0);
            Final(rec, "fade", 1);
            Final(rec, "riseY", 0);
            Assert.Equal(rec.Series("sliderTo").Last(), rec.Series("sliderX").Last());
            var extend = rec.Series("extend"); var belowY = rec.Series("belowY");
            for (int k = 0; k < offset.Length; k++)
            {
                Assert.Equal(offset[k], extend[k], 9);
                Assert.Equal(offset[k], belowY[k], 9);
            }
            Assert.True(st.LayoutFrames <= 5, $"{st.LayoutFrames} frames ran a layout pass");
            Assert.True(changes.Count >= 5, "the window did not follow: " + string.Join("; ", changes));
            for (int k = 1; k < win.Length; k++)
                Assert.True((win[k] - win[k - 1]) * (shrinks ? -1 : 1) >= -0.01, string.Join("; ", changes));
        }

        [Fact]
        public void Mode_switch_countdown_to_date_slides_without_layout_per_frame() => Sta.Run(() =>
        {
            var w = Shown();
            Pump(150);
            ModeCase("mode countdown->date", w, () => w.ModeAt.IsChecked = true);
        });

        [Fact]
        public void Mode_switch_date_to_countdown_takes_the_window_edge_along() => Sta.Run(() =>
        {
            var w = Shown();
            Quietly(w, () => w.ModeAt.IsChecked = true);
            ModeCase("mode date->countdown", w, () => w.ModeCountdown.IsChecked = true, shrinks: true);
        });

        // ---- the day between the arrows ----

        static readonly Lazy<Dictionary<string, int>> DayIndexMap = new Lazy<Dictionary<string, int>>(() => Enumerable.Range(-3, 130)
            .ToDictionary(i => Loc.I.DateText(Day.AddDays(i)), i => i, StringComparer.Ordinal));

        static double DayOf(string text) => text != null && DayIndexMap.Value.TryGetValue(text, out int i) ? i : double.NaN;

        Probe[] DayProbes(MainWindow w)
        {
            var host = w.DateHost;
            Func<TextBlock, int, double> look = (b, what) =>
            {
                var rect = b.TransformToAncestor(host).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));
                var clip = host.Clip.Bounds;
                double overlap = Math.Max(0, Math.Min(rect.Right, clip.Right) - Math.Max(rect.Left, clip.Left));
                switch (what)
                {
                    case 0: return DayOf(b.Text);
                    case 1: return (rect.Left + rect.Right) / 2;
                    case 2: return rect.Width <= 0 ? 0 : overlap / rect.Width;
                    default: return b.Opacity;
                }
            };
            Func<DayStrip> strip = () => w.DayRoller.Strip;
            return new[]
            {
                P("day", () => (strip().Base - Day).TotalDays + strip().Direction * strip().Position, 1),
                P("rem", () => strip().Count - strip().Position),
                P("leg", () => ((strip().Base - Day).TotalDays + 500) * 10000 + (strip().Direction + 1) * 1000 + strip().Count),
                P("fDay", () => look(w.DateLabel, 0)), P("fX", () => look(w.DateLabel, 1)),
                P("fVis", () => look(w.DateLabel, 2)), P("fOp", () => look(w.DateLabel, 3)),
                P("bDay", () => look(w.DateGhost, 0)), P("bX", () => look(w.DateGhost, 1)),
                P("bVis", () => look(w.DateGhost, 2)), P("bOp", () => look(w.DateGhost, 3)),
                P("fW", () => w.DateLabel.ActualWidth),
            };
        }

        /// <summary>The fastest the day strip may move in frame k: the start slope of the roll that is running.</summary>
        static Func<int, double> DayVmax(Rec rec)
        {
            var leg = rec.Series("leg"); var rem = rec.Series("rem");
            var v = new double[leg.Length];
            double cur = 0;
            for (int k = 0; k < v.Length; k++)
            {
                if (k == 0 || leg[k] != leg[k - 1])
                {
                    double r = Math.Abs(rem[k]);
                    cur = r > 0 ? SineSlope * r / DayRoll.Duration(r, Motion.ShownRate).TotalMilliseconds : 0;
                }
                v[k] = cur;
            }
            return k => k < v.Length ? v[k] : 0;
        }

        // A screen pixel is one layout unit at 96 dpi and less at higher scales, so one unit covers every scale.
        const double SnapPixel = 1.0;

        sealed class TextStats { public int Backward, Pops, Vanish; public double MaxRatio, MaxAppearVis, MaxVanishVis; public string Text; }

        /// <summary>Follows every shown day text from frame to frame: it must slide on in one direction, never faster than the strip, and enter and leave only behind the arrows.</summary>
        static TextStats AnalyzeTexts(Rec rec, double spacing, int way)
        {
            var r = new TextStats();
            int end = ActiveEnd(rec);
            var fDay = rec.Series("fDay"); var fX = rec.Series("fX"); var fVis = rec.Series("fVis"); var fOp = rec.Series("fOp");
            var bDay = rec.Series("bDay"); var bX = rec.Series("bX"); var bVis = rec.Series("bVis"); var bOp = rec.Series("bOp");
            Dictionary<int, (double x, double vis)> At(int k)
            {
                var d = new Dictionary<int, (double, double)>();
                if (fOp[k] > 0.02 && fVis[k] > 0.02 && !double.IsNaN(fDay[k])) d[(int)fDay[k]] = (fX[k], fVis[k]);
                if (bOp[k] > 0.02 && bVis[k] > 0.02 && !double.IsNaN(bDay[k])) d[(int)bDay[k]] = (bX[k], bVis[k]);
                return d;
            }
            var prev = At(0);
            var strip = rec.Series("day"); var fW = rec.Series("fW");
            for (int k = 1; k <= end && k < rec.Frames.Count; k++)
            {
                var now = At(k);
                // However the frames fall, a text and the strip are drawn from the same value: the text may not move more than the strip did.
                double step = Math.Abs(strip[k] - strip[k - 1]) * spacing;
                foreach (var pair in now)
                {
                    if (!prev.TryGetValue(pair.Key, out var before))
                    {
                        // A text enters with at most the share of its width the strip moved in this frame (fast legs jump whole days).
                        double excess = pair.Value.vis - step / Math.Max(1, fW[k]);
                        if (k > 1 && excess > 0.15 && pair.Value.vis > 0.4) r.Pops++;
                        if (k > 1) r.MaxAppearVis = Math.Max(r.MaxAppearVis, excess);
                        continue;
                    }
                    double dx = pair.Value.x - before.x;
                    if (k > 1 && way != 0 && dx * -way < -0.05) r.Backward++;
                    // The texts move in whole screen pixels (sharp glyphs), so a frame may round up to one pixel more than the strip moved.
                    if (k > 1 && Math.Abs(dx) > 1.5) r.MaxRatio = Math.Max(r.MaxRatio, (Math.Abs(dx) - SnapPixel) / Math.Max(step, 1e-9));
                }
                foreach (var pair in prev)
                    if (!now.ContainsKey(pair.Key))
                    {
                        double excess = pair.Value.vis - step / Math.Max(1, fW[k]);
                        if (k > 1) r.MaxVanishVis = Math.Max(r.MaxVanishVis, excess);
                        if (k > 1 && excess > 0.15 && pair.Value.vis > 0.4) r.Vanish++;
                    }
                prev = now;
            }
            r.Text = $"  texts: backward {r.Backward}, speed ratio {F(r.MaxRatio)}, pop-ins {r.Pops} (max visible share beyond the strip's step on entry {F(r.MaxAppearVis)}), vanishes {r.Vanish} (max share beyond it {F(r.MaxVanishVis)})\n";
            return r;
        }

        Rec DayCase(string name, MainWindow w, Action start, DateTime target, int way,
            params (int Ms, Action Act)[] script)
        {
            double spacing = w.DateHost.Clip.Bounds.Width;
            var rec = Record(name, start,
                () => !w.DayRoller.Rolling && w.DateLabel.Text == Loc.I.DateText(target) && w.DateGhost.Opacity == 0,
                DayProbes(w), 5000, 150, script);
            var vmax = DayVmax(rec);
            var day = rec.Probes.First(p => p.Name == "day");
            day.Dir = way;
            var st = Analyze(rec, vmax);
            var texts = AnalyzeTexts(rec, spacing, way);
            Write(rec, st, $"  spacing {F(spacing)} px\n" + texts.Text + Latency(rec));
            // Every day the date passes swaps its text once and every click lays out once: a count, not a share of the
            // frames, which a slow host draws fewer of.
            var dayValues = rec.Series("day");
            int days = (int)Math.Ceiling(Math.Abs(dayValues.Last() - dayValues.First()));
            CheckCommon(rec, st, 6, 1.0);
            Assert.True(st.LayoutFrames <= days + rec.Events.Count + 3,
                $"{rec.Name}: {st.LayoutFrames} frames ran a layout pass for {days} days and {rec.Events.Count} clicks");
            Assert.Equal((target - Day).TotalDays, rec.Series("day").Last());
            Assert.Equal(Loc.I.DateText(target), w.DateLabel.Text);
            Assert.Equal(0, texts.Backward);
            Assert.True(texts.MaxRatio <= 1.25, $"{name}: a day text moved {texts.MaxRatio:0.00}x faster than the strip");
            Assert.Equal(0, texts.Pops);
            Assert.Equal(0, texts.Vanish);
            Assert.True(texts.MaxAppearVis <= 0.5, $"{name}: a day appeared with {texts.MaxAppearVis:0.00} of its text already visible");
            // At rest the day is exactly in the middle of its place, whatever its width.
            Assert.Equal(w.DateHost.ActualWidth / 2, rec.Series("fX").Last(), 1);
            Assert.Equal(1, rec.Series("fVis").Last(), 3);
            Assert.Equal(1, rec.Series("fOp").Last(), 6);
            return rec;
        }

        MainWindow DateWindow(int daysAhead = 0)
        {
            var w = Shown();
            Quietly(w, () =>
            {
                w.ModeAt.IsChecked = true;
                for (int i = 0; i < daysAhead; i++) Click(w.NextDay);
            });
            return w;
        }

        [Fact]
        public void One_day_forward_slides_every_text_on_in_one_direction() => Sta.Run(() =>
        {
            var w = DateWindow(3);
            DayCase("day +1", w, () => Click(w.NextDay), Day.AddDays(4), 1);
        });

        [Fact]
        public void One_day_back_slides_every_text_on_in_one_direction() => Sta.Run(() =>
        {
            var w = DateWindow(3);
            DayCase("day -1", w, () => Click(w.PrevDay), Day.AddDays(2), -1);
        });

        /// <summary>
        /// No frame may jump over a day: every day on the way is drawn at least once, as the front or the following text.
        /// A frame that took longer than one and a half ticks (a hitch of the host, not of the roll) may cost one day.
        /// </summary>
        static void AssertEveryDayShown(Rec rec, int days)
        {
            var shown = new HashSet<int>();
            foreach (var name in new[] { "fDay", "bDay" })
            {
                var day = rec.Series(name); var vis = rec.Series(name == "fDay" ? "fVis" : "bVis");
                for (int k = 0; k < day.Length; k++)
                    if (!double.IsNaN(day[k]) && vis[k] > 0) shown.Add((int)day[k]);
            }
            var missing = Enumerable.Range(0, days + 1).Where(d => !shown.Contains(d)).ToList();
            double tick = 1000.0 / Motion.FrameRate;
            int end = ActiveEnd(rec);
            int hitches = 0;
            for (int k = 1; k <= end; k++)
                if (rec.Frames[k].Rt - rec.Frames[k - 1].Rt > 1.5 * tick + 1) hitches++;
            Assert.True(missing.Count <= hitches, $"days never drawn: {string.Join(", ", missing)} (frames over one and a half ticks: {hitches})");
        }

        [Fact]
        public void Twelve_days_to_today_passes_every_day_in_order() => Sta.Run(() =>
        {
            var w = DateWindow(12);
            var rec = DayCase("12 days -> today", w, () => Click(w.TodayChip), Day, -1);
            AssertEveryDayShown(rec, 12);
        });

        [Fact]
        public void Thirty_days_to_today_pass_every_day_in_order() => Sta.Run(() =>
        {
            var w = DateWindow(30);
            var rec = DayCase("30 days -> today", w, () => Click(w.TodayChip), Day, -1);
            AssertEveryDayShown(rec, 30);
        });

        [Fact]
        public void Rapid_next_day_clicks_retarget_without_a_step_backwards() => Sta.Run(() =>
        {
            var w = DateWindow();
            Action next = () => Click(w.NextDay);
            var script = Enumerable.Range(1, 7).Select(i => (60 * i, next)).ToArray();
            DayCase("8 x next day, 60 ms apart", w, next, Day.AddDays(8), 1, script);
        });

        [Fact]
        public void Held_next_day_clicks_at_the_fastest_repeat_keep_up() => Sta.Run(() =>
        {
            var w = DateWindow();
            Action next = () => Click(w.NextDay);
            var script = Enumerable.Range(1, 15).Select(i => (33 * i, next)).ToArray();
            var rec = DayCase("16 x next day, 33 ms apart", w, next, Day.AddDays(16), 1, script);
            // Trailing: after the last click the strip ends within one more roll of the remaining days.
            double tail = rec.Frames[rec.Frames.Count - 1].Wall - rec.Frames[rec.Events.Last()].Wall;
            Assert.True(tail < 33 + DayRoll.Duration(16, Motion.ShownRate).TotalMilliseconds + 300, $"the strip needed {tail:0} ms after the last click");
        });

        [Fact]
        public void Turning_around_mid_roll_keeps_both_texts_where_they_are() => Sta.Run(() =>
        {
            var w = DateWindow();
            Action prev = () => Click(w.PrevDay);
            Action next = () => Click(w.NextDay);
            // Three days forward, then back two, then forward again; the strip turns around twice.
            DayCase("forward x3, back x2, forward", w, next, Day.AddDays(2), 0,
                (50, next), (100, next), (150, prev), (200, prev), (260, next));
        });

        // ---- spinners ----

        Probe[] SpinnerProbes(NumberSpinner s)
        {
            var text = RollText(s);
            return new[]
            {
                P("textY", () => TranslateY(text), 1),
                P("textOp", () => text.Opacity, 1),
                P("ghostY", () => TranslateY(s.Ghost), 1),
                P("ghostOp", () => s.Ghost.Opacity, 1),
                P("value", () => double.TryParse(s.Box.Text, out var v) ? v : double.NaN),
            };
        }

        static bool SpinnerAtRest(NumberSpinner s) =>
            TranslateY(RollText(s)) == 0 && RollText(s).Opacity == 1 && s.GhostsHidden;

        void SpinnerCase(string name, NumberSpinner s, Action start, int direction, double expectedValue,
            params (int Ms, Action Act)[] script)
        {
            double distance = s.RollDistance;
            var rec = Record(name, start, () => SpinnerAtRest(s), SpinnerProbes(s), 10000, 150, script);
            bool single = script.Length == 0;
            double time = NumberSpinner.RollTime.TotalMilliseconds;
            if (single)
            {
                // The new number rolls in from one side while the old one leaves on the other.
                Tune(rec, "textY", CubicSlope * distance / time, -direction);
                Tune(rec, "textOp", CubicSlope / time, 1);
                Tune(rec, "ghostY", CubicSlope * distance / time, -direction);
                Tune(rec, "ghostOp", CubicSlope / time, -1);
            }
            else
            {
                // Rolls that follow each other start from where the number is: only the speed limit of the shortest roll applies.
                double min = NumberSpinner.MinRollTime.TotalMilliseconds;
                Tune(rec, "textY", CubicSlope * 2 * distance / min, 0);
                Tune(rec, "textOp", CubicSlope / min, 0);
                Tune(rec, "ghostY", CubicSlope * 2 * distance / min, 0);
                Tune(rec, "ghostOp", CubicSlope / min, 0);
            }
            var st = Analyze(rec);
            var extra = new StringBuilder($"  roll distance {F(distance)} px\n");
            var ghostOp = rec.Series("ghostOp"); var ghostY = rec.Series("ghostY"); var textY = rec.Series("textY"); var textOp = rec.Series("textOp");
            // What the eye loses at a restart: the leaving number just before it is replaced, and the jump of the one taking over.
            foreach (int e in rec.Events)
                if (e >= 1 && e < ghostOp.Length)
                    extra.AppendLine($"  restart at frame {e}: leaving number had opacity {F(ghostOp[e - 1])} at y {F(ghostY[e - 1])}; now ghost opacity {F(ghostOp[e])} y {F(ghostY[e])}, new number y {F(textY[e])} opacity {F(textOp[e])}");
            extra.Append(Latency(rec));
            Write(rec, st, extra.ToString());
            CheckCommon(rec, st, 6);
            Assert.Equal(expectedValue, rec.Series("value").Last());
            Final(rec, "textY", 0);
            Final(rec, "textOp", 1);
            Final(rec, "ghostOp", 0);
            if (single) Assert.True(st.LayoutFrames <= 2, $"{st.LayoutFrames} frames ran a layout pass");
            else Assert.True(st.LayoutFrames <= Math.Max(3, st.FrameCount / 2), $"{st.LayoutFrames} of {st.FrameCount} frames ran a layout pass");
        }

        [Fact]
        public void Minute_spinner_up_rolls_in_from_below_without_layout() => Sta.Run(() =>
        {
            var w = Shown();
            Quietly(w, () => w.DurMinutes.Value = 20);
            SpinnerCase("minutes up", w.DurMinutes, () => Click(w.DurMinutes.UpButton), 1, 21);
        });

        [Fact]
        public void Minute_spinner_down_rolls_in_from_above_without_layout() => Sta.Run(() =>
        {
            var w = Shown();
            Quietly(w, () => w.DurMinutes.Value = 20);
            SpinnerCase("minutes down", w.DurMinutes, () => Click(w.DurMinutes.DownButton), -1, 19);
        });

        [Fact]
        public void Hour_spinner_wrapping_past_midnight_rolls_the_way_the_arrow_points() => Sta.Run(() =>
        {
            var w = DateWindow(1);
            Quietly(w, () => w.AtHour.Value = 23);
            SpinnerCase("hour 23 -> 00 (wrap)", w.AtHour, () => Click(w.AtHour.UpButton), 1, 0);
        });

        [Fact]
        public void A_held_arrow_repeating_faster_and_faster_stays_continuous() => Sta.Run(() =>
        {
            var w = DateWindow();
            Quietly(w, () => w.AtMinute.Value = 0);
            Action up = () => Click(w.AtMinute.UpButton);
            // The press, then the repeat the control uses: 120 ms first, 12 % quicker each time down to 30 ms.
            var script = new List<(int, Action)>();
            double at = 400, step = 120;
            for (int i = 0; i < 16; i++)
            {
                script.Add(((int)at, up));
                at += step;
                step = Math.Max(30, step * 0.88);
            }
            SpinnerCase("held arrow, 17 steps", w.AtMinute, up, 1, 17, script.ToArray());
        });

        [Fact]
        public void Wheel_like_bursts_of_steps_two_frames_apart_stay_continuous() => Sta.Run(() =>
        {
            var w = DateWindow();
            Quietly(w, () => w.AtMinute.Value = 10);
            Action up = () => Click(w.AtMinute.UpButton);
            Action down = () => Click(w.AtMinute.DownButton);
            SpinnerCase("up, up, down, up burst", w.AtMinute, up, 1, 12, (35, up), (70, down), (105, up));
        });

        // ---- selection slider ----

        // Single passes, never one per frame: the click and, when the words change colour, the end of that blend.
        void SliderCase(string name, SelectionSlider slider, Action start, int layoutFrames = 2)
        {
            var rec = Record(name, start,
                () => slider.IndicatorRect == slider.IndicatorTarget && slider.IndicatorShown,
                new[]
                {
                    P("x", () => slider.IndicatorRect.X, 1),
                    P("right", () => slider.IndicatorRect.Right, 1),
                    P("to", () => slider.IndicatorTarget.X),
                }, 4000, 150);
            double from = rec.Series("x").First(), to = rec.Series("to").Last();
            double rightFrom = rec.Series("right").First(), rightTo = rec.Series("right").Last();
            Tune(rec, "x", PillSlope * Math.Abs(to - from) / Ms(SelectionSlider.SlideTime), Sign(to - from));
            Tune(rec, "right", PillSlope * Math.Abs(rightTo - rightFrom) / Ms(SelectionSlider.SlideTime), Sign(rightTo - rightFrom));
            var st = Analyze(rec);
            Write(rec, st, $"  slide {F(from)} -> {F(to)} px (right edge {F(rightFrom)} -> {F(rightTo)})\n" + Latency(rec));
            CheckCommon(rec, st, 6);
            Assert.NotEqual(from, to);
            Assert.Equal(to, rec.Series("x").Last());
            Assert.True(st.LayoutFrames <= layoutFrames, $"{st.LayoutFrames} frames ran a layout pass during the slide");
        }

        string ChipId(int minutes) => "Chip" + minutes;

        static void Toggle(ToggleButton b) =>
            typeof(ToggleButton).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(b, null);

        ToggleButton Chip(MainWindow w, int minutes) => w.Chips.Children.OfType<ToggleButton>()
            .First(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == ChipId(minutes));

        [Fact]
        public void Preset_chip_selection_slides_one_step() => Sta.Run(() =>
        {
            var w = Shown();
            Quietly(w, () => Toggle(Chip(w, 15)));
            SliderCase("chip 15 -> 30", Ancestor<SelectionSlider>(w.Chips), () => Toggle(Chip(w, 30)));
        });

        [Fact]
        public void Preset_chip_selection_slides_across_the_whole_row_and_back() => Sta.Run(() =>
        {
            var w = Shown();
            Quietly(w, () => Toggle(Chip(w, 15)));
            var slider = Ancestor<SelectionSlider>(w.Chips);
            SliderCase("chip 15 -> 180", slider, () => Toggle(Chip(w, 180)));
            SliderCase("chip 180 -> 15", slider, () => Toggle(Chip(w, 15)));
        });

        [Fact]
        public void Action_segment_slides_to_the_chosen_action() => Sta.Run(() =>
        {
            var w = Shown();
            // The start label clears its old words when it has rolled over: one more pass. The blend only runs with an
            // accent colour whose words differ from the normal ones, so not every PC reaches three.
            SliderCase("action shutdown -> restart", Ancestor<SelectionSlider>(w.ActRestart), () => w.ActRestart.IsChecked = true, 3);
        });

        [Fact]
        public void Mode_segment_alone_slides() => Sta.Run(() =>
        {
            var w = Shown();
            var slider = Ancestor<SelectionSlider>(w.ModeAt);
            var rec = Record("mode segment only", () => w.ModeAt.IsChecked = true,
                () => slider.IndicatorRect == slider.IndicatorTarget && !w.ModeArea.IsMoving && !w.IsFollowingSlide,
                new[] { P("x", () => slider.IndicatorRect.X, 1), P("to", () => slider.IndicatorTarget.X) }, 4000, 150);
            double from = rec.Series("x").First(), to = rec.Series("to").Last();
            Tune(rec, "x", PillSlope * Math.Abs(to - from) / Ms(SelectionSlider.SlideTime), Sign(to - from));
            var st = Analyze(rec);
            Write(rec, st, Latency(rec));
            CheckCommon(rec, st, 6);
            Assert.NotEqual(from, to);
            Assert.Equal(to, rec.Series("x").Last());
        });

        // ---- what our own code costs per frame ----

        static double MicroBenchmark(Action step, int rounds = 3000)
        {
            for (int i = 0; i < 200; i++) step();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++) step();
            return sw.Elapsed.TotalMilliseconds / rounds;
        }

        static DependencyProperty Private(Type owner, string name) =>
            (DependencyProperty)owner.GetField(name, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        [Fact]
        public void Our_code_that_runs_on_every_animation_frame_takes_far_less_than_a_millisecond() => Sta.Run(() =>
        {
            var w = DateWindow(2);
            var lines = new StringBuilder("== per-frame callbacks (mean per call)\n");

            // The day strip: one property change re-places both texts.
            var position = Private(typeof(DayRoll), "PositionProperty");
            var roll = w.DayRoller;
            double p = 0;
            double days = MicroBenchmark(() => { p += 0.013; if (p >= 1) p -= 1; roll.SetValue(position, p); });
            lines.AppendLine($"  DayRoll.Render via Position: {days * 1000:0.0} us");
            roll.SetValue(position, 0.0);

            // The mode area: offset change moves the card edge and the rows below (and the clip while moving).
            var slide = Private(typeof(SmoothHeight), "OffsetProperty");
            double o = 0;
            double idle = MicroBenchmark(() => { o += 0.7; if (o > 40) o = 0; w.ModeArea.SetValue(slide, o); });
            lines.AppendLine($"  SmoothHeight.Offset -> Extend + below shift: {idle * 1000:0.0} us");
            w.ModeArea.SetValue(slide, 0.0);
            Motion.Animations = true;
            w.ModeCountdown.IsChecked = true;
            w.UpdateLayout();
            Assert.True(w.ModeArea.IsMoving, "no slide to measure the moving clip in");
            w.ModeArea.BeginAnimation(slide, null);
            o = 0;
            double moving = MicroBenchmark(() => { o += 0.7; if (o > 40) o = 0; w.ModeArea.SetValue(slide, o); });
            lines.AppendLine($"  same while the clip moves too: {moving * 1000:0.0} us");

            // The clip at the arrows: runs after every layout pass.
            double clip = MicroBenchmark(() => ArrowClip.For(w.DateHost, w.PrevDayIcon, w.NextDayIcon, Orientation.Horizontal));
            lines.AppendLine($"  ArrowClip.For (per layout pass, per clip): {clip * 1000:0.0} us");

            // The card edge itself.
            double extend = 0;
            double card = MicroBenchmark(() => { extend += 0.7; if (extend > 40) extend = 0; w.MainCard.Extend = extend; });
            lines.AppendLine($"  Card.Extend: {card * 1000:0.0} us");

            var path = Environment.GetEnvironmentVariable("SHUTDOWN_FRAME_REPORT");
            if (!string.IsNullOrEmpty(path)) File.AppendAllText(path, lines.ToString());
            // Budget: well under the 2 ms a frame can spare at 240 Hz.
            Assert.True(days < 0.5, $"DayRoll callback {days:0.000} ms");
            Assert.True(idle < 0.5, $"SmoothHeight callback {idle:0.000} ms");
            Assert.True(moving < 0.5, $"SmoothHeight callback with clip {moving:0.000} ms");
            Assert.True(clip < 0.5, $"ArrowClip {clip:0.000} ms");
            Assert.True(card < 0.5, $"Card {card:0.000} ms");
        });

        // ---- pacing ----

        [Fact]
        public void A_day_rolls_evenly_whatever_frame_rate_is_asked_for() => Sta.Run(() =>
        {
            var rates = new[] { Motion.FrameRate, 60, 144 }.Distinct().ToArray();
            FrameGaps.Retry(() => DateWindow(3), w =>
            {
                foreach (int rate in rates)
                {
                    SetFrameRate(rate);
                    DayCase($"day -1 at {rate} fps asked", w, () => Click(w.PrevDay), Day.AddDays(2), -1);
                    Quietly(w, () => Click(w.NextDay));
                }
            });
        });
    }
}
