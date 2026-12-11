using PitWall.Models;

namespace PitWall.Services.Coaching;

/// <summary>Bir turda bir virajın segmentinden çıkarılan metrikler. Bulunamayan değerler NaN.</summary>
public sealed record CornerMetrics(string Label, double SegmentS)
{
    /// <summary>Referans apex'ten kaç metre önce frene basıldı (büyük = erken); frensizse NaN.</summary>
    public double BrakeM { get; init; } = double.NaN;
    public double BrakeStartPct { get; init; } = double.NaN;
    public double PeakBrake { get; init; }
    public double BrakeReleasePct { get; init; } = double.NaN;
    /// <summary>Tepe sonrası, direksiyon &gt; 15° iken fren basıncının kademeli azaldığı kesir, 0..1.</summary>
    public double TrailQuality { get; init; }
    public double MinSpeedKph { get; init; }
    public double MinSpeedPct { get; init; }
    public double ThrottlePickupPct { get; init; } = double.NaN;
    /// <summary>Referans apex'ten kaç metre sonra gaz ≥ 0,20 (büyük = geç).</summary>
    public double ThrottleM { get; init; } = double.NaN;
    public double FullThrottlePct { get; init; } = double.NaN;
    public double CoastS { get; init; }
    public double ExitSpeedKph { get; init; }
    public int GearAtMin { get; init; }
    public int SteerReversals { get; init; }

    private const double BrakeOn = 0.10;

    /// <summary>
    /// <paramref name="trace"/> LapDistPct'e göre sıralı, ElapsedSeconds tur içi süre olan örnekler
    /// (<see cref="LapMetrics.Prepare"/>). Segment [a,b] (b &lt; a ise S/F'yi sarar).
    /// </summary>
    public static CornerMetrics? Compute(IReadOnlyList<LapSamplePoint> trace, Corner corner, double a, double b, double trackLengthM)
    {
        if (trace.Count < 10) return null;
        var ix = SegmentIndices(trace, a, b);
        if (ix.Count < 3) return null;

        var segS = SegmentTime(trace, a, b);
        var apexPos = 0;
        for (var k = 1; k < ix.Count; k++) if (trace[ix[k]].SpeedKph < trace[ix[apexPos]].SpeedKph) apexPos = k;
        var apex = trace[ix[apexPos]];

        // Fren bölgesi: apex'ten geriye ilk fren, oradan geriye/ileriye kesintisiz bölge.
        var bp = -1;
        for (var k = apexPos; k >= 0; k--) if (trace[ix[k]].Brake >= BrakeOn) { bp = k; break; }
        double brakeM = double.NaN, brakeStart = double.NaN, release = double.NaN, peak = 0, trail = 0;
        if (bp >= 0)
        {
            var st = bp; while (st - 1 >= 0 && trace[ix[st - 1]].Brake >= BrakeOn) st--;
            var en = bp; while (en + 1 < ix.Count && trace[ix[en + 1]].Brake >= BrakeOn) en++;
            var peakPos = st;
            for (var k = st; k <= en; k++)
                if (trace[ix[k]].Brake > peak) { peak = trace[ix[k]].Brake; peakPos = k; }
            brakeStart = trace[ix[st]].LapDistPct;
            release = trace[ix[en]].LapDistPct;
            brakeM = -Stats.WrapDiff(brakeStart - corner.ApexPct) * trackLengthM;
            int total = 0, ok = 0;
            for (var k = peakPos; k < en; k++)
            {
                var p = trace[ix[k]]; var q = trace[ix[k + 1]];
                if (Math.Abs(p.SteeringAngleDeg) <= 15) continue;
                total++;
                var d = p.Brake - q.Brake;
                if (d >= -0.02 && d <= 0.15) ok++;
            }
            trail = total > 0 ? ok / (double)total : 0;
        }

        double tp = double.NaN, tm = double.NaN, full = double.NaN;
        for (var k = apexPos; k < ix.Count; k++)
        {
            var s = trace[ix[k]];
            if (double.IsNaN(tp) && s.Throttle >= 0.20) { tp = s.LapDistPct; tm = Stats.WrapDiff(tp - corner.ApexPct) * trackLengthM; }
            if (s.Throttle >= 0.95) { full = s.LapDistPct; break; }
        }

        double coast = 0;
        for (var k = 0; k + 1 < ix.Count; k++)
        {
            if (ix[k + 1] != ix[k] + 1) continue;
            var p = trace[ix[k]]; var q = trace[ix[k + 1]];
            if (p.Throttle < 0.05 && p.Brake < 0.05 && p.SpeedKph > 30)
                coast += Math.Max(0, q.ElapsedSeconds - p.ElapsedSeconds);
        }

        var exit = LapMath.Interpolate(trace, b >= 1 ? 1 : b, s => s.SpeedKph);
        return new CornerMetrics(corner.Label, segS)
        {
            BrakeM = brakeM, BrakeStartPct = brakeStart, PeakBrake = peak, BrakeReleasePct = release, TrailQuality = trail,
            MinSpeedKph = apex.SpeedKph, MinSpeedPct = apex.LapDistPct,
            ThrottlePickupPct = tp, ThrottleM = tm, FullThrottlePct = full,
            CoastS = coast, ExitSpeedKph = exit, GearAtMin = apex.Gear,
            SteerReversals = Stats.Reversals(ix.Select(i => trace[i].SteeringAngleDeg)),
        };
    }

