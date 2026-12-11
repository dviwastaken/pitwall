using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public class TelemetryParseTests
{
    [Theory]
    [InlineData("5.89 km", 5890)]
    [InlineData("3.66 mi", 5890.5)]
    [InlineData("800 m", 800)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    [InlineData("abc", 0)]
    public void TrackLength(string? text, double expected) =>
        Assert.Equal(expected, TelemetryService.ParseTrackLength(text), 0);

    [Theory]
    [InlineData("60.00 kph", 60)]
    [InlineData("37.28 mph", 60)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void PitSpeedLimit(string? text, double expected) =>
        Assert.Equal(expected, TelemetryService.ParsePitSpeedKph(text), 0);

    [Theory]
    [InlineData("1800.0000 sec", 1800)]
    [InlineData("unlimited", -1)]
    [InlineData("", -1)]
    [InlineData(null, -1)]
    [InlineData("30 min", 1800)]
    public void Seconds(string? text, double expected) =>
        Assert.Equal(expected, TelemetryService.ParseSeconds(text), 6);

    [Theory]
    [InlineData("unlimited", -1)]
    [InlineData("17", 17)]
    [InlineData("30 laps", 30)]
    [InlineData(null, -1)]
    public void Limit(string? text, int expected) =>
        Assert.Equal(expected, TelemetryService.ParseLimit(text));

    [Theory]
    [InlineData("0xfc0706", 0xFC0706)]
    [InlineData("#FFDA59", 0xFFDA59)]
    [InlineData("0x1", 1)]
    [InlineData("zz", 0x9A9A94)]
    [InlineData(null, 0x9A9A94)]
    public void Color(string? text, int expected) =>
        Assert.Equal(expected, TelemetryService.ParseColor(text));

    [Theory]
    [InlineData("20.5 C", 20.5)]
    [InlineData("68 F", 20)]
    [InlineData(null, 0)]
    public void Temperature(string? text, double expected) =>
        Assert.Equal(expected, TelemetryService.ParseTempC(text), 1);
}
