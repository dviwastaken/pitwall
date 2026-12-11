using PitWall.Models;

namespace PitWall.Services.Live;

public enum LedZone { Green, Amber, Red }

/// <summary>Vites ışıkları: devir → yanan LED sayısı, LED rengi, yanıp sönme.</summary>
public static class ShiftLightLogic
{
    /// <summary>İlk ışık, vites, yanıp sönme devirleri. Oturumda yoksa kırmızı çizgi × 0.80/0.95/0.98; o da yoksa görülen en yüksek devir.</summary>
    public static (double First, double Shift, double Blink) Thresholds(SessionSummary? session, double maxRpmSeen)
    {
        var redline = session is { RedlineRpm: > 0 } ? session.RedlineRpm : maxRpmSeen;
        if (redline <= 0) return (0, 0, 0);
        var first = session is { ShiftRpmFirst: > 0 } ? session.ShiftRpmFirst : redline * 0.80;
        var shift = session is { ShiftRpmShift: > 0 } ? session.ShiftRpmShift : redline * 0.95;
        var blink = session is { ShiftRpmBlink: > 0 } ? session.ShiftRpmBlink : redline * 0.98;
        shift = Math.Max(shift, first);
        blink = Math.Max(blink, shift);
        return (first, shift, blink);
    }

    /// <summary>Yanan LED sayısı: first'te 0, blink'te hepsi.</summary>
    public static int LitCount(double rpm, double first, double blink, int ledCount)
    {
        if (ledCount <= 0 || first <= 0 || double.IsNaN(rpm) || rpm < first) return 0;
        if (blink <= first || rpm >= blink) return ledCount;
        var frac = (rpm - first) / (blink - first);
        return Math.Clamp((int)Math.Ceiling(frac * ledCount), 1, ledCount);
    }

    public static LedZone Zone(int index, int ledCount)
    {
        var f = (index + 0.5) / Math.Max(1, ledCount);
        return f < 0.45 ? LedZone.Green : f < 0.75 ? LedZone.Amber : LedZone.Red;
    }

    public static bool ShouldBlink(double rpm, double blink) => blink > 0 && rpm >= blink;
}
