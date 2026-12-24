using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Shutdown.Ui
{
    /// <summary>
    /// Shared settings for every animation in the window: whether to animate at all, and how many frames per
    /// second to draw. WPF draws animations at 60 frames per second unless a timeline asks for more. Its render
    /// clock follows the desktop's composition, which runs at the fastest monitor's rate when monitors differ, so
    /// each animation asks for that rate: asking for a slower monitor's rate there gives frames of uneven length
    /// (8, 17, 25 ms on a 60 Hz screen beside a 120 Hz one), which reads as stutter.
    /// </summary>
    internal static class Motion
    {
        /// <summary>Off in tests that need the end state at once.</summary>
        internal static bool Animations = true;

        /// <summary>Never fewer frames than WPF's own default.</summary>
        internal const int MinFrameRate = 60;

        /// <summary>A sane upper bound: no monitor sold today refreshes faster.</summary>
        internal const int MaxFrameRate = 500;

        /// <summary>Frames per second every new animation asks for: the fastest monitor's rate.</summary>
        internal static int FrameRate { get; private set; } = MinFrameRate;

        /// <summary>Frames per second the monitor the window is on can show; never more than <see cref="FrameRate"/>.</summary>
        internal static int ShownRate { get; private set; } = MinFrameRate;

        /// <summary>The Windows setting "Show animations in Windows"; off means reduced motion.</summary>
        internal static Func<bool> SystemAllows = () => SystemParameters.ClientAreaAnimation;

        /// <summary>Whether anything animates at all.</summary>
        internal static bool Allowed => Animations && SystemAllows();

        // How long things take. Feedback under the pointer is quickest, what leaves is quicker than what arrives,
        // and only the slide of the whole lower half of the window takes longer than a third of a second.

        /// <summary>A pressed face goes down.</summary>
        internal static readonly TimeSpan PressTime = TimeSpan.FromMilliseconds(80);
        /// <summary>A released face comes back up.</summary>
        internal static readonly TimeSpan ReleaseTime = TimeSpan.FromMilliseconds(160);
        /// <summary>Something that goes away fades out.</summary>
        internal static readonly TimeSpan LeaveTime = TimeSpan.FromMilliseconds(140);
        /// <summary>A menu grows out of the pointer.</summary>
        internal static readonly TimeSpan MenuTime = TimeSpan.FromMilliseconds(150);
        /// <summary>One digit of a number field rolls.</summary>
        internal static readonly TimeSpan DigitTime = TimeSpan.FromMilliseconds(190);
        /// <summary>A small part changes: switch knob, check mark, label, figure.</summary>
        internal static readonly TimeSpan SmallTime = TimeSpan.FromMilliseconds(200);
        /// <summary>The words of the start button turn over by the height of the button.</summary>
        internal static readonly TimeSpan LabelTime = TimeSpan.FromMilliseconds(260);
        /// <summary>A dialog grows out of the control that opened it.</summary>
        internal static readonly TimeSpan GrowTime = TimeSpan.FromMilliseconds(320);
        /// <summary>A dialog goes back into that control.</summary>
        internal static readonly TimeSpan ShrinkTime = TimeSpan.FromMilliseconds(220);
        /// <summary>The accent pill glides to another choice; its front edge is there after two thirds of it.</summary>
        internal static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(280);
        /// <summary>A refused input shakes.</summary>
        internal static readonly TimeSpan ShakeTime = TimeSpan.FromMilliseconds(280);
        /// <summary>A colour blends into another.</summary>
        internal static readonly TimeSpan ColourTime = TimeSpan.FromMilliseconds(300);
        /// <summary>New content fades in; one day rolls by.</summary>
        internal static readonly TimeSpan ContentTime = TimeSpan.FromMilliseconds(320);
        /// <summary>An area slides to its new height; long enough to follow, short enough not to wait for.</summary>
        internal static readonly TimeSpan AreaTime = TimeSpan.FromMilliseconds(380);

        /// <summary>An area closes up again.</summary>
        internal static readonly TimeSpan FoldTime = TimeSpan.FromMilliseconds(300);

        /// <summary>How far below its place new content starts, in units.</summary>
        internal const double Rise = 8;

        /// <summary>
        /// Whether an element animates now: motion is on, Windows allows it, the element can be seen and its window
        /// has drawn its first frame.
        /// </summary>
        internal static bool On(UIElement element) =>
            Allowed && element.IsVisible &&
            (!(element is FrameworkElement fe) || fe.IsLoaded) && !IsOpening(element);

        // Followed windows that have not drawn their first frame yet, or are being laid out for a new monitor scale.
        // While a window opens, its layout settles over several passes (templates, text, the monitor's scale);
        // animating those changes made the window open too tall and then jump to its height.
        static readonly ConditionalWeakTable<Window, object> Opening = new ConditionalWeakTable<Window, object>();

        static bool IsOpening(UIElement element)
        {
            var window = Window.GetWindow(element);
            return window != null && Opening.TryGetValue(window, out _);
        }

        /// <summary>
        /// The frame rate to ask for on a monitor that refreshes <paramref name="hertz"/> times a second (as Windows
        /// reports it; 0 or 1 when it does not know). Windows rounds rates such as 59.94 or 143.86 down, so one
        /// frame more is asked for: WPF never draws faster than the monitor shows anyway.
        /// </summary>
        internal static int FrameRateFor(int hertz)
        {
            if (hertz <= 1) return MinFrameRate;
            return Math.Max(MinFrameRate, Math.Min(MaxFrameRate, hertz + 1));
        }

        /// <summary>
        /// The ease of everything that arrives or moves: a soft start, so the first frame already follows the click
        /// without a jerk, and a long gentle landing.
        /// </summary>
        internal static readonly IEasingFunction Standard = Frozen.Of(new BezierEase(0.2, 0, 0, 1));

        /// <summary>
        /// An even ease that lands sooner than <see cref="Standard"/>, for an area that closes up and for the turning
        /// start label. A closing area takes the window's edge along, which stands on whole pixels: a long landing would
        /// show as single pixels ticking by.
        /// </summary>
        internal static readonly IEasingFunction Fold = Frozen.Of(new BezierEase(0.4, 0, 0.3, 1));

        /// <summary>
        /// The ease of a small part that settles like a soft spring: the same soft start, then once about 8 % past
        /// its place and back. Never for text, large areas or the window.
        /// </summary>
        internal static readonly IEasingFunction Spring = Frozen.Of(new BezierEase(0.3, 0.2, 0.3, 1.4));

        /// <summary>The ease of everything that leaves: slow away from rest, quick at the end, so it clears out of the way.</summary>
        internal static readonly IEasingFunction Exit = Frozen.Of(new BezierEase(0.3, 0, 1, 1));

        /// <summary>Sets the current frame rate on a timeline before it starts (or is frozen) and returns it.</summary>
        internal static T Paced<T>(T timeline) where T : Timeline
        {
            Timeline.SetDesiredFrameRate(timeline, FrameRate);
            return timeline;
        }

        /// <summary>A move from <paramref name="from"/> to <paramref name="to"/>, paced to the monitor.</summary>
        internal static DoubleAnimation Move(double from, double to, Duration time, IEasingFunction ease = null) =>
            Paced(new DoubleAnimation(from, to, time) { EasingFunction = ease });

        /// <summary>
        /// Keeps <see cref="FrameRate"/> at the fastest monitor's refresh rate and <see cref="ShownRate"/> at the rate
        /// of the monitor the window is on: read when the window gets its handle, again when it moves to another
        /// monitor or the display settings change.
        /// </summary>
        internal static void Follow(Window window)
        {
            IntPtr monitor = IntPtr.Zero;
            Opening.Add(window, null);
            window.ContentRendered += (s, e) => Opening.Remove(window);
            // A new monitor scale lays the window out again; that pass must not slide either. Loaded priority runs
            // after the layout pass the change starts.
            window.DpiChanged += (s, e) =>
            {
                Opening.Remove(window);
                Opening.Add(window, null);
                window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Opening.Remove(window)));
            };

            void Update(bool force)
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var current = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                if (current == monitor && !force) return;
                monitor = current;
                int shown = FrameRateFor(RefreshRate(current));
                FrameRate = Math.Max(shown, FrameRateFor(FastestRefreshRate()));
                ShownRate = shown;
            }

            void Hook()
            {
                Update(true);
                // A changed display mode arrives as a window message; it ends with the window, nothing to unhook.
                HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == WmDisplayChange) Update(true);
                    return IntPtr.Zero;
                });
            }

            if (new WindowInteropHelper(window).Handle == IntPtr.Zero) window.SourceInitialized += (s, e) => Hook();
            else Hook();
            // Fires while the window is dragged; only a different monitor reads the rate again.
            window.LocationChanged += (s, e) => Update(false);
            window.DpiChanged += (s, e) => Update(false);
        }

        /// <summary>The highest refresh rate of all monitors in hertz, 0 when Windows does not tell.</summary>
        static int FastestRefreshRate()
        {
            int fastest = 0;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, IntPtr rect, IntPtr data) =>
            {
                fastest = Math.Max(fastest, RefreshRate(m));
                return true;
            }, IntPtr.Zero);
            return fastest;
        }

        /// <summary>The refresh rate of a monitor in hertz, 0 when Windows does not tell.</summary>
        static int RefreshRate(IntPtr monitor)
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf(typeof(MonitorInfoEx)) };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return 0;
            var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
            return EnumDisplaySettings(info.Device, EnumCurrentSettings, ref mode) ? mode.DisplayFrequency : 0;
        }

        const int WmDisplayChange = 0x007E;
        const uint MonitorDefaultToNearest = 2;
        const int EnumCurrentSettings = -1;

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")]
        static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string device, int mode, ref DevMode devMode);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MonitorInfoEx
        {
            public int Size;
            public Rect32 Monitor;
            public Rect32 Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Device;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            public short SpecVersion;
            public short DriverVersion;
            public short Size;
            public short DriverExtra;
            public int Fields;
            public int PositionX;
            public int PositionY;
            public int DisplayOrientation;
            public int DisplayFixedOutput;
            public short Color;
            public short Duplex;
            public short YResolution;
            public short TTOption;
            public short Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string FormName;
            public short LogPixels;
            public int BitsPerPel;
            public int PelsWidth;
            public int PelsHeight;
            public int DisplayFlags;
            public int DisplayFrequency;
            public int IcmMethod;
            public int IcmIntent;
            public int MediaType;
            public int DitherType;
            public int Reserved1;
            public int Reserved2;
            public int PanningWidth;
            public int PanningHeight;
        }
    }
}