    /// <summary>Segmentteki örnek indeksleri, zaman sırasıyla.</summary>
    internal static List<int> SegmentIndices(IReadOnlyList<LapSamplePoint> s, double a, double b)
    {
        var list = new List<int>();
        if (Whole(a, b)) { for (var i = 0; i < s.Count; i++) list.Add(i); return list; }
        if (a <= b)
        {
            for (var i = 0; i < s.Count; i++) if (s[i].LapDistPct >= a && s[i].LapDistPct <= b) list.Add(i);
        }
        else
        {
            for (var i = 0; i < s.Count; i++) if (s[i].LapDistPct >= a) list.Add(i);
            for (var i = 0; i < s.Count; i++) if (s[i].LapDistPct <= b) list.Add(i);
        }
        return list;
    }

    private static bool Whole(double a, double b) => Math.Abs(a - b) < 1e-9;

    internal static double SegmentTime(IReadOnlyList<LapSamplePoint> t, double a, double b)
    {
        var total = t[^1].ElapsedSeconds;
        if (Whole(a, b)) return total;
        double At(double pct) => LapMath.Interpolate(t, pct, s => s.ElapsedSeconds);
        return a <= b ? At(b) - At(a) : total - At(a) + At(b);
    }
}

/// <summary>Bir virajın oturum boyunca özeti (geçerli turlar üzerinden, en iyi segmentli tura göre).</summary>
internal sealed record CornerStat(Corner Corner, int N)
{
    public double BestSegmentS { get; init; }
    public double MeanSegmentS { get; init; }
    public double AvgLossS { get; init; }
    public double StdDevS { get; init; }
    public int BestLapNumber { get; init; }
    /// <summary>+ = ortalama, en iyi segmentli turdan daha erken fren (m).</summary>
    public double BrakeDeltaM { get; init; }
    public double BrakeStdM { get; init; }
    /// <summary>+ = ortalama minimum hız daha düşük (km/s).</summary>
    public double MinSpeedDeltaKph { get; init; }
    /// <summary>+ = ortalama gaz daha geç (m).</summary>
    public double ThrottleDeltaM { get; init; }
    public double ExitDeltaKph { get; init; }
    public double MeanCoastS { get; init; }
    public double MeanPeakBrake { get; init; }
    public double BestPeakBrake { get; init; }

    public static CornerStat? Compute(Corner corner, IReadOnlyList<(LapRecord Lap, CornerMetrics M)> rows)
    {
        if (rows.Count < 2) return null;
        var best = rows.MinBy(r => r.M.SegmentS);
        var segs = rows.Select(r => r.M.SegmentS).ToList();
        var mean = segs.Average();

        double Delta(Func<CornerMetrics, double> f, double sign)
        {
            var bv = f(best.M);
            var avg = Stats.Mean(rows.Select(r => f(r.M)));
            return double.IsNaN(bv) || double.IsNaN(avg) ? 0 : sign * (avg - bv);
        }

        var brakes = rows.Select(r => r.M.BrakeM).Where(v => !double.IsNaN(v)).ToList();
        var braked = rows.Where(r => !double.IsNaN(r.M.BrakeM)).Select(r => r.M.PeakBrake).ToList();
        return new CornerStat(corner, rows.Count)
        {
            BestSegmentS = best.M.SegmentS,
            MeanSegmentS = mean,
            AvgLossS = mean - best.M.SegmentS,
            StdDevS = Stats.StdDev(segs),
            BestLapNumber = best.Lap.LapNumber,
            BrakeDeltaM = Delta(m => m.BrakeM, 1),
            BrakeStdM = brakes.Count >= 2 ? Stats.StdDev(brakes) : 0,
            MinSpeedDeltaKph = Delta(m => m.MinSpeedKph, -1),
            ThrottleDeltaM = Delta(m => m.ThrottleM, 1),
            ExitDeltaKph = Delta(m => m.ExitSpeedKph, -1),
            MeanCoastS = rows.Average(r => r.M.CoastS),
            MeanPeakBrake = braked.Count > 0 ? braked.Average() : 0,
            BestPeakBrake = best.M.PeakBrake,
        };
    }
}
