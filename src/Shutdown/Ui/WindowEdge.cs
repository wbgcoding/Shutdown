using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// Owns the height of a window. WPF draws on a surface that is taller than the window will ever be and never
    /// changes; Windows shows the part of it down to the bottom edge, which moves here.
    /// </summary>
    /// <remarks>
    /// A window that takes its height through WPF gets a new drawing surface for every height. Until the first picture
    /// is on it, it is black: the window flashed now and then. The client area is what WPF takes as its size, and it
    /// may reach past the window, so it stays the same (<see cref="Filter"/>) while the window itself gets taller and
    /// shorter, and WPF hears nothing of it.
    /// </remarks>
    internal sealed class WindowEdge
    {
        /// <summary>The height WPF draws, in units; more only for content that needs more.</summary>
        internal const double SurfaceHeight = 900;

        /// <summary>
        /// How long a picture takes from here to the screen, while the edge is there with the next one. A rising edge
        /// waits this long, so it never cuts off rows that are still shown further down.
        /// </summary>
        internal static readonly TimeSpan PictureDelay = TimeSpan.FromMilliseconds(8);

        /// <summary>How far the edge may cut into the empty space below the last row while it moves.</summary>
        internal const double Slack = 5;

        readonly Window _window;
        // Kept alive for as long as Windows may call it.
        readonly SubclassProc _filter;
        // The heights of the last few frames, oldest first.
        readonly Queue<KeyValuePair<TimeSpan, double>> _recent = new Queue<KeyValuePair<TimeSpan, double>>();
        IntPtr _hwnd;
        double _surface = SurfaceHeight;
        double _newest;
        // Our own change of the height is under way.
        bool _moving;

        public WindowEdge(Window window)
        {
            _window = window;
            _filter = Filter;
        }

        /// <summary>
        /// Whether the frame of the window lies below its content, in the window's colour: a new strip of the window is
        /// empty until WPF has drawn on it. Windows 10 has no colour for the frame, so the strip is painted there.
        /// </summary>
        internal static bool HasGlass => Environment.OSVersion.Version.Build >= 22000;

        /// <summary>Whether this class has taken the height over from WPF.</summary>
        public bool IsAttached => _hwnd != IntPtr.Zero;

        /// <summary>Takes the height over; the window keeps the one it has.</summary>
        public void Attach()
        {
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (IsAttached || hwnd == IntPtr.Zero || !SetWindowSubclass(hwnd, _filter, UIntPtr.Zero, UIntPtr.Zero)) return;
            _hwnd = hwnd;
            // The glass would bring a line around the window.
            uint none = DwmColorNone;
            if (HasGlass) DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref none, sizeof(uint));
            _window.SizeToContent = SizeToContent.Manual;
            Reframe();
        }

        /// <summary>Puts the bottom edge <paramref name="height"/> units below the top, at once.</summary>
        public void Put(double height)
        {
            _recent.Clear();
            Move(height);
        }

        /// <summary>
        /// The height of the picture drawn in this frame. The edge goes down with it and comes up behind it; true
        /// while it still has some way to go.
        /// </summary>
        public bool Follow(double height, TimeSpan now)
        {
            double last = _recent.Count > 0 ? _newest : height;
            _newest = height;
            _recent.Enqueue(new KeyValuePair<TimeSpan, double>(now, height));
            // The newest height that is old enough is on the screen. It stays for one frame more: what is cut off keeps
            // its last picture and shows it again when the window grows, so it has to be empty by then.
            while (_recent.Count > 2 && now - Third() >= PictureDelay) _recent.Dequeue();
            double shown = height;
            foreach (var frame in _recent) shown = Math.Max(shown, frame.Value);
            // Windows may show the edge a frame before the picture: half of the empty space below the last row takes that up.
            double edge = shown > height ? Math.Max(height, shown - Slack) : Math.Max(Math.Min(last, height), height - Slack);
            Move(edge);
            return edge != height;
        }

        TimeSpan Third()
        {
            using (var frames = _recent.GetEnumerator())
            {
                for (int i = 0; i < 3; i++) frames.MoveNext();
                return frames.Current.Key;
            }
        }

        void Move(double height)
        {
            if (!IsAttached || height <= 0) return;
            // A minimized window is a stub; it gets its height when it is back.
            if (IsIconic(_hwnd)) return;
            if (height > _surface)
            {
                _surface = height + SurfaceHeight / 4;
                Reframe();
            }
            int pixels = Pixels(height);
            if (GetWindowRect(_hwnd, out var now) && pixels != now.Bottom - now.Top) Resize(now, pixels, 0);
        }

        // Asks for a new client area and tells WPF, which Windows does only when the window itself changes its size.
        void Reframe()
        {
            if (!GetWindowRect(_hwnd, out var now)) return;
            Resize(now, now.Bottom - now.Top, SwpFrameChanged);
            if (GetClientRect(_hwnd, out var area))
                SendMessage(_hwnd, WmSize, IntPtr.Zero, new IntPtr(area.Bottom << 16 | area.Right & 0xffff));
        }

        int Pixels(double units) => (int)Math.Ceiling(units * VisualTreeHelper.GetDpi(_window).DpiScaleY - 0.01);

        void Resize(Rect32 now, int pixels, uint flags)
        {
            int width = now.Right - now.Left, before = now.Bottom - now.Top;
            _moving = true;
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, width, pixels, SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder | flags);
            _moving = false;
            if (pixels > before && !HasGlass) Fill(new Rect32 { Top = before, Right = width, Bottom = pixels });
        }

        // WPF draws the rows that move into a new strip, not the empty space around them: that is painted here.
        void Fill(Rect32 strip)
        {
            if (!(_window.Background is SolidColorBrush back)) return;
            var dc = GetDC(_hwnd);
            if (dc == IntPtr.Zero) return;
            var brush = CreateSolidBrush(back.Color.R | back.Color.G << 8 | back.Color.B << 16);
            FillRect(dc, ref strip, brush);
            DeleteObject(brush);
            ReleaseDC(_hwnd, dc);
            // Drawn right now, not with the next batch.
            GdiFlush();
        }

        IntPtr Filter(IntPtr hwnd, int message, IntPtr w, IntPtr l, UIntPtr id, UIntPtr data)
        {
            if (message == WmNcDestroy)
            {
                RemoveWindowSubclass(hwnd, _filter, UIntPtr.Zero);
                _hwnd = IntPtr.Zero;
            }
            else if (message == WmNcCalcSize && w != IntPtr.Zero && !IsIconic(hwnd))
            {
                // The proposed window comes in and the client area goes out in the same first rectangle.
                var area = Marshal.PtrToStructure<Rect32>(l);
                area.Bottom = area.Top + Math.Max(Pixels(_surface), area.Bottom - area.Top);
                Marshal.StructureToPtr(area, l, false);
                return IntPtr.Zero;
            }
            // WPF would only find out that nothing has changed for it, and takes longer for that than a frame has.
            else if (_moving && (message == WmWindowPosChanging || message == WmWindowPosChanged || message == WmSize))
                return DefWindowProc(hwnd, message, w, l);
            return DefSubclassProc(hwnd, message, w, l);
        }

        const int DwmwaBorderColor = 34;
        const uint DwmColorNone = 0xFFFFFFFE;
        const int WmSize = 0x0005;
        const int WmWindowPosChanging = 0x0046;
        const int WmWindowPosChanged = 0x0047;
        const int WmNcDestroy = 0x0082;
        const int WmNcCalcSize = 0x0083;
        const uint SwpNoMove = 0x0002;
        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;
        const uint SwpFrameChanged = 0x0020;
        const uint SwpNoOwnerZOrder = 0x0200;

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }

        delegate IntPtr SubclassProc(IntPtr hwnd, int message, IntPtr w, IntPtr l, UIntPtr id, UIntPtr data);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);

        [DllImport("comctl32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);

        [DllImport("comctl32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

        [DllImport("comctl32.dll")]
        static extern IntPtr DefSubclassProc(IntPtr hwnd, int message, IntPtr w, IntPtr l);

        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
        static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        [DllImport("user32.dll")]
        static extern int FillRect(IntPtr dc, ref Rect32 rect, IntPtr brush);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateSolidBrush(int color);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GdiFlush();

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
