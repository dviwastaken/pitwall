using PitWall.Models;

namespace PitWall.Services.Coaching;

/// <summary>Bir turun örneklerinden ve LapRecord'dan çıkarılan metrikler.</summary>
public sealed record LapMetrics(int LapNumber)
{
    public double CoastS { get; init; }
    /// <summary>0..1.</summary>
    public double FullThrottleFraction { get; init; }
    /// <summary>Vites yükseltme anındaki devirler.</summary>
    public IReadOnlyList<double> UpshiftRpms { get; init; } = [];
    public int LimiterTouches { get; init; }
    public double SteerReversalsPerKm { get; init; }
    public double MaxSpeedKph { get; init; }
    public bool HasSamples { get; init; }

    /// <summary>
    /// Örnekleri sıralar ve ElapsedSeconds'u tur içi süreye çevirir (0'dan başlar, tur süresine ölçeklenir).
    /// Zamanlama yoksa hızdan ve pist uzunluğundan tahmin edilir. &lt; 10 örnekte boş döner.
    /// </summary>
    public static List<LapSamplePoint> Prepare(IReadOnlyList<LapSamplePoint> src, double lapTime, double trackLengthM)
    {
        var s = src.Where(p => p.LapDistPct >= 0 && p.LapDistPct <= 1.0001).OrderBy(p => p.LapDistPct).ToList();
        if (s.Count < 10) return [];

        var t = new double[s.Count];
        if (LapMath.HasTiming(s))
        {
            for (var i = 0; i < s.Count; i++) t[i] = Math.Max(i > 0 ? t[i - 1] : 0, s[i].ElapsedSeconds - s[0].ElapsedSeconds);
        }
        else
        {
            for (var i = 1; i < s.Count; i++)
            {
                var v = Math.Max(1, (s[i].SpeedKph + s[i - 1].SpeedKph) / 2 / 3.6);
                t[i] = t[i - 1] + (s[i].LapDistPct - s[i - 1].LapDistPct) * trackLengthM / v;
            }
        }

        var scale = lapTime > 0 && t[^1] > 0 ? lapTime / t[^1] : 1;
        var result = new List<LapSamplePoint>(s.Count);
        for (var i = 0; i < s.Count; i++) result.Add(s[i] with { ElapsedSeconds = t[i] * scale });
        return result;
    }

    public static LapMetrics From(LapRecord lap, IReadOnlyList<LapSamplePoint>? trace, double trackLengthM, double maxRpm)
    {
        if (trace == null || trace.Count < 10)
            return new LapMetrics(lap.LapNumber)
            {
                CoastS = lap.CoastSeconds,
                FullThrottleFraction = lap.FullThrottlePct,
                MaxSpeedKph = lap.MaxSpeedKph,
            };

        double coast = 0, full = 0, total = 0;
        var upshifts = new List<double>();
        var limiter = 0;
        double limiterRun = 0;
        for (var i = 0; i + 1 < trace.Count; i++)
        {
            var p = trace[i]; var q = trace[i + 1];
            var dt = Math.Max(0, q.ElapsedSeconds - p.ElapsedSeconds);
            total += dt;
            if (p.Throttle < 0.05 && p.Brake < 0.05 && p.SpeedKph > 30) coast += dt;
            if (p.Throttle >= 0.95) full += dt;

            if (p.Gear > 0 && q.Gear > p.Gear)
                upshifts.Add(trace.Skip(Math.Max(0, i - 2)).Take(3).Max(x => x.Rpm));

            if (maxRpm > 0 && p.Rpm >= maxRpm * 0.99)
            {
                limiterRun += dt;
                if (limiterRun >= 0.2 && limiterRun - dt < 0.2) limiter++;
            }
            else limiterRun = 0;
        }

        var km = Math.Max(0.1, trackLengthM / 1000);
        return new LapMetrics(lap.LapNumber)
        {
            CoastS = coast,
            FullThrottleFraction = total > 0 ? full / total : lap.FullThrottlePct,
            UpshiftRpms = upshifts,
            LimiterTouches = limiter,
            SteerReversalsPerKm = Stats.Reversals(trace.Select(x => x.SteeringAngleDeg)) / km,
            MaxSpeedKph = trace.Max(x => x.SpeedKph),
            HasSamples = true,
        };
    }
}
