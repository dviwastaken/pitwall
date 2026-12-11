using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PitWall.Controls.Dashboard;

/// <summary>Panel kontrollerinin ortak donmuş fırça/kalem/yazı yardımcıları.</summary>
internal static class DashPalette
{
    public static readonly Color GreenC = Color.FromRgb(0x19, 0x9E, 0x70);
    public static readonly Color RedC = Color.FromRgb(0xE6, 0x67, 0x67);
    public static readonly Color BlueC = Color.FromRgb(0x39, 0x87, 0xE5);
    public static readonly Color AmberC = Color.FromRgb(0xE5, 0xA9, 0x39);
    public static readonly Color PurpleC = Color.FromRgb(0xA1, 0x5D, 0xE5);

    public static readonly Brush Green = B(GreenC), Red = B(RedC), Blue = B(BlueC), Amber = B(AmberC), Purple = B(PurpleC);
    public static readonly Brush Track = B(Color.FromRgb(0x1B, 0x1B, 0x1A));
    public static readonly Brush Line = B(Color.FromRgb(0x2C, 0x2C, 0x2A));
    public static readonly Brush Dim = B(Color.FromRgb(0x6B, 0x6B, 0x66));
    public static readonly Brush Muted = B(Color.FromRgb(0xC3, 0xC2, 0xB7));
    public static readonly Brush White = B(Colors.White);
    public static readonly Pen LinePen = P(Color.FromRgb(0x2C, 0x2C, 0x2A), 1);
    public static readonly Pen DimPen = P(Color.FromRgb(0x3A, 0x3A, 0x37), 1);

    public static Brush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    public static Brush B(Color c, byte alpha) => B(Color.FromArgb(alpha, c.R, c.G, c.B));
    public static Pen P(Color c, double w) { var p = new Pen(B(c), w); p.Freeze(); return p; }

    public static FormattedText Text(FrameworkElement owner, string s, double size, Brush brush, FontWeight? weight = null)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(owner).PixelsPerDip);
        return ft;
    }
}
