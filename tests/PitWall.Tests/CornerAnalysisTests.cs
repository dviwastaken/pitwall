using PitWall.Models;
using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public class CornerAnalysisTests
{
    /// <summary>Tek virajlı tur: %25'te fren, %40'ta apex (80 km/s), %42'de gaz.</summary>
    private static List<LapSamplePoint> OneCornerLap()
    {
        var list = new List<LapSamplePoint>();
        for (var i = 0; i <= 200; i++)
        {
            var pct = i * 0.005;
            double speed = pct switch
            {
                < 0.25 => 200,
                < 0.40 => 200 - (pct - 0.25) / 0.15 * 120,
                < 0.55 => 80 + (pct - 0.40) / 0.15 * 120,
                _ => 200,
            };
            var brake = pct >= 0.25 && pct < 0.38 ? 0.8 : 0;
            var throttle = pct < 0.25 || pct >= 0.42 ? 1 : 0;
            list.Add(new LapSamplePoint(pct, speed, throttle, brake, 5000, 3, 0, pct * 90, 40 + pct, 29 + pct));
        }
        return list;
    }

    [Fact]
    public void Detect_FindsCornerWithBrakeAndThrottlePoints()
    {
        var corners = CornerAnalysis.Detect(OneCornerLap());

        var c = Assert.Single(corners);
        Assert.Equal(1, c.Number);
        Assert.Equal(0.40, c.ApexPct, 0.02);
        Assert.Equal(0.25, c.BrakePct!.Value, 0.015);
        Assert.Equal(0.42, c.ThrottlePct!.Value, 0.015);
        Assert.Equal(0.8, c.PeakBrake, 6);
        Assert.True(c.ApexSpeedKph < 100);
    }

    [Fact]
    public void Detect_ReturnsEmpty_ForFlatSpeedOrTooFewSamples()
    {
        var flat = Enumerable.Range(0, 50)
            .Select(i => new LapSamplePoint(i / 50.0, 150, 1, 0, 5000, 4, 0))
            .ToList();

        Assert.Empty(CornerAnalysis.Detect(flat));
        Assert.Empty(CornerAnalysis.Detect([]));
    }

    [Theory]
    [InlineData(0.10, CornerPhase.Ready)]
    [InlineData(0.24, CornerPhase.Brake)]
    [InlineData(0.30, CornerPhase.Brake)]
    [InlineData(0.41, CornerPhase.Throttle)]
    [InlineData(0.60, CornerPhase.Ready)]
    public void NextHint_ReturnsPhaseForPosition(double pct, CornerPhase expected)
    {
        var corners = CornerAnalysis.Detect(OneCornerLap());

        var hint = CornerAnalysis.NextHint(corners, pct);

        Assert.NotNull(hint);
        Assert.Equal(expected, hint!.Value.Phase);
    }

    [Fact]
    public void NextHint_IsNull_WithoutCorners()
    {
        Assert.Null(CornerAnalysis.NextHint([], 0.5));
    }

    [Fact]
    public void DrivingLine_ColorPrioritizesBrake()
    {
        var brake = PitWall.Controls.DrivingLineView.ColorFor(1.0, 0.5);
        var full = PitWall.Controls.DrivingLineView.ColorFor(1.0, 0);
        var partial = PitWall.Controls.DrivingLineView.ColorFor(0.5, 0);
        var coast = PitWall.Controls.DrivingLineView.ColorFor(0, 0);

        Assert.Same(brake, PitWall.Controls.DrivingLineView.ColorFor(0, 0.9));
        Assert.Equal(4, new[] { brake, full, partial, coast }.Distinct().Count());
    }

    [Fact]
    public void Position_RoundTripsThroughDatabase()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var session = db.CreateSession("Spa", "GT3");

        var lapId = db.SaveLap(session, 1, 90, OneCornerLap());
        var loaded = db.GetLapSamples(lapId);

        Assert.Equal(201, loaded.Count);
        Assert.True(loaded[10].HasPosition);
        Assert.Equal(40.05, loaded[10].Lat, 6);
        Assert.Equal(29.05, loaded[10].Lon, 6);
    }
}
