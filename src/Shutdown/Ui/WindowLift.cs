using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// Keeps the bottom of a growing window above the taskbar: it glides up as far as it must, and glides back to
    /// where it was once it has the room again. A window the user moved in between stays where it was put.
    /// </summary>
    internal sealed class WindowLift : Animatable
    {
        /// <summary>The usable part of the primary monitor; tests put it around their off-screen windows.</summary>
        internal static Func<Rect> WorkArea = () => SystemParameters.WorkArea;

        static readonly DependencyProperty GlideProperty = DependencyProperty.Register(
            "Glide", typeof(double), typeof(WindowLift),
            new PropertyMetadata(double.NaN, (d, e) => ((WindowLift)d).OnGlide((double)e.NewValue)));

        readonly Window _window;
        // Where the user had the window, while it is lifted; where this class last put it, and is putting it.
        double? _home;
        double _at, _left, _target;

        public WindowLift(Window window) { _window = window; }

        protected override Freezable CreateInstanceCore() => new WindowLift(_window);

        /// <summary>The top the window has or goes back to: the one to remember for the next start.</summary>
        public double HomeTop => _home != null && !MovedByUser ? _home.Value : _window.Top;

        bool MovedByUser => Math.Abs(_window.Top - _at) > 1 || Math.Abs(_window.Left - _left) > 1;

        /// <summary>
        /// Fits the window for the height it has or is about to have. While its content still slides
        /// (<paramref name="settled"/> is false) it only goes up, never back.
        /// </summary>
        public void Fit(double height, bool settled)
        {
            if (_window.WindowState != WindowState.Normal || !_window.IsLoaded) return;
            if (_home != null && MovedByUser) Forget();
            var area = WorkArea();
            double top = _window.Top;
            double home = _home ?? top;
            double current = _home == null ? top : _target;
            var window = new Rect(_window.Left, top, _window.ActualWidth, height);
            if (!TryTarget(area, window, home, current, settled, out double target)) return;

            _home = home;
            _target = target;
            _at = top;
            _left = _window.Left;
            if (Motion.On(_window)) Effects.Run(this, GlideProperty, top, target, Motion.AreaTime, Motion.Standard);
            else Effects.Rest(this, GlideProperty, target);
        }

        /// <summary>
        /// Where a window that is, or is about to be, this tall belongs: at <paramref name="home"/> or as far up as it
        /// must be. False when it stays on its way to <paramref name="current"/>.
        /// </summary>
        internal static bool TryTarget(Rect area, Rect window, double home, double current, bool settled, out double target)
        {
            target = 0;
            // Only the primary monitor is known; windows on other monitors stay alone: beside it (where the window's
            // middle is) or above and below it.
            double middle = window.Left + window.Width / 2;
            if (middle < area.Left || middle >= area.Right || window.Top < area.Top || window.Top >= area.Bottom) return false;

            target = Math.Max(area.Top, Math.Min(home, area.Bottom - window.Height));
            return !(Math.Abs(target - current) < 0.5 || target > current && !settled);
        }

        void OnGlide(double top)
        {
            if (_home == null || double.IsNaN(top)) return;
            if (MovedByUser)
            {
                Forget();
                return;
            }
            _window.Top = top;
            // Windows places windows on whole pixels, so the top read back is the one to compare with.
            _at = _window.Top;
        }

        void Forget()
        {
            _home = null;
            Effects.Rest(this, GlideProperty, double.NaN);
        }
    }
}
