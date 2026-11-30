using PitWall.Models;

namespace PitWall.Services;

/// <summary>Bir virajın referans tur üzerinden çıkarılan fren / gaz noktaları.</summary>
public sealed record Corner(
    int Number,
    double ApexPct,
    double EntrySpeedKph,
    double ApexSpeedKph,
    double? BrakePct,
    double PeakBrake,
    double? ThrottlePct)
{
    public string Label => $"V{Number}";
    public string BrakeText => BrakePct is { } b ? $"%{b * 100:F1}" : "—";
    public string PeakText => BrakePct is null ? "—" : $"{PeakBrake * 100:F0}";
    public string ThrottleText => ThrottlePct is { } t ? $"%{t * 100:F1}" : "—";
    public string ApexText => $"{ApexSpeedKph:F0}";
}

public static class CornerAnalysis
{
    private const double BrakeOn = 0.10;
    private const double ThrottleOn = 0.50;

    /// <summary>
    /// Hız profilinden viraj bulur: en az <paramref name="minDropKph"/> düşüp yine o kadar toparlanan her vadi bir virajdır.
    /// Fren başlangıcı apex'ten geriye, gaz noktası apex'ten ileriye doğru bulunur.
    /// </summary>
    public static List<Corner> Detect(IReadOnlyList<LapSamplePoint> samples, double minDropKph = 20)
    {
        var corners = new List<Corner>();
        if (samples.Count < 10) return corners;

        var speed = Smooth(samples.Select(s => s.SpeedKph).ToArray(), 2);

        int peak = 0, min = 0;
        var descending = false;
        for (var i = 1; i < speed.Length; i++)
        {
            var v = speed[i];
            if (!descending)
            {
                if (v > speed[peak]) peak = i;
                else if (speed[peak] - v >= minDropKph) { descending = true; min = i; }
            }
            else if (v < speed[min])
            {
                min = i;
            }
            else if (v - speed[min] >= minDropKph)
            {
                corners.Add(Build(samples, speed, corners.Count + 1, peak, min, i));
                descending = false;
                peak = i;
            }
        }

        return corners;
    }

    private static Corner Build(IReadOnlyList<LapSamplePoint> s, double[] speed, int number, int peak, int apex, int exit)
    {
        // Fren bölgesi: tepe ile apex arasındaki son fren noktasından geriye doğru süren kesintisiz bölge.
        var brakeEnd = -1;
        for (var k = apex; k >= peak; k--)
        {
            if (s[k].Brake >= BrakeOn) { brakeEnd = k; break; }
        }

        double? brakePct = null;
        var peakBrake = 0.0;
        if (brakeEnd >= 0)
        {
            var start = brakeEnd;
            while (start - 1 >= peak && s[start - 1].Brake >= BrakeOn) start--;
            brakePct = s[start].LapDistPct;
            for (var k = start; k <= brakeEnd; k++) peakBrake = Math.Max(peakBrake, s[k].Brake);
        }

        double? throttlePct = null;
        for (var k = apex; k <= exit; k++)
        {
            if (s[k].Throttle >= ThrottleOn && s[k].Brake < BrakeOn) { throttlePct = s[k].LapDistPct; break; }
        }

        return new Corner(number, s[apex].LapDistPct, speed[peak], speed[apex], brakePct, peakBrake, throttlePct);
    }

    private static double[] Smooth(double[] values, int radius)
    {
        var result = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var from = Math.Max(0, i - radius);
            var to = Math.Min(values.Length - 1, i + radius);
            double sum = 0;
            for (var k = from; k <= to; k++) sum += values[k];
            result[i] = sum / (to - from + 1);
        }
        return result;
    }

    /// <summary>
    /// Anlık konuma göre ilk yaklaşan virajı ve ne yapılacağını verir.
    /// Fren noktasına <paramref name="warnPct"/> kala "Fren", apex sonrası gaz noktasına kadar "Gaz", aksi halde "Hazır".
    /// </summary>
    public static (Corner Corner, CornerPhase Phase)? NextHint(IReadOnlyList<Corner> corners, double lapPct, double warnPct = 0.02)
    {
        if (corners.Count == 0) return null;

        // Fren bölgesindeyse fren, apex sonrası gaz noktasına kadar gaz öner.
        foreach (var c in corners)
        {
            if (c.BrakePct is { } bp && lapPct >= bp && lapPct < c.ApexPct)
                return (c, CornerPhase.Brake);
            if (c.ThrottlePct is { } t && lapPct >= c.ApexPct && lapPct < t)
                return (c, CornerPhase.Throttle);
        }

        // Aksi halde ileride (tur sonunda başa sararak) ilk virajın fren noktasına bak.
        Corner? best = null;
        var bestGap = double.MaxValue;
        foreach (var c in corners)
        {
            var target = c.BrakePct ?? c.ApexPct;
            var gap = target - lapPct;
            if (gap < 0) gap += 1;
            if (gap < bestGap) { bestGap = gap; best = c; }
        }

        if (best == null) return null;
        return (best, bestGap <= warnPct ? CornerPhase.Brake : CornerPhase.Ready);
    }
}

public enum CornerPhase { Ready, Brake, Throttle }
