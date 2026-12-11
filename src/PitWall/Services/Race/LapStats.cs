using PitWall.Models;

namespace PitWall.Services.Race;

public sealed record LapSummary(double Best, double Average, double Consistency, double Last5Average, int ValidCount)
{
    public static readonly LapSummary Empty = new(double.NaN, double.NaN, double.NaN, double.NaN, 0);
}

public static class LapStats
{
    /// <summary>Geçerli turlardan en iyi, ortalama, tutarlılık (en iyinin %107'sini aşanlar hariç standart sapma) ve son 5 ortalaması.</summary>
    public static LapSummary Summarize(IReadOnlyList<LapRecord> laps)
    {
        var valid = new List<double>(laps.Count);
        foreach (var l in laps)
            if (l.IsValid && l.LapTime > 0 && !double.IsNaN(l.LapTime)) valid.Add(l.LapTime);
        if (valid.Count == 0) return LapSummary.Empty;

        var best = valid.Min();
        return new LapSummary(best, valid.Average(), StdDev(valid, best), LastAverage(valid, 5), valid.Count);
    }

    /// <summary>Standart sapma; en iyi turun %107'sini aşan turlar dışlanır. 2'den az tur → NaN.</summary>
    public static double StdDev(IReadOnlyList<double> times, double best)
    {
        var xs = times.Where(t => t <= best * 1.07).ToList();
        if (xs.Count < 2) return double.NaN;
        var mean = xs.Average();
        return Math.Sqrt(xs.Sum(x => (x - mean) * (x - mean)) / (xs.Count - 1));
    }

    public static double LastAverage(IReadOnlyList<double> times, int n)
    {
        if (times.Count == 0) return double.NaN;
        var take = Math.Min(n, times.Count);
        var sum = 0.0;
        for (var i = times.Count - take; i < times.Count; i++) sum += times[i];
        return sum / take;
    }
}
