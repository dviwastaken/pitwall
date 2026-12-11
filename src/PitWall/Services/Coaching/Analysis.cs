using System.Globalization;
using PitWall.Models;

namespace PitWall.Services.Coaching;

/// <summary>Analiz girdisi (bellekte). Örnekler tur numarasına göre; referans yoksa oturumun en iyi örnekli turu kullanılır.</summary>
public sealed record AnalysisInput(SessionListItem Session, IReadOnlyList<LapRecord> Laps)
{
    public IReadOnlyDictionary<int, IReadOnlyList<LapSamplePoint>> Samples { get; init; } =
        new Dictionary<int, IReadOnlyList<LapSamplePoint>>();
    /// <summary>Tüm zamanların en iyi turu (varsa).</summary>
    public IReadOnlyList<LapSamplePoint>? Reference { get; init; }
}

/// <summary>İlerleme grafiği için bir oturumun özeti.</summary>
public sealed record TrendPoint(int SessionId, DateTime StartedAtUtc, double BestLap, double AverageLap, int Incidents, int LapCount);

internal static class Tr
{
    public static readonly CultureInfo Culture = new("tr-TR");

    /// <summary>"−0,32 s" / "+0,32 s".</summary>
    public static string Signed(double s) =>
        (s < 0 ? "−" : "+") + Math.Abs(s).ToString("0.00", Culture) + " s";

    public static string Sec(double s, int digits = 2) => s.ToString("0." + new string('0', digits), Culture) + " s";

    /// <summary>"1:32,418".</summary>
    public static string LapTime(double s)
    {
        if (s <= 0 || double.IsNaN(s)) return "—";
        var m = (int)(s / 60);
        var rest = s - m * 60;
        return m + ":" + rest.ToString("00.000", Culture);
    }

    public static string Num(double v, string fmt = "0") => v.ToString(fmt, Culture);
}

internal static class Stats
{
    public static double Mean(IEnumerable<double> v)
    {
        double sum = 0; var n = 0;
        foreach (var x in v) { if (double.IsNaN(x)) continue; sum += x; n++; }
        return n == 0 ? double.NaN : sum / n;
    }

    /// <summary>Örneklem standart sapması; &lt; 2 değerde 0.</summary>
    public static double StdDev(IReadOnlyList<double> v)
    {
        if (v.Count < 2) return 0;
        var m = v.Average();
        return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Count - 1));
    }

    /// <summary>En küçük kareler eğimi (y / x).</summary>
    public static double Slope(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count < 2) return 0;
        var mx = x.Average(); var my = y.Average();
        double num = 0, den = 0;
        for (var i = 0; i < x.Count; i++) { num += (x[i] - mx) * (y[i] - my); den += (x[i] - mx) * (x[i] - mx); }
        return den <= 0 ? 0 : num / den;
    }

    public static double Percentile(List<double> v, double p)
    {
        if (v.Count == 0) return 0;
        v.Sort();
        return v[Math.Clamp((int)Math.Round(p * (v.Count - 1)), 0, v.Count - 1)];
    }

    /// <summary>İşaretli pct farkı, -0,5..0,5 aralığına sarılmış.</summary>
    public static double WrapDiff(double d)
    {
        while (d > 0.5) d -= 1;
        while (d < -0.5) d += 1;
        return d;
    }

    /// <summary>Histerezisli yön değişimi sayısı (direksiyon düzeltmeleri).</summary>
    public static int Reversals(IEnumerable<double> steer, double threshold = 5)
    {
        var count = 0; var dir = 0; var ext = double.NaN;
        foreach (var s in steer)
        {
            if (double.IsNaN(ext)) { ext = s; continue; }
            if (dir == 0)
            {
                if (s - ext >= threshold) { dir = 1; ext = s; }
                else if (ext - s >= threshold) { dir = -1; ext = s; }
            }
            else if (dir == 1)
            {
                if (s > ext) ext = s;
                else if (ext - s >= threshold) { dir = -1; count++; ext = s; }
            }
            else
            {
                if (s < ext) ext = s;
                else if (s - ext >= threshold) { dir = 1; count++; ext = s; }
            }
        }
        return count;
    }
}

/// <summary>Tek analiz geçişinin ara verileri.</summary>
internal sealed class AnalysisContext
{
    public required AnalysisInput Input { get; init; }
    public SessionListItem Session => Input.Session;
    public bool IsRace => Session.IsRace;
    public List<LapRecord> Laps { get; init; } = [];
    public List<LapRecord> Valid { get; set; } = [];
    public double BestLap { get; set; }
    public double AverageLap { get; set; }
    public double StdDev { get; set; }
    public double Slope { get; set; }
    public double TrackLengthM { get; set; }
    public bool Approx { get; set; }
    public Dictionary<int, List<LapSamplePoint>> Traces { get; } = [];
    public List<LapSamplePoint>? Ref { get; set; }
    public List<Corner> Corners { get; set; } = [];
    public List<(double A, double B)> Segments { get; set; } = [];
    /// <summary>Viraj başına: geçerli tur + metrikleri.</summary>
    public List<List<(LapRecord Lap, CornerMetrics M)>> CornerRows { get; } = [];
    public List<CornerStat> CornerStats { get; set; } = [];
    public Dictionary<int, LapMetrics> LapMetrics { get; } = [];
    public double MaxRpm { get; set; }
    public double P95Rpm { get; set; }
    public double Optimal { get; set; }
    public int PitStops { get; set; }
    public int Lap1PositionChange { get; set; }
}
