using PitWall.Models;
using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public class LapMathTests
{
    private static LapSamplePoint P(double pct, double speed, double elapsed) =>
        new(pct, speed, 0, 0, 0, 1, 0, elapsed);

    private static List<LapSamplePoint> Lap(double lapTime, double speed = 100) =>
        Enumerable.Range(0, 101).Select(i => P(i / 100.0, speed, lapTime * i / 100.0)).ToList();

    [Fact]
    public void Interpolate_Midpoint()
    {
        var s = new List<LapSamplePoint> { P(0, 0, 0), P(1, 100, 10) };
        Assert.Equal(50, LapMath.Interpolate(s, 0.5, x => x.SpeedKph), 6);
    }

    [Fact]
    public void Interpolate_ClampsOutsideRange()
    {
        var s = new List<LapSamplePoint> { P(0.2, 10, 1), P(0.8, 20, 2) };
        Assert.Equal(10, LapMath.Interpolate(s, 0.0, x => x.SpeedKph));
        Assert.Equal(20, LapMath.Interpolate(s, 1.0, x => x.SpeedKph));
    }

    [Fact]
    public void Interpolate_Empty_IsNaN()
    {
        Assert.True(double.IsNaN(LapMath.Interpolate([], 0.5, x => x.SpeedKph)));
    }

    [Fact]
    public void HasTiming_FalseForLegacyLaps()
    {
        Assert.False(LapMath.HasTiming([P(0, 1, 0), P(1, 1, 0)]));
        Assert.True(LapMath.HasTiming(Lap(90)));
    }

    [Fact]
    public void ComputeDelta_PositiveWhenASlower()
    {
        var delta = LapMath.ComputeDelta(Lap(92), Lap(90));
        Assert.Equal(201, delta.Count);
        Assert.Equal(0, delta[0].DeltaSeconds, 6);
        Assert.Equal(2, delta[^1].DeltaSeconds, 6);
        Assert.Equal(100, delta[^1].Pct, 6);
    }

    [Fact]
    public void ComputeDelta_EmptyWithoutTiming()
    {
        var legacy = Enumerable.Range(0, 11).Select(i => P(i / 10.0, 50, 0)).ToList();
        Assert.Empty(LapMath.ComputeDelta(legacy, Lap(90)));
    }

    [Fact]
    public void LiveDelta_AheadIsNegative()
    {
        var reference = Lap(100);
        // %50 noktasında referans 50 sn; biz 48 sn'deyiz.
        Assert.Equal(-2, LapMath.LiveDelta(reference, 0.5, 48)!.Value, 6);
    }

    [Theory]
    [InlineData(0.0, 5.0)]
    [InlineData(1.0, 5.0)]
    [InlineData(0.5, 0.0)]
    public void LiveDelta_NullOutsideValidRange(double pct, double time)
    {
        Assert.Null(LapMath.LiveDelta(Lap(100), pct, time));
    }

    [Fact]
    public void ToCsv_HasHeaderAndInvariantNumbers()
    {
        var csv = LapMath.ToCsv([P(0.5, 123.456, 45.5)]);
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("LapDistPct,ElapsedSeconds", lines[0]);
        Assert.Equal("0.5,45.5,123.46,0,0,0,1,0", lines[1]);
    }
}
