using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PitWall.Models;
using PitWall.Services;

namespace PitWall.Controls;

/// <summary>
/// Turun sürüş çizgisini gaz/fren (ya da delta) rengiyle çizer; viraj numaraları ve anlık araç noktası ile.
/// Ekran uzayındaki çizgi (renk bazında dondurulmuş geometri) yalnızca örnekler/viraj/mod/boyut değişince yeniden kurulur;
/// OnRender önbellekteki çizimi ve dinamik noktaları (rakipler, oyuncu) çizer.
/// </summary>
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
    private static readonly Pen CornerPen = FreezePen(new Pen(LabelBrush, 1));
    private static readonly Dictionary<Brush, Pen> LinePens = [];

    private const int DeltaLevels = 12;
    private const double DeltaFullScale = 0.05;   // 1% turluk pencerede bu kadar sn fark = tam renk
    private const double DeltaDeadBand = 0.004;
    private static readonly Brush[] DeltaBrushes = BuildDeltaBrushes();

    private IReadOnlyList<LapSamplePoint> _samples = [];
    private IReadOnlyList<Corner> _corners = [];
    private IReadOnlyList<CarState> _rivals = [];
    private IReadOnlyList<LapSamplePoint>? _deltaLap, _deltaRef;
    private double _carLat, _carLon;
    private bool _hasCar;

    // ---- önbellek ----
    private bool _dirty = true;
    private double _cacheW, _cacheH, _cacheDpi;
    private long _cacheTicks;
    private Drawing? _drawing;
    private Point[] _screen = [];
    private double[] _pcts = [];
    private double _lat0, _lon0, _cos, _minX, _minY, _scale, _offX, _offY;
    private readonly Dictionary<string, FormattedText> _texts = [];
    private bool _hasGeometry;

    public bool HasLine => _samples.Count >= 2 && _samples.Any(s => s.HasPosition);

    public void SetLine(IReadOnlyList<LapSamplePoint>? samples, IReadOnlyList<Corner>? corners)
    {
        var next = samples ?? [];
        // Canlı tur: aynı liste büyüyorsa yeniden kurma sıklığı aşağıda sınırlanır.
        _samples = next;
        _corners = corners ?? [];
        _dirty = true;
        InvalidateVisual();
    }

    /// <summary>Rakipler yalnızca tur yüzdesiyle bilinir; çizgi üzerindeki en yakın noktaya yerleştirilir.</summary>
    public void SetCars(IReadOnlyList<CarState>? cars)
    {
        _rivals = cars ?? [];
        InvalidateVisual();
    }

    /// <summary>
    /// Delta modu: çizgiyi <paramref name="lap"/> turunun <paramref name="reference"/>'a göre yerel zaman kazancı/kaybıyla renklendirir
    /// (yeşil = kazanç, kırmızı = kayıp). İkisinden biri null ise normal gaz/fren moduna döner. SÖZLEŞME.
    /// </summary>
    public void SetDeltaMode(IReadOnlyList<LapSamplePoint>? lap, IReadOnlyList<LapSamplePoint>? reference)
    {
        if (lap != null && reference != null) { _deltaLap = lap; _deltaRef = reference; }
        else { _deltaLap = null; _deltaRef = null; }
        _dirty = true;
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

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _dirty = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 20 || ActualHeight < 20) return;

        EnsureCache();
        if (!_hasGeometry || _drawing == null) return;
        dc.DrawDrawing(_drawing);

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var r in _rivals)
        {
            if (r.IsPlayer) continue;
            var idx = NearestIndex(r.LapDistPct);
            // Çizgi eksikse (canlı tur henüz tamamlanmadı) rakibi yanlış yere koymak yerine çizme.
            if (idx < 0 || Math.Abs(_pcts[idx] - r.LapDistPct) > 0.01) continue;

            var pos = _screen[idx];
            var fill = r.OnPitRoad ? PitBrush : BrushOf(r.ClassColor);
            dc.DrawEllipse(fill, RivalPen, pos, 8, 8);
            var text = TextOf(r.Number, 9, Brushes.Black, dpi);
            dc.DrawText(text, new Point(pos.X - text.Width / 2, pos.Y - text.Height / 2));
        }

        if (_hasCar)
            dc.DrawEllipse(CarBrush, null, Project(_carLat, _carLon), 6, 6);
    }

    // ------------------------------------------------------------------ önbellek

    private void EnsureCache()
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (!_dirty && _cacheW == ActualWidth && _cacheH == ActualHeight && _cacheDpi == dpi) return;

        // Canlı tur her karede büyür; yeniden kurmayı ~10 Hz ile sınırla (boyut/dpi değişimi hariç).
        var now = Stopwatch.GetTimestamp();
        var sizeSame = _cacheW == ActualWidth && _cacheH == ActualHeight && _cacheDpi == dpi;
        if (_dirty && sizeSame && _hasGeometry && (now - _cacheTicks) * 1000 / Stopwatch.Frequency < 100 && _samples.Count > _screen.Length && _deltaLap == null)
            return;

        if (_cacheDpi != dpi || _texts.Count > 300) _texts.Clear();
        _cacheW = ActualWidth; _cacheH = ActualHeight; _cacheDpi = dpi; _cacheTicks = now;
        _dirty = false;
        Rebuild(dpi);
    }

    private void Rebuild(double dpi)
    {
        _hasGeometry = false;
        _drawing = null;

        var deltaMode = _deltaLap != null && _deltaRef != null && LapMath.HasTiming(_deltaLap) && LapMath.HasTiming(_deltaRef);
        var geo = deltaMode && _deltaLap!.Any(s => s.HasPosition) ? _deltaLap! : _samples;

        var pts = new List<LapSamplePoint>(geo.Count);
        foreach (var s in geo) if (s.HasPosition) pts.Add(s);
        var n = pts.Count;
        if (n < 2) { _screen = []; _pcts = []; return; }

        double sumLat = 0, sumLon = 0;
        foreach (var p in pts) { sumLat += p.Lat; sumLon += p.Lon; }
        _lat0 = sumLat / n; _lon0 = sumLon / n;
        _cos = Math.Cos(_lat0 * Math.PI / 180);

        var px = new double[n]; var py = new double[n];
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        for (var i = 0; i < n; i++)
        {
            px[i] = (pts[i].Lon - _lon0) * _cos; py[i] = -(pts[i].Lat - _lat0);
            if (px[i] < minX) minX = px[i]; if (px[i] > maxX) maxX = px[i];
            if (py[i] < minY) minY = py[i]; if (py[i] > maxY) maxY = py[i];
        }
        var w = Math.Max(maxX - minX, 1e-9);
        var h = Math.Max(maxY - minY, 1e-9);
        const double pad = 28;
        _scale = Math.Min((ActualWidth - 2 * pad) / w, (ActualHeight - 2 * pad) / h);
        _offX = (ActualWidth - w * _scale) / 2;
        _offY = (ActualHeight - h * _scale) / 2;
        _minX = minX; _minY = minY;

        _screen = new Point[n]; _pcts = new double[n];
        for (var i = 0; i < n; i++)
        {
            _screen[i] = new Point(_offX + (px[i] - minX) * _scale, _offY + (py[i] - minY) * _scale);
            _pcts[i] = pts[i].LapDistPct;
        }

        // Her segmentin (i-1 → i) rengi.
        var brushes = new Brush[n];
        if (deltaMode)
        {
            var lap = _deltaLap!; var rf = _deltaRef!;
            double Dt(double pct) => LapMath.Interpolate(lap, Math.Clamp(pct, 0, 1), s => s.ElapsedSeconds)
                                   - LapMath.Interpolate(rf, Math.Clamp(pct, 0, 1), s => s.ElapsedSeconds);
            for (var i = 1; i < n; i++)
            {
                var p = (_pcts[i - 1] + _pcts[i]) / 2;
                // ~%1 tur penceresinde yerel kayıp (+) / kazanç (-).
                var local = Dt(p + 0.005) - Dt(p - 0.005);
                brushes[i] = DeltaBrush(local);
            }
        }
        else
        {
            for (var i = 1; i < n; i++) brushes[i] = ColorFor(pts[i].Throttle, pts[i].Brake);
        }

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var start = 1;
            for (var i = 2; i <= n; i++)
            {
                if (i < n && ReferenceEquals(brushes[i], brushes[start])) continue;
                var geom = new StreamGeometry();
                using (var ctx = geom.Open())
                {
                    ctx.BeginFigure(_screen[start - 1], false, false);
                    for (var k = start; k < i; k++) ctx.LineTo(_screen[k], true, true);
                }
                geom.Freeze();
                dc.DrawGeometry(null, PenOf(brushes[start]), geom);
                start = i;
            }

            foreach (var c in _corners)
            {
                var idx = NearestIndex(c.ApexPct);
                if (idx < 0) continue;
                var pos = _screen[idx];
                dc.DrawEllipse(Brushes.Black, CornerPen, pos, 10, 10);
                var text = TextOf(c.Number.ToString(CultureInfo.InvariantCulture), 11, LabelBrush, dpi);
                dc.DrawText(text, new Point(pos.X - text.Width / 2, pos.Y - text.Height / 2));
            }
        }
        group.Freeze();
        _drawing = group;
        _hasGeometry = true;
    }

    private Point Project(double lat, double lon) =>
        new(_offX + ((lon - _lon0) * _cos - _minX) * _scale, _offY + (-(lat - _lat0) - _minY) * _scale);

    private FormattedText TextOf(string text, double size, Brush brush, double dpi)
    {
        var key = string.Concat(text, "|", size.ToString(CultureInfo.InvariantCulture));
        if (!_texts.TryGetValue(key, out var ft))
            _texts[key] = ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), size, brush, dpi);
        return ft;
    }

    /// <summary>Sıralı yüzde tablosunda en yakın nokta (ikili arama).</summary>
    private int NearestIndex(double pct)
    {
        var a = _pcts;
        if (a.Length == 0) return -1;
        int lo = 0, hi = a.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (a[mid] < pct) lo = mid + 1; else hi = mid;
        }
        if (lo > 0 && Math.Abs(a[lo - 1] - pct) <= Math.Abs(a[lo] - pct)) lo--;
        return lo;
    }

    private static Pen PenOf(Brush b)
    {
        if (!LinePens.TryGetValue(b, out var pen))
        {
            pen = new Pen(b, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            LinePens[b] = pen;
        }
        return pen;
    }

    // ------------------------------------------------------------------ delta renkleri

    private static Brush DeltaBrush(double localSeconds)
    {
        if (double.IsNaN(localSeconds) || Math.Abs(localSeconds) < DeltaDeadBand) return DeltaBrushes[DeltaLevels];
        var t = Math.Min(1, Math.Abs(localSeconds) / DeltaFullScale);
        var level = Math.Clamp((int)Math.Ceiling(t * DeltaLevels), 1, DeltaLevels);
        // + = bu tur yavaş (kayıp, kırmızı), - = hızlı (kazanç, yeşil).
        return localSeconds > 0 ? DeltaBrushes[DeltaLevels + level] : DeltaBrushes[DeltaLevels - level];
    }

    private static Brush[] BuildDeltaBrushes()
    {
        var grey = Color.FromRgb(0x6B, 0x6B, 0x66);
        var green = Color.FromRgb(0x19, 0xC2, 0x70);
        var red = Color.FromRgb(0xF0, 0x4A, 0x4A);
        var all = new Brush[2 * DeltaLevels + 1];
        all[DeltaLevels] = Freeze(grey);
        for (var l = 1; l <= DeltaLevels; l++)
        {
            var t = Math.Pow(l / (double)DeltaLevels, 0.7);
            all[DeltaLevels - l] = Freeze(Mix(grey, green, t));
            all[DeltaLevels + l] = Freeze(Mix(grey, red, t));
        }
        return all;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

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
