using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// Pulls the bottom edge of a window up while its content closes, without WPF taking part: Windows cuts the window
    /// off, and WPF goes on drawing at the height it had. A resize through WPF lays the window out, replaces its
    /// drawing surface and draws in the middle of the running frame, so a slide lost every other frame to it.
    /// </summary>
    /// <remarks>
    /// The owner ends a move by giving the window its new height through WPF, which takes over from there. WPF only
    /// notices a height that differs from the one Windows has, so the edge always stops at least a pixel short of it.
    /// </remarks>
    internal sealed class WindowEdge
    {
        readonly Window _window;
        // Kept alive for as long as Windows may call it.
        readonly SubclassProc _filter;
        IntPtr _hwnd;
        bool _pulling;

        public WindowEdge(Window window)
        {
            _window = window;
            _filter = Filter;
        }

        /// <summary>Whether the window is shorter than WPF believes.</summary>
        public bool IsPulled { get; private set; }

        /// <summary>Moves the bottom edge up to <paramref name="height"/> units below the top; never down.</summary>
        public void Pull(double height)
        {
            double scale = VisualTreeHelper.GetDpi(_window).DpiScaleY;
            int pixels = (int)Math.Ceiling(height * scale - 0.01);
            if (Attach() && GetWindowRect(_hwnd, out var now) && pixels < now.Bottom - now.Top) Resize(now, pixels);
        }

        /// <summary>Gives the window back the height WPF draws, before it grows again in the middle of a move.</summary>
        public void Release()
        {
            if (!IsPulled) return;
            double scale = VisualTreeHelper.GetDpi(_window).DpiScaleY;
            if (GetWindowRect(_hwnd, out var now)) Resize(now, (int)Math.Round(_window.ActualHeight * scale));
            IsPulled = false;
        }

        /// <summary>WPF has set the height itself.</summary>
        public void Forget() => IsPulled = false;

        void Resize(Rect32 now, int pixels)
        {
            _pulling = true;
            try
            {
                IsPulled |= SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, now.Right - now.Left, pixels,
                    SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
            }
            finally
            {
                _pulling = false;
            }
        }

        bool Attach()
        {
            if (_hwnd != IntPtr.Zero) return true;
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd == IntPtr.Zero || !SetWindowSubclass(hwnd, _filter, UIntPtr.Zero, UIntPtr.Zero)) return false;
            _hwnd = hwnd;
            return true;
        }

        // Windows sends these from inside SetWindowPos; around WPF they go straight to the default handling.
        IntPtr Filter(IntPtr hwnd, int message, IntPtr w, IntPtr l, UIntPtr id, UIntPtr data)
        {
            if (message == WmNcDestroy) RemoveWindowSubclass(hwnd, _filter, UIntPtr.Zero);
            else if (_pulling && (message == WmWindowPosChanging || message == WmWindowPosChanged || message == WmSize))
                return DefWindowProc(hwnd, message, w, l);
            return DefSubclassProc(hwnd, message, w, l);
        }

        const int WmSize = 0x0005;
        const int WmWindowPosChanging = 0x0046;
        const int WmWindowPosChanged = 0x0047;
        const int WmNcDestroy = 0x0082;
        const uint SwpNoMove = 0x0002;
        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;
        const uint SwpNoOwnerZOrder = 0x0200;

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }

        delegate IntPtr SubclassProc(IntPtr hwnd, int message, IntPtr w, IntPtr l, UIntPtr id, UIntPtr data);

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
        static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
