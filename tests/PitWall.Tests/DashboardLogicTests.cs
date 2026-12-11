using PitWall.Models;
using PitWall.Services.Live;
using Xunit;

namespace PitWall.Tests;

public class DashboardLogicTests
{
    [Fact]
    public void Flag_Priority_RedBeatsEverything() =>
        Assert.Equal("KIRMIZI", FlagDecoder.Pick(FlagBits.Red | FlagBits.Yellow | FlagBits.Blue | FlagBits.Checkered, true)!.Label);

    [Theory]
    [InlineData(FlagBits.Black, "SİYAH")]
    [InlineData(FlagBits.Disqualify | FlagBits.Yellow, "SİYAH")]
    [InlineData(FlagBits.Repair | FlagBits.Checkered, "TAMİR")]
    [InlineData(FlagBits.Checkered | FlagBits.White, "DAMA")]
    [InlineData(FlagBits.White | FlagBits.Yellow, "BEYAZ")]
    [InlineData(FlagBits.YellowWaving | FlagBits.Blue, "SARI")]
    [InlineData(FlagBits.CautionWaving, "SARI")]
    [InlineData(FlagBits.Blue | FlagBits.Debris, "MAVİ")]
    [InlineData(FlagBits.Debris, "DEBRİS")]
    public void Flag_Labels(int flags, string label) => Assert.Equal(label, FlagDecoder.Pick(flags, false)!.Label);

    [Fact]
    public void Flag_None_IsNull() => Assert.Null(FlagDecoder.Pick(0, false));

    [Fact]
    public void Flag_Green_OnlyFiveSeconds()
    {
        var d = new FlagDecoder();
        Assert.Equal("YEŞİL", d.Update(FlagBits.Green, 100)!.Label);
        Assert.Equal("YEŞİL", d.Update(FlagBits.Green, 104.9)!.Label);
        Assert.Null(d.Update(FlagBits.Green, 105.5));
        Assert.Null(d.Update(0, 106));
        Assert.Equal("YEŞİL", d.Update(FlagBits.Green, 200)!.Label);
    }

    [Fact]
    public void Shift_Thresholds_FallbackToRedline()
    {
        var s = new SessionSummary("T", "C") { RedlineRpm = 8000 };
        var (f, sh, b) = ShiftLightLogic.Thresholds(s, 0);
        Assert.Equal(6400, f, 3); Assert.Equal(7600, sh, 3); Assert.Equal(7840, b, 3);
    }

    [Fact]
    public void Shift_Thresholds_UsesSessionValuesThenMaxSeen()
    {
        var s = new SessionSummary("T", "C") { ShiftRpmFirst = 5000, ShiftRpmShift = 6000, ShiftRpmBlink = 6500 };
        Assert.Equal((5000.0, 6000.0, 6500.0), ShiftLightLogic.Thresholds(s, 9000));
        var (f, _, _) = ShiftLightLogic.Thresholds(null, 5000);
        Assert.Equal(4000, f, 3);
        Assert.Equal((0.0, 0.0, 0.0), ShiftLightLogic.Thresholds(null, 0));
    }

    [Fact]
    public void Shift_LitCount_RampsAndBlinks()
    {
        Assert.Equal(0, ShiftLightLogic.LitCount(5999, 6000, 8000, 10));
        Assert.Equal(1, ShiftLightLogic.LitCount(6000, 6000, 8000, 10));
        Assert.Equal(5, ShiftLightLogic.LitCount(7000, 6000, 8000, 10));
        Assert.Equal(10, ShiftLightLogic.LitCount(8000, 6000, 8000, 10));
        Assert.Equal(0, ShiftLightLogic.LitCount(7000, 0, 0, 10));
        Assert.True(ShiftLightLogic.ShouldBlink(8000, 8000));
        Assert.False(ShiftLightLogic.ShouldBlink(7999, 8000));
        Assert.False(ShiftLightLogic.ShouldBlink(9000, 0));
    }

    [Fact]
    public void Shift_Zones_GreenAmberRed()
    {
        Assert.Equal(LedZone.Green, ShiftLightLogic.Zone(0, 14));
        Assert.Equal(LedZone.Amber, ShiftLightLogic.Zone(8, 14));
        Assert.Equal(LedZone.Red, ShiftLightLogic.Zone(13, 14));
    }

    [Fact]
    public void DeltaTrend_RateSignAndReset()
    {
        var t = new DeltaTrend();
        Assert.Equal(0, t.Rate());
        for (var i = 0; i <= 10; i++) t.Add(i * 0.1, 0.5 - i * 0.05); // 0.5 s/s kazanç
        Assert.Equal(-0.5, t.Rate(), 3);
        t.Add(1.1, double.NaN);
        Assert.Equal(0, t.Rate());
        for (var i = 0; i <= 5; i++) t.Add(2 + i * 0.1, i * 0.1);
        Assert.Equal(1.0, t.Rate(), 3);
    }

    [Fact]
    public void DeltaTrend_OnlyLooksAtLastSecond()
    {
        var t = new DeltaTrend();
        for (var i = 0; i < 30; i++) t.Add(i * 0.1, i < 20 ? 0 : (i - 20) * 0.1); // son 1 sn: eğim 1
        Assert.Equal(1.0, t.Rate(), 2);
    }

