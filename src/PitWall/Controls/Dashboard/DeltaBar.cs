using System.Windows;
using System.Windows.Media;

namespace PitWall.Controls.Dashboard;

/// <summary>Ortalı yatay delta çubuğu (±1 s): yeşil = önde, kırmızı = geride.</summary>
public sealed class DeltaBar : FrameworkElement
{
    public const double Range = 1.0;
    private double _delta = double.NaN;
    private int _q = int.MinValue;

    public DeltaBar() { Height = 26; }

    public void SetDelta(double delta)
    {
        var q = double.IsNaN(delta) ? int.MinValue : (int)Math.Round(Math.Clamp(delta, -Range, Range) * 500);
        _delta = delta;
        if (q == _q) return;
        _q = q;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRoundedRectangle(DashPalette.Track, null, new Rect(0, 0, w, h), 4, 4);
        var cx = w / 2;
        for (var i = 1; i < 4; i++)
        {
            var x = cx + (i / 4.0) * cx;
            dc.DrawLine(DashPalette.DimPen, new Point(x, h * 0.3), new Point(x, h * 0.7));
            dc.DrawLine(DashPalette.DimPen, new Point(w - x, h * 0.3), new Point(w - x, h * 0.7));
        }
        if (!double.IsNaN(_delta))
        {
            var d = Math.Clamp(_delta, -Range, Range);
            var len = Math.Abs(d) / Range * cx;
            var brush = d <= 0 ? DashPalette.Green : DashPalette.Red;
            // Negatif delta (önde) sağa, pozitif (geride) sola uzar.
            var x0 = d <= 0 ? cx : cx - len;
            dc.DrawRoundedRectangle(brush, null, new Rect(x0, 3, Math.Max(len, 1), h - 6), 3, 3);
        }
        dc.DrawLine(new Pen(DashPalette.White, 2), new Point(cx, 0), new Point(cx, h));
    }
}
