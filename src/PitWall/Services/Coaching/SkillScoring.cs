namespace PitWall.Services.Coaching;

/// <summary>
/// 0..100 beceri puanları. Her puan <see cref="Linear"/> ile eşlenir: "iyi" eşikte 100, "kötü" eşikte 0, arası doğrusal ve tek yönlü (monoton).
/// Veri yetersizse ilgili puan listeye girmez.
/// </summary>
internal static class SkillScoring
{
    /// <summary>x = good → 100, x = bad → 0 (good &lt; bad ya da good &gt; bad olabilir).</summary>
    public static int Linear(double x, double good, double bad)
    {
        if (double.IsNaN(x)) return 0;
        var v = 100 * (bad - x) / (bad - good);
        return (int)Math.Round(Math.Clamp(v, 0, 100));
    }

    public static List<SkillScore> Compute(AnalysisContext c, double? referenceBest)
    {
        var list = new List<SkillScore>();
        if (c.BestLap <= 0) return list;

        // Hız: en iyi tur / referans (varsa) ve optimal. %0 fark = 100, %3 fark = 0.
        var parts = new List<double>();
        if (c.Optimal > 0) parts.Add(Linear((c.BestLap - c.Optimal) / c.BestLap, 0, 0.02));
        if (referenceBest is > 0) parts.Add(Linear(Math.Max(0, c.BestLap / referenceBest.Value - 1), 0, 0.03));
        if (parts.Count > 0) list.Add(new SkillScore("Hız", (int)Math.Round(parts.Average())));

        // Tutarlılık: std sapma / ortalama; %0,2 = 100, %2 = 0.
        if (c.Valid.Count >= 3 && c.AverageLap > 0)
            list.Add(new SkillScore("Tutarlılık", Linear(c.StdDev / c.AverageLap, 0.002, 0.02)));

        var cs = c.CornerStats.Where(s => s.N >= 3).ToList();
        if (cs.Count > 0)
        {
            // Fren: fren noktası sapması (3 m = 100, 25 m = 0) ve erken fren payı (0 m = 100, 20 m = 0).
            var brakeStd = Linear(cs.Average(s => s.BrakeStdM), 3, 25);
            var brakeEarly = Linear(cs.Average(s => Math.Max(0, s.BrakeDeltaM)), 0, 20);
            list.Add(new SkillScore("Fren", (int)Math.Round(0.6 * brakeStd + 0.4 * brakeEarly)));

            // Viraj: ortalama min. hız kaybı (0 = 100, 8 km/s = 0).
            list.Add(new SkillScore("Viraj", Linear(cs.Average(s => Math.Max(0, s.MinSpeedDeltaKph)), 0, 8)));

            // Çıkış: gazın gecikmesi (0 m = 100, 25 m = 0) ve çıkış hızı kaybı (0 = 100, 8 km/s = 0).
            var thr = Linear(cs.Average(s => Math.Max(0, s.ThrottleDeltaM)), 0, 25);
            var exit = Linear(cs.Average(s => Math.Max(0, s.ExitDeltaKph)), 0, 8);
            list.Add(new SkillScore("Çıkış", (int)Math.Round((thr + exit) / 2.0)));
        }

        // Temizlik: tur başına (olay + 2·pist dışı); 0 = 100, 1,5 = 0.
        var n = Math.Max(1, c.Laps.Count);
        var rate = (c.Laps.Sum(l => l.Incidents) + 2.0 * c.Laps.Sum(l => l.OffTracks)) / n;
        list.Add(new SkillScore("Temizlik", Linear(rate, 0, 1.5)));

        if (c.IsRace)
        {
            // Yarış: başlangıç→bitiş sıra kazancı (−10 = 0, +10 = 100) ve 1. tur değişimi (±3 sıra).
            var s = c.Session;
            var parts2 = new List<double>();
            if (s.StartPosition > 0 && s.FinishPosition > 0)
                parts2.Add(Linear(s.StartPosition - s.FinishPosition, 10, -10));
            if (c.Lap1PositionChange != 0 || s.StartPosition > 0) parts2.Add(Linear(c.Lap1PositionChange, 3, -3));
            if (c.Slope > 0) parts2.Add(Linear(c.Slope, 0, 0.15));
            if (parts2.Count > 0) list.Add(new SkillScore("Yarış", (int)Math.Round(parts2.Average())));
        }

        return list;
    }
}
