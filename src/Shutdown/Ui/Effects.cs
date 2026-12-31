using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Shutdown.Ui
{
    /// <summary>
    /// The small movements every control shares: a value runs to its new state from wherever it is, and no clock is
    /// left holding it once it is there, so text is drawn sharp at rest. With motion off everything is a jump.
    /// </summary>
    internal static class Effects
    {
        static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, int>> Runs =
            new ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, int>>();

        static int NextRun(DependencyObject target, DependencyProperty property)
        {
            var runs = Runs.GetOrCreateValue(target);
            runs.TryGetValue(property, out int run);
            return runs[property] = run + 1;
        }

        /// <summary>Puts a value at its end state at once and drops an animation that still runs on it.</summary>
        internal static void Rest(DependencyObject target, DependencyProperty property, object value)
        {
            NextRun(target, property);
            // The value under the animation first: dropping the animation would show the old one for a moment.
            target.SetValue(property, value);
            ((IAnimatable)target).BeginAnimation(property, null);
        }

        /// <summary>Runs an animation from a start value to an end state; a newer run on the same value replaces it.</summary>
        internal static void Run(DependencyObject target, DependencyProperty property, object from, object to,
            AnimationTimeline animation, Action done = null)
        {
            int run = NextRun(target, property);
            animation.Completed += (s, e) =>
            {
                if (Runs.GetOrCreateValue(target)[property] != run) return;
                Rest(target, property, to);
                done?.Invoke();
            };
            // The start value right away, so nothing shows the end state, or where a replaced run was, before the first frame.
            target.SetValue(property, from);
            ((IAnimatable)target).BeginAnimation(property, null);
            ((IAnimatable)target).BeginAnimation(property, animation);
        }

        internal static void Run(DependencyObject target, DependencyProperty property, double from, double to,
            Duration time, IEasingFunction ease, Action done = null) =>
            Run(target, property, from, to, Motion.Move(from, to, time, ease), done);

        /// <summary>Moves a value on from where it is now, or puts it there when the element does not animate.</summary>
        internal static void To(UIElement element, DependencyObject target, DependencyProperty property, double to,
            Duration time, IEasingFunction ease)
        {
            if (Motion.On(element)) Run(target, property, (double)target.GetValue(property), to, time, ease);
            else Rest(target, property, to);
        }

        /// <summary>
        /// The element's own transform of this kind. Transforms made in a template are frozen, so the one that
        /// moves is made here.
        /// </summary>
        internal static T Transform<T>(UIElement element) where T : Transform, new()
        {
            if (element.RenderTransform is T own && !own.IsFrozen) return own;
            own = new T();
            element.RenderTransform = own;
            return own;
        }

        static ScaleTransform CentredScale(UIElement element)
        {
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            return Transform<ScaleTransform>(element);
        }

        static void Scale(ScaleTransform scale, double from, double to, Duration time, IEasingFunction ease)
        {
            Run(scale, ScaleTransform.ScaleXProperty, from, to, time, ease);
            Run(scale, ScaleTransform.ScaleYProperty, from, to, time, ease);
        }

        /// <summary>
        /// Something new fades in and comes to rest from <paramref name="rise"/> units below its place (negative:
        /// from above). It takes its room at once; only the picture eases in. One still on its way goes on from there.
        /// </summary>
        internal static void Arrive(UIElement element, double rise, Duration time)
        {
            if (!Motion.On(element)) return;
            bool coming = element.HasAnimatedProperties && element.Opacity < 1;
            Run(element, UIElement.OpacityProperty, coming ? element.Opacity : 0, 1, time, Motion.Standard);
            if (rise == 0) return;
            var shift = Transform<TranslateTransform>(element);
            Run(shift, TranslateTransform.YProperty, coming ? shift.Y : rise, 0, time, Motion.Standard);
        }

        /// <summary>
        /// A mark that pops up: it grows the last bit to its size, a touch beyond and back, while it fades in. One
        /// still on its way goes on from there.
        /// </summary>
        internal static void Pop(UIElement mark)
        {
            var scale = CentredScale(mark);
            bool growing = mark.HasAnimatedProperties && scale.HasAnimatedProperties;
            Run(mark, UIElement.OpacityProperty, growing ? mark.Opacity : 0, 1, Motion.SmallTime, Motion.Standard);
            Scale(scale, growing ? scale.ScaleX : PopFrom, 1, Motion.SmallTime, Motion.Spring);
        }

        internal const double PopFrom = 0.5;

        /// <summary>A short shake for an input that was refused; the message beside it says why.</summary>
        internal static void Shake(UIElement element)
        {
            if (!Motion.On(element)) return;
            Run(Transform<TranslateTransform>(element), TranslateTransform.XProperty, 0.0, 0.0, ShakeMotion());
        }

        /// <summary>The way a shake goes: to both sides, less each time, and back to where it started.</summary>
        internal static DoubleAnimationUsingKeyFrames ShakeMotion()
        {
            var shake = Motion.Paced(new DoubleAnimationUsingKeyFrames { Duration = Motion.ShakeTime });
            var at = new[] { 0.0, 0.2, 0.45, 0.7, 1.0 };
            var x = new[] { 0.0, -5.0, 4.0, -2.0, 0.0 };
            for (int i = 0; i < at.Length; i++)
                shake.KeyFrames.Add(new EasingDoubleKeyFrame(x[i], KeyTime.FromPercent(at[i]), Frozen.Of(new SineEase { EasingMode = EasingMode.EaseInOut })));
            return shake;
        }

        /// <summary>
        /// Blends a text to another theme colour. The text ends on the theme's own brush, so it follows a later
        /// change of the theme.
        /// </summary>
        internal static void Recolour(TextBlock text, string key)
        {
            if (!Motion.On(text) || !(text.Foreground is SolidColorBrush old) || !(text.TryFindResource(key) is SolidColorBrush next) ||
                old.Color == next.Color)
            {
                text.SetResourceReference(TextBlock.ForegroundProperty, key);
                return;
            }
            var brush = new SolidColorBrush(old.Color);
            text.Foreground = brush;
            var blend = Motion.Paced(new ColorAnimation(old.Color, next.Color, Motion.ColourTime) { EasingFunction = Motion.Standard });
            Run(brush, SolidColorBrush.ColorProperty, old.Color, next.Color, blend, () =>
            {
                if (text.Foreground == brush) text.SetResourceReference(TextBlock.ForegroundProperty, key);
            });
        }

        /// <summary>
        /// Blends a control's words from a theme colour, or from where an earlier blend is, to the colour its style
        /// gives them now. The style is back in charge at the end.
        /// </summary>
        internal static void BlendForeground(Control control, string fromKey, Duration time)
        {
            var running = control.ReadLocalValue(Control.ForegroundProperty) as SolidColorBrush;
            control.ClearValue(Control.ForegroundProperty);
            if (!Motion.On(control) || !(control.Foreground is SolidColorBrush end)) return;
            var from = running?.Color ?? (control.TryFindResource(fromKey) as SolidColorBrush)?.Color ?? end.Color;
            if (from == end.Color) return;
            var brush = new SolidColorBrush(from);
            control.Foreground = brush;
            var blend = Motion.Paced(new ColorAnimation(from, end.Color, time) { EasingFunction = Motion.Standard });
            Run(brush, SolidColorBrush.ColorProperty, from, end.Color, blend, () =>
            {
                if (control.ReadLocalValue(Control.ForegroundProperty) == brush) control.ClearValue(Control.ForegroundProperty);
            });
        }

        // ---- press ----

        /// <summary>Set by the button styles while the button is pressed: its face dips a little and comes back.</summary>
        public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
            "Pressed", typeof(bool), typeof(Effects), new PropertyMetadata(false, OnPressedChanged));

        public static bool GetPressed(DependencyObject o) => (bool)o.GetValue(PressedProperty);
        public static void SetPressed(DependencyObject o, bool value) => o.SetValue(PressedProperty, value);

        /// <summary>
        /// How far each side edge moves in while pressed, in units, so a wide button dips no further than a narrow
        /// one; 0 for arrows, which repeat many times a second and mark where a rolling text is cut off.
        /// </summary>
        public static readonly DependencyProperty PressDepthProperty = DependencyProperty.RegisterAttached(
            "PressDepth", typeof(double), typeof(Effects), new PropertyMetadata(2.0));

        public static double GetPressDepth(DependencyObject o) => (double)o.GetValue(PressDepthProperty);
        public static void SetPressDepth(DependencyObject o, double value) => o.SetValue(PressDepthProperty, value);

        /// <summary>The smallest size a pressed face shrinks to.</summary>
        internal const double SmallestDip = 0.95;

        /// <summary>The template part that dips; without one the whole face does.</summary>
        internal const string DipPart = "Dip";

        internal static double DipScale(double width, double depth) =>
            width <= 0 || depth <= 0 ? 1 : Math.Max(SmallestDip, 1 - 2 * depth / width);

        // The face inside the control shrinks, never the control: a click on the very edge still counts.
        internal static FrameworkElement Face(Control control) =>
            control.Template?.FindName(DipPart, control) as FrameworkElement ??
            (VisualTreeHelper.GetChildrenCount(control) > 0 ? VisualTreeHelper.GetChild(control, 0) as FrameworkElement : null);

        static void OnPressedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Control control) || GetPressDepth(control) <= 0) return;
            var face = Face(control);
            if (face == null) return;
            bool down = (bool)e.NewValue;
            double to = down && Motion.On(control) ? DipScale(control.ActualWidth, GetPressDepth(control)) : 1;
            var scale = CentredScale(face);
            var time = down ? Motion.PressTime : Motion.ReleaseTime;
            To(control, scale, ScaleTransform.ScaleXProperty, to, time, Motion.Standard);
            To(control, scale, ScaleTransform.ScaleYProperty, to, time, Motion.Standard);
        }

        // ---- check mark ----

        /// <summary>Set by a template on its check mark while it is shown: the mark pops in.</summary>
        public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
            "Shown", typeof(bool), typeof(Effects), new PropertyMetadata(false, OnShownChanged));

        public static bool GetShown(DependencyObject o) => (bool)o.GetValue(ShownProperty);
        public static void SetShown(DependencyObject o, bool value) => o.SetValue(ShownProperty, value);

        static void OnShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // Asked of the control: the mark itself may still be collapsed at this moment.
            if ((bool)e.NewValue && d is FrameworkElement mark && mark.TemplatedParent is UIElement control && Motion.On(control))
                Pop(mark);
        }

        // ---- menus ----

        /// <summary>Set by the menu style: an opening menu grows out of the point that was clicked.</summary>
        public static readonly DependencyProperty GrowsProperty = DependencyProperty.RegisterAttached(
            "Grows", typeof(bool), typeof(Effects), new PropertyMetadata(false, OnGrowsChanged));

        public static bool GetGrows(DependencyObject o) => (bool)o.GetValue(GrowsProperty);
        public static void SetGrows(DependencyObject o, bool value) => o.SetValue(GrowsProperty, value);

        internal const double MenuFrom = 0.92;

        static void OnGrowsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is ContextMenu menu)) return;
            menu.Opened -= OnMenuOpened;
            if ((bool)e.NewValue) menu.Opened += OnMenuOpened;
        }

        static void OnMenuOpened(object sender, RoutedEventArgs e)
        {
            var menu = (ContextMenu)sender;
            // A menu is not loaded yet when it opens, so only the setting counts.
            if (!Motion.Allowed || VisualTreeHelper.GetChildrenCount(menu) == 0 ||
                !(VisualTreeHelper.GetChild(menu, 0) is FrameworkElement face)) return;
            var origin = new Point();
            if (PresentationSource.FromVisual(menu) != null && GetCursorPos(out var cursor))
            {
                var pointer = menu.PointFromScreen(new Point(cursor.X, cursor.Y));
                // A menu opened with the keyboard has nothing to do with where the pointer lies.
                var near = new Rect(menu.RenderSize);
                near.Inflate(24, 24);
                if (near.Contains(pointer)) origin = Origin(pointer, menu.RenderSize);
            }
            face.RenderTransformOrigin = origin;
            Run(face, UIElement.OpacityProperty, 0, 1, Motion.MenuTime, Motion.Standard);
            Scale(Transform<ScaleTransform>(face), MenuFrom, 1, Motion.MenuTime, Motion.Standard);
        }

        /// <summary>The point of a menu nearest to the pointer, as shares of its size.</summary>
        internal static Point Origin(Point pointer, Size menu) => new Point(Share(pointer.X, menu.Width), Share(pointer.Y, menu.Height));

        static double Share(double at, double length) => length <= 0 ? 0 : Math.Max(0, Math.Min(1, at / length));

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenPoint { public int X, Y; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetCursorPos(out ScreenPoint point);
    }
}
