using System.Windows;
using System.Windows.Media;
using PitWall.Models;
using PitWall.Services.Live;

namespace PitWall.Controls.Dashboard;

/// <summary>4 lastik kutusu (LF RF / LR RR): L/M/R sıcaklık hücreleri, aşınma %, basınç kPa.</summary>
public sealed class TireView : FrameworkElement
{
    private static readonly string[] Names = ["LF", "RF", "LR", "RR"];
    private TireSet? _set;

    public TireView() { MinHeight = 120; }

    public void SetTires(TireSet? set) { _set = set; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 60 || h < 60) return;
        const double gap = 8;
        var bw = (w - gap) / 2; var bh = (h - gap) / 2;
        var corners = _set?.All;
        for (var i = 0; i < 4; i++)
        {
            var x = (i % 2) * (bw + gap); var y = (i / 2) * (bh + gap);
            Corner(dc, new Rect(x, y, bw, bh), Names[i], corners != null ? corners[i] : null);
        }
    }

    private void Corner(DrawingContext dc, Rect r, string name, TireCorner? t)
    {
        dc.DrawRoundedRectangle(DashPalette.Track, null, r, 5, 5);
        var has = t != null && (t.HasTemps || t.PressureKpa > 0);
        var cellH = r.Height * 0.52;
        var cellW = (r.Width - 12) / 3;
        double[] temps = t == null ? [0, 0, 0] : [t.TempL, t.TempM, t.TempR];
        for (var k = 0; k < 3; k++)
        {
            var col = TireColor.Temp(temps[k]);
            var cell = new Rect(r.X + 4 + k * (cellW + 2), r.Y + 4, cellW, cellH);
            dc.DrawRoundedRectangle(DashPalette.B(col), null, cell, 3, 3);
            if (temps[k] > 0)
            {
                var ft = DashPalette.Text(this, temps[k].ToString("0"), 11, DashPalette.White, FontWeights.SemiBold);
                dc.DrawText(ft, new Point(cell.X + (cell.Width - ft.Width) / 2, cell.Y + (cell.Height - ft.Height) / 2));
            }
        }
        var lab = DashPalette.Text(this, name, 10, DashPalette.Dim);
        dc.DrawText(lab, new Point(r.X + 6, r.Y + cellH + 8));
        string wear = "—", pres = "—";
        Brush wearBrush = DashPalette.Dim;
        if (has && t != null)
        {
            if (t.WearMin > 0) { wear = $"{t.WearMin * 100:0}%"; wearBrush = DashPalette.B(TireColor.Wear(t.WearMin)); }
            if (t.PressureKpa > 0) pres = $"{t.PressureKpa:0}";
        }
        var wt = DashPalette.Text(this, wear, 13, wearBrush, FontWeights.SemiBold);
        dc.DrawText(wt, new Point(r.X + 32, r.Y + cellH + 6));
        var pt = DashPalette.Text(this, pres, 12, DashPalette.Muted);
        dc.DrawText(pt, new Point(r.Right - pt.Width - 6, r.Y + cellH + 7));
    }
}
