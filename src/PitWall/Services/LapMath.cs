using PitWall.Models;

namespace PitWall.Services;

/// <summary>Saf hesaplamalar: örnekleme, delta, CSV. UI ve DB'den bağımsız.</summary>
public static class LapMath
{
    /// <summary>Örnekler LapDistPct'e göre sıralı olmalı. Aralık dışında uç değer döner.</summary>
    public static double Interpolate(IReadOnlyList<LapSamplePoint> samples, double pct, Func<LapSamplePoint, double> selector)
    {
        if (samples.Count == 0) return double.NaN;
        if (pct <= samples[0].LapDistPct) return selector(samples[0]);
        if (pct >= samples[^1].LapDistPct) return selector(samples[^1]);

        int lo = 0, hi = samples.Count - 1;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (samples[mid].LapDistPct <= pct) lo = mid; else hi = mid;
        }

        var a = samples[lo];
        var b = samples[hi];
        var span = b.LapDistPct - a.LapDistPct;
        if (span <= 0) return selector(a);
        var t = (pct - a.LapDistPct) / span;
        return selector(a) + (selector(b) - selector(a)) * t;
    }

    public static bool HasTiming(IReadOnlyList<LapSamplePoint> samples) =>
        samples.Count > 1 && samples[^1].ElapsedSeconds > 0;

    /// <summary>Pozitif = A, B'den yavaş. Zamanlama yoksa boş liste.</summary>
    public static List<(double Pct, double DeltaSeconds)> ComputeDelta(
        IReadOnlyList<LapSamplePoint> a, IReadOnlyList<LapSamplePoint> b, int steps = 200)
    {
        var result = new List<(double, double)>();
        if (!HasTiming(a) || !HasTiming(b)) return result;

        for (var i = 0; i <= steps; i++)
        {
            var pct = i / (double)steps;
            var delta = Interpolate(a, pct, s => s.ElapsedSeconds) - Interpolate(b, pct, s => s.ElapsedSeconds);
            result.Add((pct * 100, delta));
        }
        return result;
    }

    /// <summary>Canlı delta: şimdiki tur süresi − referansın aynı noktadaki süresi.</summary>
    public static double? LiveDelta(IReadOnlyList<LapSamplePoint> reference, double lapDistPct, double currentLapTime)
    {
        if (!HasTiming(reference) || currentLapTime <= 0 || lapDistPct <= 0 || lapDistPct >= 1) return null;
        return currentLapTime - Interpolate(reference, lapDistPct, s => s.ElapsedSeconds);
    }

    public static string ToCsv(IReadOnlyList<LapSamplePoint> samples)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("LapDistPct,ElapsedSeconds,SpeedKph,Throttle,Brake,Rpm,Gear,SteeringAngleDeg");
        foreach (var s in samples)
        {
            sb.AppendLine(string.Join(',',
                s.LapDistPct.ToString("0.####", inv),
                s.ElapsedSeconds.ToString("0.###", inv),
                s.SpeedKph.ToString("0.##", inv),
                s.Throttle.ToString("0.###", inv),
                s.Brake.ToString("0.###", inv),
                s.Rpm.ToString("0", inv),
                s.Gear.ToString(inv),
                s.SteeringAngleDeg.ToString("0.##", inv)));
        }
        return sb.ToString();
    }
}
