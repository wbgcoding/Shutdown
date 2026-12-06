using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Media;

namespace Shutdown.Ui
{
    /// <summary>
    /// An icon-font glyph drawn as a vector shape. WPF smooths text only horizontally, so at small sizes the
    /// round bottoms of icons (stopwatch, restart arrow) snap to a flat, jagged pixel row; a shape is smoothed
    /// in both directions. Decorative: hidden from screen readers, the owning control carries the name.
    /// </summary>
    public sealed class IconGlyph : FrameworkElement
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(IconGlyph),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(IconGlyph),
            new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily,
                FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(IconGlyph),
            new FrameworkPropertyMetadata(SystemFonts.MessageFontSize,
                FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(IconGlyph),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>
        /// Extra line weight as a share of the font size: the outline is traced with a pen this wide, so thin icon
        /// font lines read heavier without switching fonts. 0 draws the glyph as the font has it.
        /// </summary>
        public static readonly DependencyProperty WeightProperty = DependencyProperty.Register(
            nameof(Weight), typeof(double), typeof(IconGlyph),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public double Weight { get => (double)GetValue(WeightProperty); set => SetValue(WeightProperty, value); }
        public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
        public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
        public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

        FormattedText Format() => new FormattedText(Text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), FontSize, Foreground,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // The same box a TextBlock would take, so layouts keep their spacing.
        protected override Size MeasureOverride(Size availableSize)
        {
            if (string.IsNullOrEmpty(Text)) return new Size(0, 0);
            var ft = Format();
            return new Size(ft.WidthIncludingTrailingWhitespace, ft.Height);
        }

        /// <summary>The drawn outline of the glyph in its own coordinates, its pen included; empty without text.</summary>
        internal Rect InkBounds
        {
            get
            {
                string text = Text;
                if (string.IsNullOrEmpty(text)) return Rect.Empty;
                // Building the outline is costly and layout asks for it after every pass: keep it until an input changes.
                var family = FontFamily;
                double size = FontSize, weight = Weight;
                if (_inkValid && _inkText == text && _inkFamily == family && _inkSize == size && _inkWeight == weight)
                    return _ink;
                var ink = Format().BuildGeometry(new Point(0, 0)).Bounds;
                if (!ink.IsEmpty)
                {
                    double half = weight * size / 2;
                    ink.Inflate(half, half);
                }
                _ink = ink;
                _inkText = text;
                _inkFamily = family;
                _inkSize = size;
                _inkWeight = weight;
                _inkValid = true;
                return ink;
            }
        }

        Rect _ink;
        string _inkText;
        FontFamily _inkFamily;
        double _inkSize, _inkWeight;
        bool _inkValid;

        protected override void OnRender(DrawingContext dc)
        {
            if (string.IsNullOrEmpty(Text)) return;
            double weight = Weight * FontSize;
            var pen = weight > 0 ? new Pen(Foreground, weight) { LineJoin = PenLineJoin.Round } : null;
            dc.DrawGeometry(Foreground, pen, Format().BuildGeometry(new Point(0, 0)));
        }

        protected override AutomationPeer OnCreateAutomationPeer() => null;
    }
}
