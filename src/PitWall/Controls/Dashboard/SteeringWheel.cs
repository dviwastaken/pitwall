using System.Windows;
using System.Windows.Media;

namespace PitWall.Controls.Dashboard;

/// <summary>Dönen direksiyon simgesi: simit + üç kol, üstte işaret.</summary>
public sealed class SteeringWheel : FrameworkElement
{
    private static readonly Pen Rim = DashPalette.P(Color.FromRgb(0xC3, 0xC2, 0xB7), 5);
    private static readonly Pen Spoke = DashPalette.P(Color.FromRgb(0x6B, 0x6B, 0x66), 4);
    private static readonly Pen Mark = DashPalette.P(Color.FromRgb(0xE6, 0x67, 0x67), 6);
    private double _deg;

    public void SetAngle(double deg)
    {
        if (double.IsNaN(deg)) deg = 0;
        if (Math.Abs(deg - _deg) < 0.5) return;
        _deg = deg;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var R = Math.Min(ActualWidth, ActualHeight) / 2 - 6;
        if (R < 10) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.PushTransform(new RotateTransform(_deg, c.X, c.Y));
        dc.DrawEllipse(null, Rim, c, R, R);
        dc.DrawLine(Spoke, new Point(c.X - R, c.Y), new Point(c.X + R, c.Y));
        dc.DrawLine(Spoke, c, new Point(c.X, c.Y + R));
        dc.DrawLine(Mark, new Point(c.X, c.Y - R + 3), new Point(c.X, c.Y - R * 0.55));
        dc.Pop();
    }
}
