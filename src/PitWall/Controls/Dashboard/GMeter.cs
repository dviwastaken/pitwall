using System.Windows;
using System.Windows.Media;

namespace PitWall.Controls.Dashboard;

/// <summary>Sürtünme çemberi: 1 g / 2 g halkaları, 1.5 sn solan iz, anlık nokta.</summary>
public sealed class GMeter : FrameworkElement
{
    private const int Cap = 64;
    private const double TrailMs = 1500;
    private const double MaxG = 2.0;
    private static readonly Brush[] TrailBrush = Enumerable.Range(0, 8)
        .Select(i => DashPalette.B(DashPalette.BlueC, (byte)(25 + i * 28))).ToArray();
    private static readonly Pen RingPen = DashPalette.P(Color.FromRgb(0x3A, 0x3A, 0x37), 1);

    private readonly double[] _x = new double[Cap], _y = new double[Cap];
    private readonly long[] _t = new long[Cap];
    private int _head, _count;

    /// <summary>Yanal g (sağa/sola) ve boylamsal g (+ ivme = yukarı). Yanal işaret: iRacing +sol; nokta ivme yönüne gider.</summary>
    public void Push(double latG, double longG)
    {
        if (double.IsNaN(latG) || double.IsNaN(longG)) return;
        _x[_head] = -latG; _y[_head] = longG; _t[_head] = Environment.TickCount64;
        _head = (_head + 1) % Cap;
        if (_count < Cap) _count++;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var R = Math.Min(w, h) / 2 - 4;
        if (R <= 4) return;
        var c = new Point(w / 2, h / 2);
        var scale = R / MaxG;
        dc.DrawEllipse(DashPalette.Track, RingPen, c, R, R);
        dc.DrawEllipse(null, RingPen, c, scale, scale);
        dc.DrawLine(RingPen, new Point(c.X - R, c.Y), new Point(c.X + R, c.Y));
        dc.DrawLine(RingPen, new Point(c.X, c.Y - R), new Point(c.X, c.Y + R));
        if (_count == 0) return;
        var now = Environment.TickCount64;
        for (var k = 0; k < _count - 1; k++)
        {
            var i = (_head - 1 - k + Cap) % Cap;
            var age = now - _t[i];
            if (age > TrailMs) break;
            var level = Math.Clamp((int)((1 - age / TrailMs) * 7.99), 0, 7);
            dc.DrawEllipse(TrailBrush[level], null, Pt(c, i, scale), 3, 3);
        }
        var last = (_head - 1 + Cap) % Cap;
        var p = Pt(c, last, scale);
        var over = Math.Sqrt(_x[last] * _x[last] + _y[last] * _y[last]) > 1.0;
        dc.DrawEllipse(over ? DashPalette.Amber : DashPalette.White, null, p, 6, 6);
    }

    private Point Pt(Point c, int i, double scale)
    {
        var x = Math.Clamp(_x[i], -MaxG * 1.1, MaxG * 1.1) * scale;
        var y = -Math.Clamp(_y[i], -MaxG * 1.1, MaxG * 1.1) * scale;
        return new Point(c.X + x, c.Y + y);
    }
}
