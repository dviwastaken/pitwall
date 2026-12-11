using System.Windows;
using System.Windows.Media;

namespace PitWall.Controls.Dashboard;

/// <summary>Dikey pedal çubukları (debriyaj, fren, gaz) + FFB çubuğu ve kırpma lambası.</summary>
public sealed class InputBars : FrameworkElement
{
    private static readonly Brush Clutch = DashPalette.Blue;
    private static readonly Brush Abs = DashPalette.B(Color.FromRgb(0xF2, 0xD0, 0x3C));
    private static readonly Brush Ffb = DashPalette.B(Color.FromRgb(0x8A, 0x9B, 0xB4));
    private double _clutch, _brake, _throttle, _ffb;
    private bool _abs, _clip;
    private int _q;

    public void Update(double clutch, double brake, double throttle, double ffbPct, bool absActive)
    {
        _clutch = Norm(clutch); _brake = Norm(brake); _throttle = Norm(throttle);
        var f = double.IsNaN(ffbPct) ? 0 : Math.Abs(ffbPct);
        _clip = f >= 1.0; _ffb = Math.Min(f, 1); _abs = absActive;
        var q = HashCode.Combine((int)(_clutch * 100), (int)(_brake * 100), (int)(_throttle * 100), (int)(_ffb * 100), _abs, _clip);
        if (q == _q) return;
        _q = q;
        InvalidateVisual();
    }

    private static double Norm(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w <= 20 || h <= 40) return;
        const double gap = 8, lamp = 12;
        var bw = (w - gap * 3) / 4;
        var top = lamp + 4;
        var bh = h - top;
        Bar(dc, 0, bw, top, bh, _clutch, Clutch);
        Bar(dc, bw + gap, bw, top, bh, _brake, _abs ? Abs : DashPalette.Red);
        Bar(dc, (bw + gap) * 2, bw, top, bh, _throttle, DashPalette.Green);
        Bar(dc, (bw + gap) * 3, bw, top, bh, _ffb, _clip ? DashPalette.Red : Ffb);
        // FFB kırpma lambası
        dc.DrawRoundedRectangle(_clip ? DashPalette.Red : DashPalette.Line, null,
            new Rect((bw + gap) * 3, 0, bw, lamp), 3, 3);
    }

    private static void Bar(DrawingContext dc, double x, double bw, double top, double bh, double v, Brush fill)
    {
        dc.DrawRoundedRectangle(DashPalette.Track, null, new Rect(x, top, bw, bh), 4, 4);
        var fh = v * bh;
        if (fh > 0.5) dc.DrawRoundedRectangle(fill, null, new Rect(x, top + bh - fh, bw, fh), 4, 4);
    }
}
