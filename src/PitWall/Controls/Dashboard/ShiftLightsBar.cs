using System.Windows;
using System.Windows.Media;
using PitWall.Models;
using PitWall.Services.Live;

namespace PitWall.Controls.Dashboard;

/// <summary>Vites ışıkları: yeşil → amber → kırmızı LED'ler, blink devrinde hepsi yanıp söner (~8 Hz).</summary>
public sealed class ShiftLightsBar : FrameworkElement
{
    public const int LedCount = 14;
    private static readonly Brush[] OnBrush = [DashPalette.Green, DashPalette.Amber, DashPalette.Red];
    private static readonly Brush[] OffBrush =
    [
        DashPalette.B(DashPalette.GreenC, 0x38), DashPalette.B(DashPalette.AmberC, 0x38), DashPalette.B(DashPalette.RedC, 0x38),
    ];

    private double _maxRpm;
    private int _lit;
    private bool _blinking, _phaseOn = true;

    public ShiftLightsBar() { Height = 24; }

    public void Update(double rpm, SessionSummary? session)
    {
        if (rpm > _maxRpm) _maxRpm = rpm;
        var (first, _, blink) = ShiftLightLogic.Thresholds(session, _maxRpm);
        var lit = ShiftLightLogic.LitCount(rpm, first, blink, LedCount);
        var blinking = ShiftLightLogic.ShouldBlink(rpm, blink);
        var phase = !blinking || (Environment.TickCount64 / 62) % 2 == 0;
        if (lit == _lit && blinking == _blinking && phase == _phaseOn) return;
        _lit = lit; _blinking = blinking; _phaseOn = phase;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var slot = w / LedCount;
        var r = Math.Max(2, Math.Min(h / 2, slot / 2) - 2);
        for (var i = 0; i < LedCount; i++)
        {
            var z = (int)ShiftLightLogic.Zone(i, LedCount);
            var on = i < _lit && (!_blinking || _phaseOn);
            dc.DrawRoundedRectangle(on ? OnBrush[z] : OffBrush[z], null,
                new Rect(i * slot + 2, h / 2 - r, Math.Max(1, slot - 4), r * 2), 4, 4);
        }
    }
}
