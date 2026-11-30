using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PitWall.Models;
using PitWall.Services;

namespace PitWall.Controls;

/// <summary>Turun sürüş çizgisini gaz/fren rengiyle çizer; viraj numaraları ve anlık araç noktası ile.</summary>
public sealed class DrivingLineView : FrameworkElement
{
    private static readonly Brush ThrottleBrush = Freeze(Color.FromRgb(0x19, 0x9E, 0x70));
    private static readonly Brush PartialBrush = Freeze(Color.FromRgb(0x39, 0x87, 0xE5));
    private static readonly Brush BrakeBrush = Freeze(Color.FromRgb(0xE6, 0x67, 0x67));
    private static readonly Brush CoastBrush = Freeze(Color.FromRgb(0x6B, 0x6B, 0x66));
    private static readonly Brush LabelBrush = Freeze(Color.FromRgb(0xC3, 0xC2, 0xB7));
    private static readonly Brush CarBrush = Freeze(Colors.White);
    private static readonly Brush PitBrush = Freeze(Color.FromRgb(0xE5, 0xA9, 0x39));
    private static readonly Pen RivalPen = FreezePen(new Pen(Brushes.Black, 1));
    private static readonly Dictionary<int, Brush> ClassBrushes = [];
    private static readonly Pen CornerPen = new(LabelBrush, 1);

    private IReadOnlyList<LapSamplePoint> _samples = [];
    private IReadOnlyList<Corner> _corners = [];
    private IReadOnlyList<CarState> _rivals = [];
    private double _carLat, _carLon;
    private bool _hasCar;

    public bool HasLine => _samples.Count >= 2 && _samples.Any(s => s.HasPosition);

    public void SetLine(IReadOnlyList<LapSamplePoint>? samples, IReadOnlyList<Corner>? corners)
    {
        _samples = samples ?? [];
        _corners = corners ?? [];
        InvalidateVisual();
    }

    /// <summary>Rakipler yalnızca tur yüzdesiyle bilinir; çizgi üzerindeki en yakın noktaya yerleştirilir.</summary>
    public void SetCars(IReadOnlyList<CarState>? cars)
    {
        _rivals = cars ?? [];
        InvalidateVisual();
    }

    public void SetCar(double lat, double lon)
    {
        _hasCar = lat != 0 || lon != 0;
        _carLat = lat;
        _carLon = lon;
        InvalidateVisual();
    }

    /// <summary>Gaz/fren değerinden çizgi rengi. Fren önce gelir.</summary>
    public static Brush ColorFor(double throttle, double brake)
    {
        if (brake >= 0.05) return BrakeBrush;
        if (throttle >= 0.9) return ThrottleBrush;
        if (throttle >= 0.2) return PartialBrush;
        return CoastBrush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        var pts = _samples.Where(s => s.HasPosition).ToList();
        if (pts.Count < 2 || ActualWidth < 20 || ActualHeight < 20) return;

        var lat0 = pts.Average(p => p.Lat);
        var lon0 = pts.Average(p => p.Lon);
        var cos = Math.Cos(lat0 * Math.PI / 180);

        (double X, double Y) Project(double lat, double lon) => ((lon - lon0) * cos, -(lat - lat0));

        var proj = pts.Select(p => Project(p.Lat, p.Lon)).ToList();
        double minX = proj.Min(p => p.X), maxX = proj.Max(p => p.X);
        double minY = proj.Min(p => p.Y), maxY = proj.Max(p => p.Y);
        var w = Math.Max(maxX - minX, 1e-9);
        var h = Math.Max(maxY - minY, 1e-9);

        const double pad = 28;
        var scale = Math.Min((ActualWidth - 2 * pad) / w, (ActualHeight - 2 * pad) / h);
        var offX = (ActualWidth - w * scale) / 2;
        var offY = (ActualHeight - h * scale) / 2;

        Point ToScreen((double X, double Y) p) => new(offX + (p.X - minX) * scale, offY + (p.Y - minY) * scale);

        // Renk bazında kalem önbelleği: segmentler tek tek kalemle çizilir.
        var pens = new Dictionary<Brush, Pen>();
        Pen PenOf(Brush b)
        {
            if (!pens.TryGetValue(b, out var pen))
            {
                pen = new Pen(b, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                pens[b] = pen;
            }
            return pen;
        }

        for (var i = 1; i < pts.Count; i++)
        {
            var b = pts[i];
            dc.DrawLine(PenOf(ColorFor(b.Throttle, b.Brake)), ToScreen(proj[i - 1]), ToScreen(proj[i]));
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var c in _corners)
        {
            var idx = NearestIndex(pts, c.ApexPct);
            if (idx < 0) continue;
            var pos = ToScreen(proj[idx]);
            dc.DrawEllipse(Brushes.Black, CornerPen, pos, 10, 10);
            var text = new FormattedText(c.Number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, LabelBrush, dpi);
            dc.DrawText(text, new Point(pos.X - text.Width / 2, pos.Y - text.Height / 2));
        }

        foreach (var r in _rivals)
        {
            if (r.IsPlayer) continue;
            var idx = NearestIndex(pts, r.LapDistPct);
            // Çizgi eksikse (canlı tur henüz tamamlanmadı) rakibi yanlış yere koymak yerine çizme.
            if (idx < 0 || Math.Abs(pts[idx].LapDistPct - r.LapDistPct) > 0.01) continue;

            var pos = ToScreen(proj[idx]);
            var fill = r.OnPitRoad ? PitBrush : BrushOf(r.ClassColor);
            dc.DrawEllipse(fill, RivalPen, pos, 8, 8);
            var text = new FormattedText(r.Number, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 9, Brushes.Black, dpi);
            dc.DrawText(text, new Point(pos.X - text.Width / 2, pos.Y - text.Height / 2));
        }

        if (_hasCar)
        {
            var car = ToScreen(Project(_carLat, _carLon));
            dc.DrawEllipse(CarBrush, null, car, 6, 6);
        }
    }

    private static int NearestIndex(List<LapSamplePoint> pts, double pct)
    {
        var best = -1;
        var bestDist = double.MaxValue;
        for (var i = 0; i < pts.Count; i++)
        {
            var d = Math.Abs(pts[i].LapDistPct - pct);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    public static Brush BrushOf(int rgb)
    {
        if (!ClassBrushes.TryGetValue(rgb, out var b))
            ClassBrushes[rgb] = b = Freeze(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        return b;
    }

    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