    [Fact]
    public void EngineWarnings_DecodeBits()
    {
        var w = EngineWarningDecoder.Decode(0x01 | 0x40);
        Assert.True(w.Water); Assert.True(w.OilTemp); Assert.False(w.OilPressure); Assert.True(w.Any);
        Assert.False(EngineWarningDecoder.Decode(0x10 | 0x20).Any);
        Assert.True(EngineWarningDecoder.Decode(0x08).Stalled);
    }

    [Theory]
    [InlineData(0, "—")] [InlineData(1, "KURU")] [InlineData(4, "NEMLİ")] [InlineData(5, "ISLAK")] [InlineData(6, "ÇOK ISLAK")]
    public void Wetness_Text(int w, string t) => Assert.Equal(t, WetnessText.Of(w));

    [Fact]
    public void TireColor_Scale()
    {
        Assert.Equal(TireColor.NoData, TireColor.Temp(0));
        Assert.Equal(TireColor.Temp(30), TireColor.Temp(60));          // soğuk = mavi
        Assert.Equal(TireColor.Temp(80), TireColor.Temp(95));          // yeşil bandı
        Assert.Equal(TireColor.Temp(105), TireColor.Temp(130));        // sıcak = kırmızı
        Assert.NotEqual(TireColor.Temp(60), TireColor.Temp(80));
        Assert.NotEqual(TireColor.Temp(95), TireColor.Temp(105));
    }

    private static CarState Car(int idx, double pct, bool player = false, bool pit = false, bool onTrack = true) =>
        new(idx, idx.ToString(), "S", "GT3", 0, idx, idx, 1, pct, pit, onTrack, player, 90, 88);

    [Fact]
    public void Radar_FiltersAndComputesMeters()
    {
        var cars = new[]
        {
            Car(0, 0.500, player: true), Car(1, 0.5002),               // 0.0002 × 5000 = 1 m önde
            Car(2, 0.4990),                                            // −5 m
            Car(3, 0.510), Car(4, 0.5002, pit: true), Car(5, 0.5001, onTrack: false),
        };
        var list = new List<RadarBlip>();
        RadarLogic.Blips(cars, 0.500, 5000, list);
        Assert.Equal([1, 2], list.Select(b => b.CarIdx).ToArray());
        Assert.Equal(1.0, list[0].Meters, 3);
        Assert.Equal(-5.0, list[1].Meters, 3);
        Assert.True(list[0].Overlap); Assert.False(list[1].Overlap);
    }

    [Fact]
    public void Radar_WrapsAroundStartFinish_AndHandlesNoTrackLength()
    {
        var list = new List<RadarBlip>();
        RadarLogic.Blips([Car(1, 0.001)], 0.999, 5000, list);
        Assert.Equal(10.0, list.Single().Meters, 3);
        RadarLogic.Blips([Car(1, 0.001)], 0.999, 0, list);
        Assert.Empty(list);
    }

    [Theory]
    [InlineData(0, false, false)] [InlineData(1, false, false)] [InlineData(2, true, false)] [InlineData(3, false, true)]
    [InlineData(4, true, true)] [InlineData(5, true, false)] [InlineData(6, false, true)]
    public void Radar_Sides(int v, bool l, bool r) => Assert.Equal((l, r), RadarLogic.Sides(v));

    [Fact]
    public void Sectors_Classification()
    {
        Assert.Equal(SectorState.Purple, SectorLogic.Classify(30.0, 30.0));
        Assert.Equal(SectorState.Purple, SectorLogic.Classify(29.9, 30.0));
        Assert.Equal(SectorState.Green, SectorLogic.Classify(30.1, 30.0));
        Assert.Equal(SectorState.Amber, SectorLogic.Classify(30.2, 30.0));
        Assert.Equal(SectorState.Pending, SectorLogic.Classify(double.NaN, 30.0));
        var st = SectorLogic.States(3, [30.0, 40.5], [30.0, 40.0, 20.0]);
        Assert.Equal([SectorState.Purple, SectorState.Amber, SectorState.Pending], st);
    }

    [Fact]
    public void Format_Helpers()
    {
        Assert.Equal("YARIŞ", DashboardFormat.SessionType("Race"));
        Assert.Equal("SIRALAMA", DashboardFormat.SessionType("Lone Qualify"));
        Assert.Equal("ANTRENMAN", DashboardFormat.SessionType("Practice"));
        Assert.Equal("—", DashboardFormat.SessionType(""));
        Assert.Equal("1:01:05", DashboardFormat.Remaining(3665));
        Assert.Equal("12:34", DashboardFormat.Remaining(754));
        Assert.Null(DashboardFormat.Remaining(-1));
        Assert.Null(DashboardFormat.Remaining(1e7));
        Assert.Null(DashboardFormat.LapsRemaining(32767));
        Assert.Equal("5", DashboardFormat.LapsRemaining(5));
        Assert.Equal("+0.123", DashboardFormat.Delta(0.1234));
        Assert.Equal("−0.500", DashboardFormat.Delta(-0.5));
        Assert.Equal("—", DashboardFormat.Delta(double.NaN));
        Assert.Equal("1:30.500", DashboardFormat.Lap(90.5));
        Assert.Equal("—", DashboardFormat.Lap(double.NaN));
        Assert.Equal("4x / 17", DashboardFormat.Incidents(4, 17));
        Assert.Equal("4x", DashboardFormat.Incidents(4, -1));
    }

    [Theory]
    [InlineData(4, 17, 0)] [InlineData(9, 17, 1)] [InlineData(14, 17, 2)] [InlineData(5, -1, -1)]
    public void IncidentLevel(int c, int l, int level) => Assert.Equal(level, DashboardFormat.IncidentLevel(c, l));
}
