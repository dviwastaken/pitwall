using PitWall.Models;
using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public class StandingsTests
{
    private static CarState Car(int idx, double pct, int pos = 0, bool player = false, bool pit = false) =>
        new(idx, idx.ToString(), $"Sürücü{idx}", "GT3", 0xFFFFFF, pos, pos, 3, pct, pit, true, player, 90, 88);

    [Theory]
    [InlineData(0.10, 0.20, 0.10)]
    [InlineData(0.95, 0.05, 0.10)]   // çizgiyi geçerken sarma
    [InlineData(0.05, 0.95, -0.10)]
    public void RelativePct_WrapsAroundStartFinish(double from, double to, double expected) =>
        Assert.Equal(expected, Standings.RelativePct(from, to), 6);

    [Fact]
    public void GapSeconds_ScalesByLapTime() =>
        Assert.Equal(9.0, Standings.GapSeconds(0.50, 0.60, 90), 6);

    [Fact]
    public void Neighbours_PicksClosestAheadAndBehind_SkippingPitAndPlayer()
    {
        var cars = new[]
        {
            Car(0, 0.50, player: true),
            Car(1, 0.52),               // en yakın önde
            Car(2, 0.60),
            Car(3, 0.47),               // en yakın arkada
            Car(4, 0.51, pit: true),    // pitte: atlanır
        };

        var (ahead, behind) = Standings.Neighbours(cars, 0.50, 90);

        Assert.Equal(1, ahead!.Car.CarIdx);
        Assert.Equal(1.8, ahead.GapSeconds, 6);
        Assert.Equal(3, behind!.Car.CarIdx);
        Assert.Equal(-2.7, behind.GapSeconds, 6);
    }

    [Fact]
    public void Neighbours_ReturnsNullWhenAlone()
    {
        var (ahead, behind) = Standings.Neighbours([Car(0, 0.5, player: true)], 0.5, 90);
        Assert.Null(ahead);
        Assert.Null(behind);
    }

    [Fact]
    public void Rows_OrdersByPosition_PositionlessLast()
    {
        var cars = new[] { Car(1, 0.1, pos: 2), Car(2, 0.2, pos: 0), Car(3, 0.3, pos: 1, player: true) };

        var rows = Standings.Rows(cars, 90);

        Assert.Equal([3, 1, 2], rows.Select(r => r.CarIdx));
        Assert.Equal("—", rows[0].GapText);
    }

    [Fact]
    public void FormatGap_UsesSign() =>
        Assert.Equal(["+" + 1.5.ToString("F1"), "−" + 0.8.ToString("F1")], new[] { Standings.FormatGap(1.5), Standings.FormatGap(-0.8) });

    [Theory]
    [InlineData("0xFFDA59", 0xFFDA59)]
    [InlineData("#33CEFF", 0x33CEFF)]
    [InlineData(null, 0x9A9A94)]
    public void ParseColor_HandlesFormats(string? input, int expected) =>
        Assert.Equal(expected, TelemetryService.ParseColor(input));
}
