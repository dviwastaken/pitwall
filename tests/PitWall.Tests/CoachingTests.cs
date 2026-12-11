using System.IO;
using PitWall.Models;
using PitWall.Services.Coaching;
using Xunit;

namespace PitWall.Tests;

public class CoachingTests
{
    private const double L = 4000;

    /// <summary>İki virajlı sentetik tur (apex %25 ve %75). earlyPct: 1. virajda ek fren mesafesi (tur yüzdesi).</summary>
    private static List<LapSamplePoint> MakeLap(double earlyPct = 0, double c2Early = 0, bool timing = true, double apexSpeed = 80, double wobble = 0)
    {
        var list = new List<LapSamplePoint>();
        double t = 0;
        var n = 800;
        double prevPct = 0, prevV = 200;
        for (var i = 0; i <= n; i++)
        {
            var p = i / (double)n;
            var v = 200.0; var brake = 0.0; var thr = 1.0;
            (v, brake, thr) = Corner(p, 0.25, 0.03 + earlyPct, v, apexSpeed);
            if (brake == 0 && thr == 1.0 && v == 200.0) (v, brake, thr) = Corner(p, 0.75, 0.03 + c2Early, v, apexSpeed);
            if (i > 0) t += (p - prevPct) * L / (Math.Max(1, (v + prevV) / 2) / 3.6);
            prevPct = p; prevV = v;
            list.Add(new LapSamplePoint(p, v, thr, brake, 6000 + v * 10, 3, brake > 0 ? 40 : 0, timing ? t : 0));
        }
        return list;
    }

    private static (double v, double brake, double thr) Corner(double p, double apex, double bz, double v, double apexSpeed)
    {
        var d = p - apex;
        if (d >= -bz && d < 0) { var f = (d + bz) / bz; return (200 - (200 - apexSpeed) * f, 0.3 + 0.7 * (1 - f), 0); }
        if (d >= 0 && d < 0.04) { var f = d / 0.04; return (apexSpeed + (200 - apexSpeed) * f, 0, d < 0.01 ? 0.1 : 1.0); }
        return (v, 0, 1.0);
    }

    private static AnalysisInput Input(int laps, Func<int, bool> early, bool race = false, Func<int, LapRecord, LapRecord>? mod = null)
    {
        var records = new List<LapRecord>();
        var samples = new Dictionary<int, IReadOnlyList<LapSamplePoint>>();
        for (var n = 1; n <= laps; n++)
        {
            var s = MakeLap(early(n) ? 0.005 : 0);
            var rec = new LapRecord(n, s[^1].ElapsedSeconds) { LapId = n };
            if (mod != null) rec = mod(n, rec);
            records.Add(rec);
            samples[n] = s;
        }
        var session = new SessionListItem(1, "Test", "Car", DateTime.UtcNow)
        {
            SessionType = race ? "Race" : "Practice", TrackLengthM = L, StartPosition = 8, FinishPosition = 8,
        };
        return new AnalysisInput(session, records) { Samples = samples };
    }

    [Fact]
    public void EmptyInput_GivesEmptyReport()
    {
        var session = new SessionListItem(1, "T", "C", DateTime.UtcNow);
        var r = SessionAnalyzer.Analyze(new AnalysisInput(session, []));
        Assert.True(r.IsEmpty);
        Assert.Empty(r.Areas);
    }

    [Fact]
    public void LapsWithoutSamples_DoNotThrow()
    {
        var session = new SessionListItem(1, "T", "C", DateTime.UtcNow);
        var laps = new[] { new LapRecord(1, 90.5), new LapRecord(2, 90.1), new LapRecord(3, 91) };
        var r = SessionAnalyzer.Analyze(new AnalysisInput(session, laps));
        Assert.Equal(3, r.LapCount);
        Assert.Equal(90.1, r.BestLap, 3);
        Assert.Empty(r.Corners);
    }

    [Fact]
    public void SingleLap_NoCrash()
    {
        var r = SessionAnalyzer.Analyze(Input(1, _ => false));
        Assert.Equal(1, r.LapCount);
        Assert.All(r.Scores, s => Assert.InRange(s.Score, 0, 100));
    }

