using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Shutdown.Ui
{
    /// <summary>
    /// Where a window stands in real pixels. Its WPF units count in the scale of the monitor it is on, so the same
    /// numbers mean another place as soon as two monitors differ in scale.
    /// </summary>
    static class WindowPlace
    {
        /// <summary>The top left corner, as if the window's top were at <paramref name="top"/> (WPF units).</summary>
        internal static bool TryRead(Window window, double top, out int pixelLeft, out int pixelTop)
        {
            pixelLeft = pixelTop = 0;
            var target = PresentationSource.FromVisual(window)?.CompositionTarget;
            if (target == null || !GetWindowRect(new WindowInteropHelper(window).Handle, out var now)) return false;
            pixelLeft = now.Left;
            pixelTop = now.Top + (int)Math.Round((top - window.Top) * target.TransformToDevice.M22);
            return true;
        }

        /// <summary>Moves a window that has its handle but is not shown yet.</summary>
        internal static void Put(Window window, int pixelLeft, int pixelTop)
        {
            var handle = new WindowInteropHelper(window).Handle;
            // Reaching a monitor of another scale resizes the window, which can shift it: the second call settles it.
            for (int step = 0; step < 2; step++)
            {
                SetWindowPos(handle, IntPtr.Zero, pixelLeft, pixelTop, 0, 0, NoSize | NoZOrder | NoActivate);
                if (!GetWindowRect(handle, out var now) || now.Left == pixelLeft && now.Top == pixelTop) return;
            }
        }

        const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
