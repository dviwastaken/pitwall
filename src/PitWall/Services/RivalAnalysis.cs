using System.Globalization;
using PitWall.Models;

namespace PitWall.Services;

public readonly record struct SpeedPoint(double LapDistPct, double SpeedKph);

/// <summary>Bir hız profilinden viraj girişindeki fren başlangıcı tahmini.</summary>
public readonly record struct BrakeEstimate(double BrakePct, double EntrySpeedKph, double ApexSpeedKph);

public static class BrakeEstimator
{
    private const double BackWindow = 0.10;   // apex'ten geriye bakılan tur payı
    private const double ApexWindow = 0.02;   // apex'in kayabileceği pay (±)
    private const double DropKph = 3;         // tepe hızdan bu kadar düşünce fren başlamış sayılır
    private const double MinDropKph = 15;     // bundan az düşüş viraj sayılmaz

    /// <summary>Tur başı/sonu sarmasını yok eden işaretli fark, [-0.5, 0.5).</summary>
    public static double Rel(double pct, double reference)
    {
        var d = (pct - reference) % 1.0;
        if (d >= 0.5) d -= 1;
        if (d < -0.5) d += 1;
        return d;
    }

    /// <summary>
    /// Aynı yöntem oyuncuya ve rakibe uygulanır: apex'e yakın en düşük hız, ondan geriye en yüksek hız (tepe),
    /// tepeden sonra hızın <see cref="DropKph"/> kadar düştüğü ilk nokta fren başlangıcıdır.
    /// </summary>
    public static BrakeEstimate? Estimate(IReadOnlyList<SpeedPoint> profile, double apexPct)
    {
        var window = profile
            .Select(p => (Rel: Rel(p.LapDistPct, apexPct), p.SpeedKph))
            .Where(p => p.Rel >= -BackWindow && p.Rel <= ApexWindow)
            .OrderBy(p => p.Rel)
            .ToList();
        if (window.Count < 5) return null;

        var apexIdx = 0;
        for (var i = 0; i < window.Count; i++)
        {
            if (window[i].Rel > ApexWindow) break;
            if (window[i].SpeedKph < window[apexIdx].SpeedKph) apexIdx = i;
        }

        var peakIdx = 0;
        for (var i = 0; i <= apexIdx; i++)
            if (window[i].SpeedKph > window[peakIdx].SpeedKph) peakIdx = i;

        var peak = window[peakIdx].SpeedKph;
        var apex = window[apexIdx].SpeedKph;
        if (peak - apex < MinDropKph) return null;

        for (var i = peakIdx; i <= apexIdx; i++)
        {
            if (window[i].SpeedKph <= peak - DropKph)
                return new BrakeEstimate(Wrap(apexPct + window[i].Rel), peak, apex);
        }
        return null;
    }

    private static double Wrap(double pct) => pct - Math.Floor(pct);
}

/// <summary>Tek virajda oyuncu ve rakibin tahmini fren noktası.</summary>
public sealed record CornerCompare(int Number, BrakeEstimate? Player, BrakeEstimate? Rival, double TrackLengthM)
{
    public string Label => $"V{Number}";

    /// <summary>Metre cinsinden fark; pozitif = rakip daha geç frenliyor.</summary>
    public double? DeltaMeters => Player is { } p && Rival is { } r
        ? BrakeEstimator.Rel(r.BrakePct, p.BrakePct) * TrackLengthM
        : null;

    public string PlayerText => Player is { } p ? $"%{p.BrakePct * 100:F1}" : "—";
    public string RivalText => Rival is { } r ? $"%{r.BrakePct * 100:F1}" : "—";

    public string DeltaText => DeltaMeters is { } d
        ? (d >= 0 ? "+" : "−") + Math.Abs(d).ToString("F0", CultureInfo.CurrentCulture) + " m"
        : "—";

    public string ApexText => Player is { } p && Rival is { } r
        ? $"{p.ApexSpeedKph:F0} / {r.ApexSpeedKph:F0}"
        : "—";

    public string Verdict => DeltaMeters switch
    {
        null => "",
        > 5 => "Rakip geç frenliyor",
        < -5 => "Sen geç frenliyorsun",
        _ => "Aynı nokta",
    };
}

public static class RivalAnalysis
{
    /// <summary>Referans turdaki virajları oyuncu ve rakip profilinde aynı tahminciyle karşılaştırır.</summary>
    public static List<CornerCompare> Compare(
        IReadOnlyList<Corner> corners,
        IReadOnlyList<SpeedPoint> player,
        IReadOnlyList<SpeedPoint> rival,
        double trackLengthM) =>
        corners.Select(c => new CornerCompare(
            c.Number,
            BrakeEstimator.Estimate(player, c.ApexPct),
            BrakeEstimator.Estimate(rival, c.ApexPct),
            trackLengthM)).ToList();

    public static List<SpeedPoint> ToProfile(IEnumerable<LapSamplePoint> samples) =>
        samples.Select(s => new SpeedPoint(s.LapDistPct, s.SpeedKph)).ToList();
}

