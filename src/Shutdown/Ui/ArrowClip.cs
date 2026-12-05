using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// Clips text that slides between two arrow buttons at the arrow icons themselves, not at the edge of the
    /// text's own area: the text moves on under the buttons and disappears where an icon begins, as if it turned
    /// away behind it.
    /// </summary>
    internal static class ArrowClip
    {
        /// <summary>
        /// The clip in the host's coordinates. Horizontal: from the right edge of the first icon to the left edge of
        /// the second, as tall as the host. Vertical: from the bottom of the first icon to the top of the second, as
        /// wide as the host.
        /// </summary>
        internal static Rect Between(Size host, Rect first, Rect second, Orientation orientation)
        {
            if (first.IsEmpty || second.IsEmpty) return new Rect(host);
            return orientation == Orientation.Horizontal
                ? new Rect(first.Right, 0, Math.Max(0, second.Left - first.Right), host.Height)
                : new Rect(0, first.Bottom, host.Width, Math.Max(0, second.Top - first.Bottom));
        }

        /// <summary>Where an icon's ink lies in the host's coordinates; empty while either is not laid out.</summary>
        internal static Rect InkIn(IconGlyph icon, Visual host)
        {
            if (icon.ActualWidth <= 0 || icon.FindCommonVisualAncestor(host) == null) return Rect.Empty;
            var ink = icon.InkBounds;
            return ink.IsEmpty ? ink : icon.TransformToVisual(host).TransformBounds(ink);
        }

        /// <summary>The clip the host has now, or what it would get right now.</summary>
        internal static Rect For(FrameworkElement host, IconGlyph first, IconGlyph second, Orientation orientation) =>
            Between(host.RenderSize, InkIn(first, host), InkIn(second, host), orientation);

        /// <summary>
        /// Keeps the host clipped at the two icons whenever the layout changes. The clip is one geometry whose
        /// rectangle moves: a new clip would make the host lay out again, and a slide would then cost a layout pass
        /// every frame.
        /// </summary>
        internal static void Attach(FrameworkElement host, IconGlyph first, IconGlyph second, Orientation orientation)
        {
            var clip = new RectangleGeometry();
            host.LayoutUpdated += (s, e) =>
            {
                if (!host.IsVisible) return;
                var rect = For(host, first, second, orientation);
                if (host.Clip != clip) host.Clip = clip;
                else if (Near(rect, clip.Rect)) return;
                clip.Rect = rect;
            };
        }

        // Transforms of a moving parent leave rounding noise far below a pixel; that is no change.
        static bool Near(Rect a, Rect b) =>
            Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01 &&
            Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;
    }
}