    [Fact]
    public void SamplesWithoutTimingOrPosition_StillAnalyzed()
    {
        var records = new List<LapRecord>();
        var samples = new Dictionary<int, IReadOnlyList<LapSamplePoint>>();
        for (var n = 1; n <= 5; n++)
        {
            samples[n] = MakeLap(n % 2 == 0 ? 0.005 : 0, timing: false);
            records.Add(new LapRecord(n, 70 + (n % 2 == 0 ? 0.3 : 0)) { LapId = n });
        }
        var session = new SessionListItem(1, "T", "C", DateTime.UtcNow);
        var r = SessionAnalyzer.Analyze(new AnalysisInput(session, records) { Samples = samples });
        Assert.True(r.DistancesApproximate);
        Assert.NotEmpty(r.Corners);
    }

    [Fact]
    public void EarlyBraking_ProducesBrakingAreaWithGain()
    {
        var r = SessionAnalyzer.Analyze(Input(8, n => n != 2 && n != 6 && n != 8));
        var a = Assert.Single(r.Areas, x => x.Category == ImprovementCategory.Braking && x.CornerLabel == "V1");
        Assert.True(a.EstimatedGainS > 0.05);
        Assert.Contains("erken", a.Evidence);
        Assert.Equal("V1", r.Areas[0].CornerLabel);
        var opp = r.Corners.First(x => x.Label == "V1");
        Assert.True(opp.BrakeDeltaM >= 8);
        Assert.True(r.OptimalLap <= r.BestLap);
        Assert.Contains("V1", r.Summary);
        Assert.All(r.Scores, s => Assert.InRange(s.Score, 0, 100));
    }

    [Fact]
    public void CleanIdenticalLaps_HaveNoCornerAreas()
    {
        var r = SessionAnalyzer.Analyze(Input(6, _ => false));
        Assert.DoesNotContain(r.Areas, a => a.CornerLabel != null);
        Assert.Contains(r.Scores, s => s.Name == "Tutarlılık" && s.Score >= 90);
    }

    [Fact]
    public void Incidents_ProduceSafetyArea()
    {
        var r = SessionAnalyzer.Analyze(Input(6, _ => false, mod: (n, l) => n % 2 == 0 ? l with { Incidents = 2, OffTracks = 1 } : l));
        var a = Assert.Single(r.Areas, x => x.Category == ImprovementCategory.Safety);
        Assert.Equal(0, a.EstimatedGainS);
        Assert.Equal(6, r.Incidents);
    }

    [Fact]
    public void Inconsistent_LapTimes_ProduceConsistencyArea()
    {
        var session = new SessionListItem(1, "T", "C", DateTime.UtcNow);
        var times = new[] { 90.0, 91.5, 90.3, 92.0, 90.1, 91.8 };
        var laps = times.Select((t, i) => new LapRecord(i + 1, t)).ToList();
        var r = SessionAnalyzer.Analyze(new AnalysisInput(session, laps));
        Assert.Contains(r.Areas, a => a.Category == ImprovementCategory.Consistency && a.EstimatedGainS > 0);
    }

    [Fact]
    public void RaceFade_ProducesTiresArea_AndStartLoss()
    {
        var session = new SessionListItem(1, "T", "C", DateTime.UtcNow) { SessionType = "Race", StartPosition = 5, FinishPosition = 9 };
        var laps = Enumerable.Range(1, 12).Select(i => new LapRecord(i, 90 + i * 0.12) { Position = i == 1 ? 8 : 9 }).ToList();
        var r = SessionAnalyzer.Analyze(new AnalysisInput(session, laps));
        Assert.Contains(r.Areas, a => a.Category == ImprovementCategory.Tires);
        Assert.Contains(r.Areas, a => a.Title == "Kalkış");
        Assert.Equal(-3, r.Lap1PositionChange);
        Assert.Contains(r.Scores, s => s.Name == "Yarış");
    }

    [Fact]
    public void InvalidAndPitLaps_AreExcludedFromBest()
    {
        var session = new SessionListItem(1, "T", "C", DateTime.UtcNow);
        var laps = new[]
        {
            new LapRecord(1, 85) { IsValid = false }, new LapRecord(2, 90), new LapRecord(3, 80) { HasPit = true },
            new LapRecord(4, 90.5), new LapRecord(5, 120),
        };
        var r = SessionAnalyzer.Analyze(new AnalysisInput(session, laps));
        Assert.Equal(90, r.BestLap, 3);
        Assert.Equal(2, r.ValidLapCount);
        Assert.Equal(5, r.LapTimes.Count);
        Assert.Equal(1, r.PitStops);
    }

    [Fact]
    public void Trend_WithStubDb_ReturnsEmpty()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pw-{Guid.NewGuid():N}.db");
        try { Assert.Empty(SessionAnalyzer.Trend(new PitWall.Services.LapDatabaseService(path), "T", "C")); }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { File.Delete(path); } catch { } }
    }
}
