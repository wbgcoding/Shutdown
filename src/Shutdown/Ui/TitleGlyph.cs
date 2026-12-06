using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// Title bar text centred on its capital letters instead of its line box, so it sits level with the logo beside it.
    /// The line box holds room for descenders, which pushes the visible letters about a pixel below the centre.
    /// A title too wide for the bar ("Herunterfahren: 2 Tage 01:59:58") steps down in size before it is trimmed,
    /// so the seconds of a long countdown stay readable.
    /// </summary>
    public sealed class TitleGlyph : Glyph
    {
        /// <summary>The smallest size a long title shrinks to; below it the style's ellipsis takes over.</summary>
        internal const double MinFontSize = 13;

        double _baseSize;

        // The font comes from the style, which is applied by the time the element is initialized.
        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            _baseSize = FontSize;
            CentreOnCapitals();
        }

        // The glyph stretches across its column, so its own width is the room the title has.
        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            if (info.WidthChanged) FitWidth();
        }

        // TextBlock seals OnPropertyChanged; the metadata override is the hook for a new title. A static callback
        // keeps no window alive, unlike a DependencyPropertyDescriptor handler.
        static TitleGlyph() =>
            TextProperty.OverrideMetadata(typeof(TitleGlyph), new FrameworkPropertyMetadata(
                (d, e) => ((TitleGlyph)d).FitWidth()));

        void FitWidth()
        {
            double width = ActualWidth;
            if (_baseSize <= 0 || width <= 0) return;
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double size = _baseSize;
            // Half steps keep each change small, should a ticking digit tip the title over the edge.
            while (size > MinFontSize && TextWidth(typeface, size, dip) > width) size -= 0.5;
            if (size == FontSize) return;
            SetCurrentValue(FontSizeProperty, size);
            CentreOnCapitals();
        }

        double TextWidth(Typeface typeface, double size, double dip)
        {
            var text = new FormattedText(Text ?? "", CultureInfo.CurrentUICulture, FlowDirection, typeface, size,
                Brushes.Black, dip);
            return text.WidthIncludingTrailingWhitespace;
        }

        void CentreOnCapitals()
        {
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            if (!typeface.TryGetGlyphTypeface(out var glyphs)) return;
            double line = FontFamily.LineSpacing * FontSize;
            double capCentre = (FontFamily.Baseline - glyphs.CapsHeight / 2) * FontSize;
            // With VerticalAlignment="Center", a bottom margin of twice the offset moves the text up by the offset.
            Margin = new Thickness(0, 0, 0, 2 * (capCentre - line / 2));
        }
    }
}
