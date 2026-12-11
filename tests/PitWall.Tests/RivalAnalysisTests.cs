using PitWall.Models;
using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public class RivalAnalysisTests
{
    private const double Length = 5000;
    private const double Apex = 0.50;

    /// <summary>Düz 200 km/s; fren noktasından apex'e kadar 80 km/s'ye lineer düşüş; apex sonrası lineer toparlanma.</summary>
    private static double Speed(double pct, double brakePct)
    {
        if (pct < brakePct) return 200;
        if (pct < Apex) return 200 - 120 * (pct - brakePct) / (Apex - brakePct);
        return Math.Min(200, 80 + 120 * (pct - Apex) / 0.05);
    }

    private static List<SpeedPoint> Profile(double brakePct) =>
        Enumerable.Range(0, 1000).Select(i => i / 1000.0).Select(p => new SpeedPoint(p, Speed(p, brakePct))).ToList();

    private static CarState Car(int idx, double pct, bool pit = false, bool player = false) =>
        new(idx, idx.ToString(), $"S{idx}", "GT3", 0xFFFFFF, idx, idx, 1, pct, pit, true, player, 0, 0);

    /// <summary>Rakibi 20 Hz örneklenen sentetik bir turla izleyiciye besler (tur sonunda çizgiyi geçer).</summary>
    private static double DriveLap(RivalTracker tracker, double brakePct, double startTime, int idx = 7, Func<double, bool>? pit = null)
    {
        double t = startTime, pct = 0.0;
        while (pct < 1.0)
        {
            tracker.Update([Car(idx, pct, pit?.Invoke(pct) ?? false)], t);
            pct += Speed(pct, brakePct) / 3.6 * 0.05 / Length;
            t += 0.05;
        }
        tracker.Update([Car(idx, pct - 1.0 + 1e-6, false)], t);
        return t;
    }

    [Fact]
    public void Estimator_FindsBrakePointNearTrueValue()
    {
        var e = BrakeEstimator.Estimate(Profile(0.45), Apex);

        Assert.NotNull(e);
        Assert.InRange(e!.Value.BrakePct, 0.45, 0.455);   // 3 km/s'lik eşik gecikmesi küçük
        Assert.Equal(200, e.Value.EntrySpeedKph, 1);
        Assert.Equal(80, e.Value.ApexSpeedKph, 1);
    }

    [Fact]
    public void Estimator_ReturnsNullWithoutRealCorner()
    {
        var flat = Enumerable.Range(0, 1000).Select(i => new SpeedPoint(i / 1000.0, 180)).ToList();
        Assert.Null(BrakeEstimator.Estimate(flat, 0.5));
    }

    [Fact]
    public void Estimator_WorksAcrossStartFinishLine()
    {
        // Viraj çizgiyi geçtikten hemen sonra: apex %2, fren öncesi %92'den başlıyor.
        var wrap = Enumerable.Range(0, 1000).Select(i => i / 1000.0).Select(p =>
        {
            var rel = BrakeEstimator.Rel(p, 0.02);
            var v = rel < -0.08 ? 200 : rel < 0 ? 200 - 120 * (rel + 0.08) / 0.08 : Math.Min(200, 80 + 120 * rel / 0.05);
            return new SpeedPoint(p, v);
        }).ToList();

        var e = BrakeEstimator.Estimate(wrap, 0.02);

        Assert.NotNull(e);
        Assert.InRange(e!.Value.BrakePct, 0.93, 0.945);
    }

    [Fact]
    public void Tracker_RecoversSpeedProfileFromLapDistPct()
    {
        var tracker = new RivalTracker(Length);
        DriveLap(tracker, 0.45, 100);   // ilk tur yarımdı olabilir ama 0'dan başladı
        Assert.NotNull(tracker.ProfileOf(7));

        var e = BrakeEstimator.Estimate(tracker.ProfileOf(7)!, Apex);
        Assert.NotNull(e);
        Assert.InRange(e!.Value.BrakePct, 0.44, 0.465);
        Assert.InRange(e.Value.ApexSpeedKph, 75, 95);
    }

    [Fact]
    public void Tracker_DiscardsLapWithPitVisit()
    {
        var tracker = new RivalTracker(Length);
        DriveLap(tracker, 0.45, 100, pit: p => p is > 0.2 and < 0.3);
        Assert.Null(tracker.ProfileOf(7));
    }

    [Fact]
    public void Tracker_IgnoresPlayerAndReturnsNothingWithoutTrackLength()
    {
        var tracker = new RivalTracker(0);
        tracker.Update([Car(1, 0.1), Car(2, 0.2, player: true)], 1);
        Assert.Empty(tracker.Available);
    }

    [Fact]
    public void Compare_RivalBrakingLater_GivesPositiveMeters()
    {
        var corners = new List<Corner> { new(1, Apex, 200, 80, 0.45, 1, 0.52) };

        var rows = RivalAnalysis.Compare(corners, Profile(0.45), Profile(0.46), Length);

        Assert.Single(rows);
        // %1 tur = 50 m; profil ızgarası 5 m olduğundan ±10 m tolerans
        Assert.InRange(rows[0].DeltaMeters!.Value, 40, 60);
        Assert.StartsWith("+", rows[0].DeltaText);
        Assert.Equal("Rakip geç frenliyor", rows[0].Verdict);
    }

    [Fact]
    public void Compare_RivalBrakingEarlier_GivesNegativeMeters()
    {
        var corners = new List<Corner> { new(1, Apex, 200, 80, 0.45, 1, 0.52) };

        var rows = RivalAnalysis.Compare(corners, Profile(0.46), Profile(0.44), Length);

        Assert.True(rows[0].DeltaMeters < -90);
        Assert.StartsWith("−", rows[0].DeltaText);
        Assert.Equal("Sen geç frenliyorsun", rows[0].Verdict);
    }

    [Theory]
    [InlineData("5.89 km", 5890)]
    [InlineData("3.66 mi", 5890.2)]
    [InlineData("2,5 km", 2500)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void ParseTrackLength_HandlesUnits(string? input, double expected) =>
        Assert.Equal(expected, TelemetryService.ParseTrackLength(input), 0);
}