/// <summary>
/// iRacing rakiplerin gaz/frenini vermez; yalnızca CarIdxLapDistPct bilinir. Hız, tur yüzdesi farkı × pist uzunluğu / zaman farkı
/// olarak türetilir ve her rakibin son temiz turu saklanır. Pite girilen, geri sarılan ya da veri boşluğu olan turlar atılır.
/// </summary>
public sealed class RivalTracker
{
    private const double SpeedWindowSeconds = 0.4;
    private const double MaxGapSeconds = 1.0;
    private const double MinCoverage = 0.95;

    private sealed class Track
    {
        public readonly List<(double T, double Pct)> Points = [];
        public bool Dirty;
        public List<SpeedPoint>? LastLap;
        public int LastLapNumber;
    }

    private readonly Dictionary<int, Track> _tracks = [];
    private readonly Dictionary<int, CarState> _info = [];
    private double _lastTime = double.NegativeInfinity;

    public double TrackLengthM { get; }

    public RivalTracker(double trackLengthM) => TrackLengthM = trackLengthM;

    /// <summary>Temiz turu kaydedilmiş rakipler.</summary>
    public IReadOnlyList<CarState> Available =>
        _tracks.Where(t => t.Value.LastLap != null && _info.ContainsKey(t.Key))
               .Select(t => _info[t.Key])
               .OrderBy(c => c.Position == 0 ? int.MaxValue : c.Position)
               .ToList();

    public IReadOnlyList<SpeedPoint>? ProfileOf(int carIdx) =>
        _tracks.TryGetValue(carIdx, out var t) ? t.LastLap : null;

    public int LapOf(int carIdx) => _tracks.TryGetValue(carIdx, out var t) ? t.LastLapNumber : 0;

    public void Update(IReadOnlyList<CarState> cars, double sessionTime)
    {
        if (TrackLengthM <= 0) return;

        // Replay geri sarıldı ya da oturum değişti: eldeki yarım turların hepsi güvenilmez.
        if (sessionTime < _lastTime - 0.5)
            foreach (var t in _tracks.Values) { t.Points.Clear(); t.Dirty = true; }
        _lastTime = sessionTime;

        foreach (var car in cars)
        {
            if (car.IsPlayer) continue;
            _info[car.CarIdx] = car;
            if (!_tracks.TryGetValue(car.CarIdx, out var tr)) _tracks[car.CarIdx] = tr = new Track { Dirty = true };

            if (car.OnPitRoad || !car.OnTrack)
            {
                tr.Points.Clear();
                tr.Dirty = true;
                continue;
            }

            if (tr.Points.Count > 0)
            {
                var (pt, pp) = tr.Points[^1];
                if (sessionTime <= pt) continue;

                if (car.LapDistPct < pp - 0.5)
                {
                    // Çizgiyi geçti: biten tur temizse profili al.
                    Finish(tr, car.Lap - 1);
                    tr.Points.Clear();
                    tr.Dirty = false;
                }
                else if (car.LapDistPct < pp - 0.0005 || sessionTime - pt > MaxGapSeconds)
                {
                    // Geri gitti ya da veri boşluğu: bu tur güvenilmez.
                    tr.Dirty = true;
                    tr.Points.Clear();
                }
            }

            // Kirli tur yalnızca yeni turun başında (çizgi yakınında) yeniden temiz sayılır.
            if (tr.Dirty)
            {
                if (car.LapDistPct >= 0.02) continue;
                tr.Dirty = false;
            }
            tr.Points.Add((sessionTime, car.LapDistPct));
        }
    }

    private void Finish(Track tr, int lapNumber)
    {
        if (tr.Dirty || tr.Points.Count < 20) return;
        if (tr.Points[0].Pct > 1 - MinCoverage || tr.Points[^1].Pct < MinCoverage) return;

        var profile = BuildProfile(tr.Points, TrackLengthM);
        if (profile.Count < 20) return;
        tr.LastLap = profile;
        tr.LastLapNumber = lapNumber;
    }

    /// <summary>Ham (zaman, yüzde) noktalarından, <see cref="SpeedWindowSeconds"/> penceresiyle hız profili üretir.</summary>
    public static List<SpeedPoint> BuildProfile(IReadOnlyList<(double T, double Pct)> pts, double trackLengthM)
    {
        var result = new List<SpeedPoint>();
        var j = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            if (j < i) j = i;
            while (j < pts.Count && pts[j].T - pts[i].T < SpeedWindowSeconds) j++;
            if (j >= pts.Count) break;

            var dt = pts[j].T - pts[i].T;
            var dp = pts[j].Pct - pts[i].Pct;
            if (dt <= 0 || dp < 0) continue;

            var kph = dp * trackLengthM / dt * 3.6;
            result.Add(new SpeedPoint((pts[i].Pct + pts[j].Pct) / 2, kph));
        }
        return result;
    }
}
