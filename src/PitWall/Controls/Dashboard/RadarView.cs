using System.Windows;
using System.Windows.Media;
using PitWall.Services.Live;

namespace PitWall.Controls.Dashboard;

/// <summary>Kuşbakışı spotter: oyuncu ortada, ileri yukarı; ±40 m, yan şeritler CarLeftRight'tan.</summary>
public sealed class RadarView : FrameworkElement
{
    private const double CarLen = 4.6;
    private static readonly Brush NearBrush = DashPalette.B(DashPalette.AmberC);
    private static readonly Brush FarBrush = DashPalette.B(Color.FromRgb(0x8A, 0x9B, 0xB4));
    private static readonly Brush PlayerBrush = DashPalette.B(Color.FromRgb(0x39, 0x87, 0xE5));
    private static readonly Brush GlowBrush = DashPalette.B(DashPalette.RedC, 0x40);
    private static readonly Geometry Chevron = MakeChevron();

    private RadarBlip[] _blips = [];
    private int _n;
    private bool _left, _right;
    private int _hash;

    private static Geometry MakeChevron()
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, 0), true, true);
            c.LineTo(new Point(-26, -34), true, false);
            c.LineTo(new Point(-26, 34), true, false);
        }
        g.Freeze();
        return g;
    }

    public void SetData(List<RadarBlip> blips, bool left, bool right)
    {
        var h = HashCode.Combine(left, right, blips.Count);
        for (var i = 0; i < blips.Count; i++) h = HashCode.Combine(h, blips[i].CarIdx, (int)(blips[i].Meters * 4));
        if (h == _hash && _n == blips.Count) return;
        _hash = h;
        if (_blips.Length < blips.Count) _blips = new RadarBlip[Math.Max(8, blips.Count * 2)];
        for (var i = 0; i < blips.Count; i++) _blips[i] = blips[i];
        _n = blips.Count; _left = left; _right = right;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w <= 40 || h <= 40) return;
        var laneW = Math.Min(w / 3.2, 46);
        var cx = w / 2; var cy = h / 2;
        var scale = (h / 2 - 6) / RadarLogic.RangeM;
        var carH = CarLen * scale;
        var carW = laneW * 0.72;

        dc.DrawRoundedRectangle(DashPalette.Track, null, new Rect(cx - laneW * 1.5, 0, laneW * 3, h), 6, 6);
        foreach (var m in new[] { -20.0, 20.0 })
            dc.DrawLine(DashPalette.DimPen, new Point(cx - laneW * 1.5, cy - m * scale), new Point(cx + laneW * 1.5, cy - m * scale));
        dc.DrawLine(DashPalette.LinePen, new Point(cx - laneW * 0.5, 0), new Point(cx - laneW * 0.5, h));
        dc.DrawLine(DashPalette.LinePen, new Point(cx + laneW * 0.5, 0), new Point(cx + laneW * 0.5, h));

        for (var i = 0; i < _n; i++)
        {
            var b = _blips[i];
            var y = cy - b.Meters * scale;
            var brush = b.Overlap ? DashPalette.Red : Math.Abs(b.Meters) < 15 ? NearBrush : FarBrush;
            dc.DrawRoundedRectangle(brush, null, new Rect(cx - carW / 2, y - carH / 2, carW, carH), 3, 3);
        }

        if (_left) SideCar(dc, cx - laneW, cy, carW, carH, laneW, -1);
        if (_right) SideCar(dc, cx + laneW, cy, carW, carH, laneW, 1);

        dc.DrawRoundedRectangle(PlayerBrush, null, new Rect(cx - carW / 2, cy - carH / 2, carW, carH), 3, 3);
    }

    private static void SideCar(DrawingContext dc, double x, double cy, double carW, double carH, double laneW, int dir)
    {
        dc.DrawRoundedRectangle(GlowBrush, null, new Rect(x - laneW / 2, cy - carH * 1.4, laneW, carH * 2.8), 6, 6);
        dc.DrawRoundedRectangle(DashPalette.Red, null, new Rect(x - carW / 2, cy - carH / 2, carW, carH), 3, 3);
        // Büyük şerit okları (dışarıya doğru ok).
        dc.PushTransform(new TranslateTransform(x + dir * (laneW * 0.5 + 24), cy));
        dc.PushTransform(new ScaleTransform(-dir, 1));
        dc.DrawGeometry(DashPalette.Red, null, Chevron);
        dc.Pop(); dc.Pop();
    }
}
