using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace Shutdown.Ui
{
    /// <summary>Tells whether a place on the desktop is shown by a monitor at all.</summary>
    static class Monitors
    {
        /// <summary>
        /// Whether a monitor shows this point (WPF units). The rectangle around all monitors also holds corners none
        /// of them covers, as soon as they differ in size or are not lined up.
        /// </summary>
        internal static bool Cover(Point p)
        {
            double width = SystemParameters.VirtualScreenWidth, height = SystemParameters.VirtualScreenHeight;
            if (width <= 0 || height <= 0) return false;
            return CoverPixel(
                (int)Math.Round(p.X * GetSystemMetrics(VirtualScreenWidthMetric) / width),
                (int)Math.Round(p.Y * GetSystemMetrics(VirtualScreenHeightMetric) / height));
        }

        /// <summary>Whether a monitor shows this real pixel.</summary>
        internal static bool CoverPixel(int x, int y) =>
            MonitorFromPoint(new NativePoint { X = x, Y = y }, MonitorDefaultToNull) != IntPtr.Zero;

        const int VirtualScreenWidthMetric = 78;
        const int VirtualScreenHeightMetric = 79;
        const uint MonitorDefaultToNull = 0;

        [StructLayout(LayoutKind.Sequential)]
        struct NativePoint { public int X, Y; }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);
    }
}
