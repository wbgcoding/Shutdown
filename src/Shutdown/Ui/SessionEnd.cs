using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using Shutdown.Core;

namespace Shutdown.Ui
{
    /// <summary>
    /// Signing out and shutting down come in two steps: Windows asks every app first, then tells it whether the
    /// session really ends. WPF already quits at the question, so a sign-out that another app or the user stops would
    /// take the window with it. This agrees to the question in WPF's place and acts only on the final word.
    /// </summary>
    internal static class SessionEnd
    {
        const uint QueryEndSession = 0x0011, EndSession = 0x0016, NcDestroy = 0x0082;

        delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);
        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        // Windows keeps only the raw pointer, so each callback must stay referenced while its window lives.
        static readonly Dictionary<IntPtr, SubclassProc> Watched = new Dictionary<IntPtr, SubclassProc>();

        /// <summary>
        /// Takes over the hidden window through which WPF hears of the session end, on the calling thread; false when
        /// there is none. <paramref name="ended"/> runs before Windows gets its answer: the process may be gone after it.
        /// </summary>
        internal static bool Watch(Action ended)
        {
            bool any = false;
            EnumThreadWindows(GetCurrentThreadId(), (hwnd, l) =>
            {
                if (IsHiddenWpfWindow(hwnd)) any |= Watch(hwnd, ended);
                return true;
            }, IntPtr.Zero);
            return any;
        }

        internal static bool Watch(IntPtr hwnd, Action ended)
        {
            SubclassProc proc = (h, msg, w, l, id, data) =>
            {
                switch (msg)
                {
                    case QueryEndSession:
                        return new IntPtr(1);
                    case EndSession:
                        if (w == IntPtr.Zero) return IntPtr.Zero;
                        try { ended(); }
                        catch (Exception ex) { Log.Write("closing at the session end failed", ex); }
                        return IntPtr.Zero;
                    case NcDestroy:
                        RemoveWindowSubclass(h, Watched[h], id);
                        Watched.Remove(h);
                        break;
                }
                return DefSubclassProc(h, msg, w, l);
            };
            if (Watched.ContainsKey(hwnd) || !SetWindowSubclass(hwnd, proc, new UIntPtr(1), IntPtr.Zero)) return false;
            Watched[hwnd] = proc;
            return true;
        }

        // The application's own window: made by WPF, but neither a window with content nor one of its named helpers.
        static bool IsHiddenWpfWindow(IntPtr hwnd)
        {
            var name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            return name.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal) &&
                   GetWindowTextLength(hwnd) == 0 && HwndSource.FromHwnd(hwnd) == null;
        }

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        static extern bool EnumThreadWindows(uint thread, EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("comctl32.dll")]
        static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
        [DllImport("comctl32.dll")]
        static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
        [DllImport("comctl32.dll")]
        static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
