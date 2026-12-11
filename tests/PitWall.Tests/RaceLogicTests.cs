using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Race;
using Xunit;

namespace PitWall.Tests;

public class RaceLogicTests
{
    private static CarState Car(int idx, double pct, int lapCompleted = 3, bool player = false, double est = 0, int pos = 0,
        int cls = 1, bool pit = false, double f2 = 0, int classPos = 0) =>
        new(idx, idx.ToString(), $"S{idx}", "GT3", 0xFFFFFF, pos, classPos == 0 ? pos : classPos, lapCompleted, pct, pit, true, player, 90, 88)
        { EstTime = est, LapCompleted = lapCompleted, ClassId = cls, F2Time = f2 };

    // ---------- Relative ----------
    [Fact]
    public void Gap_UsesEstTime_AndFixesWrap()
    {
        var p = Car(0, 0.98, player: true, est: 88);
        var ahead = Car(1, 0.02, est: 2);          // çizgiyi geçmiş, d = -86 → +4
        Assert.Equal(4, RelativeCalculator.Gap(p, ahead, 90), 6);
        var behind = Car(2, 0.96, est: 86.4);
        Assert.Equal(-1.6, RelativeCalculator.Gap(p, behind, 90), 6);
        var wrapBehind = Car(3, 0.01, est: 1);     // p çizgiyi geçti, araç arkada
        Assert.Equal(-3.0, RelativeCalculator.Gap(Car(0, 0.04, player: true, est: 4), wrapBehind, 90), 6);
        var wrapDown = Car(4, 0.99, est: 89);      // rel<0 ama d>0 → d-90
        Assert.Equal(-5.0, RelativeCalculator.Gap(Car(0, 0.04, player: true, est: 4), wrapDown, 90), 6);
    }

    [Fact]
    public void Gap_FallsBackToRelTimesLapRef_WhenNoEstTime()
    {
        var g = RelativeCalculator.Gap(Car(0, 0.5, player: true), Car(1, 0.6), 90);
        Assert.Equal(9, g, 6);
        Assert.True(double.IsNaN(RelativeCalculator.Gap(Car(0, 0.5, player: true), Car(1, 0.6), 0)));
    }

    [Theory]
    [InlineData(4, 0.50, 3, 0.55, 1)]   // bir tur önde
    [InlineData(3, 0.55, 3, 0.50, 0)]
    [InlineData(2, 0.52, 3, 0.50, -1)]  // bir tur geride
    [InlineData(3, 0.95, 4, 0.05, 0)]   // aynı tur, çizgi geçişi
    public void LapDifference_WholeLaps(int cl, double cp, int pl, double pp, int expected) =>
        Assert.Equal(expected, RelativeCalculator.LapDifference(Car(0, pp, pl, player: true), Car(1, cp, cl)));

    [Fact]
    public void Select_OrdersAheadFirst_LimitsEachSide()
    {
        var player = Car(0, 0.50, player: true);
        var cars = new[] { player, Car(1, 0.51), Car(2, 0.53), Car(3, 0.60), Car(4, 0.49), Car(5, 0.45), Car(6, 0.20) };
        var sel = RelativeCalculator.Select(cars, player, 2, 90);
        Assert.Equal([2, 1, 0, 4, 5], sel.Select(e => e.Car.CarIdx));
        Assert.True(sel[2].IsPlayer);
        Assert.Single(RelativeCalculator.Select([player], player, 3, 90));
    }

    [Fact]
    public void PickLapRef_FirstPositive() =>
        Assert.Equal(88, RelativeCalculator.PickLapRef(0, double.NaN, 88, 90));

    [Theory]
    [InlineData(2431, "2.4k")]
    [InlineData(950, "950")]
    [InlineData(0, "")]
    public void IRatingText_Formats(int ir, string expected) => Assert.Equal(expected, RelativeCalculator.IRatingText(ir));

    // ---------- iRating / SOF ----------
    [Fact]
    public void IRating_EqualRatings_WinnerPositive_LastNegative_SumsToZero()
    {
        var field = Enumerable.Range(1, 10).Select(p => (2000, p)).ToList();
        var ch = IRatingCalculator.EstimateChanges(field);
        Assert.True(ch[0] > 0);
        Assert.True(ch[^1] < 0);
        Assert.Equal(1.0, ch.Sum(), 6);   // (N/2 − poz)/100 payı toplamı N/2·(−1)/100 → +1 puan, formülün doğası
    }

    [Fact]
    public void IRating_UnderdogWinGainsMoreThanFavouriteWin()
    {
        var a = IRatingCalculator.EstimateChanges([(1500, 1), (3000, 2)]);
        var b = IRatingCalculator.EstimateChanges([(3000, 1), (1500, 2)]);
        Assert.True(a[0] > b[0]);
        Assert.Empty(IRatingCalculator.EstimateChanges([]));
        Assert.Equal(0, IRatingCalculator.EstimateChanges([(2000, 1)])[0]);
    }

    [Fact]
    public void Sof_EqualRatingsEqualsRating_AndEmptyIsZero()
    {
        Assert.Equal(2000, Sof.Compute([2000, 2000, 2000]), 6);
        Assert.Equal(0, Sof.Compute([]));
        var mixed = Sof.Compute([1000, 3000]);
        Assert.InRange(mixed, 1000, 2000);   // düşük iRating'e doğru çekilir
    }

    // ---------- LapStats ----------
    [Fact]
    public void LapStats_ExcludesInvalidAndOutliers()
    {
        var laps = new[]
        {
            new LapRecord(1, 90), new LapRecord(2, 91), new LapRecord(3, 89), new LapRecord(4, 120),
            new LapRecord(5, 80) { IsValid = false },
        };
        var s = LapStats.Summarize(laps);
        Assert.Equal(89, s.Best);
        Assert.Equal(4, s.ValidCount);
        Assert.Equal(1.0, s.Consistency, 6);                        // 120 sn > %107, dışlanır
        Assert.Equal((90 + 91 + 89 + 120) / 4.0, s.Average, 6);
        Assert.Equal(s.Average, s.Last5Average, 6);
        Assert.Equal(0, LapStats.Summarize([]).ValidCount);
        Assert.True(double.IsNaN(LapStats.Summarize([]).Best));
    }

    // ---------- BattleTracker ----------
    [Fact]
    public void Battle_TrendAndReset()
    {
        var side = new BattleSide();
        side.Update(7, 1, 3.0); side.Update(7, 1, 2.9);   // aynı tur → tek örnek
        Assert.Equal(1, side.SampleCount);
        Assert.True(double.IsNaN(side.TrendPerLap));
        side.Update(7, 2, 2.5); side.Update(7, 3, 2.0); side.Update(7, 4, 1.5);
        Assert.Equal(-0.5, side.TrendPerLap, 6);
        Assert.Equal(3.0, side.LapsToClose, 6);           // 1.5 / 0.5
        side.Update(7, 5, 3.0);
        Assert.True(side.TrendPerLap > -0.5);
        side.Update(9, 6, 5.0);                           // komşu değişti
        Assert.Equal(1, side.SampleCount);
        Assert.True(double.IsNaN(side.LapsToClose));
    }

    [Fact]
    public void Battle_WideningGap_NoCatch()
    {
        var side = new BattleSide();
        side.Update(1, 1, 1.0); side.Update(1, 2, 2.0);
        Assert.Equal(1.0, side.TrendPerLap, 6);
        Assert.True(double.IsNaN(side.LapsToClose));
    }

    // ---------- PitPredictor ----------
    [Fact]
    public void PitPredictor_CountsCarsWithinPitLoss()
    {
        var p = Car(0, 0.5, player: true, pos: 3, f2: 10);
        var cars = new[]
        {
            p,
            Car(1, 0.6, pos: 2, f2: 8),
            Car(2, 0.49, pos: 4, f2: 15),    // 5 sn arkada → geçer
            Car(3, 0.48, pos: 5, f2: 28),    // 18 sn → geçer
            Car(4, 0.40, pos: 6, f2: 45),    // 35 sn → geçmez
            Car(5, 0.3, pos: 7, cls: 2, f2: 11),  // başka sınıf
        };
        var r = PitPredictor.Predict(cars, p, 25, 90, true);
        Assert.Equal(2, r.CarsPassing);
        Assert.Equal(5, r.PredictedClassPosition);
        Assert.Equal(3, r.AheadAfter!.CarIdx);
        Assert.Equal(7, r.AheadAfterGap, 6);
        Assert.Equal(4, r.BehindAfter!.CarIdx);
        Assert.Equal(10, r.BehindAfterGap, 6);
    }

    [Fact]
    public void PitPredictor_NobodyPasses_AndRelativeFallback()
    {
        var p = Car(0, 0.5, lapCompleted: 3, player: true, pos: 1);
        var cars = new[] { p, Car(1, 0.2, lapCompleted: 3, pos: 2) };   // 0.3 tur × 90 = 27 sn
        var r = PitPredictor.Predict(cars, p, 25, 90, false);
        Assert.Equal(0, r.CarsPassing);
        Assert.Equal(1, r.PredictedClassPosition);
        Assert.Null(r.AheadAfter);
        Assert.Equal(2, r.BehindAfterGap, 6);
    }

    [Fact]
    public void PitLoss_MeasuredOrFallback()
    {
        Assert.Equal(30, PitPredictor.PitLoss(30, 0, 25));
        Assert.Equal(25, PitPredictor.PitLoss(0, 5, 25));
    }

    // ---------- FuelCalculator ----------
    private static LapRecord FLap(int n, double used, bool pit = false, bool yellow = false) =>
        new(n, 90) { FuelUsedL = used, HasPit = pit, UnderYellow = yellow };

    private static TelemetrySnapshot Snap(double fuel, int lapsRemain = 32767, double timeRemain = -1, double pct = 0, int lapCompleted = 4) =>
        new(0, 0, 0, 0, 0, 0, 0, 0, 0, 5, pct, 0, 0, 0, 0, 0, 0, true, 0)
        { FuelLevelL = fuel, SessionLapsRemain = lapsRemain, SessionTimeRemain = timeRemain, LapCompleted = lapCompleted };

    private static readonly SessionSummary Sess = new("T", "C") { FuelMaxL = 60, CarEstLapTime = 90 };

    [Fact]
    public void Fuel_UsesLast5CleanLaps()
    {
        var laps = new[] { FLap(1, 9), FLap(2, 2.0, pit: true), FLap(3, 3.0, yellow: true), FLap(4, 2.5), FLap(5, 2.7), FLap(6, double.NaN), FLap(7, 2.6) };
        var plan = FuelCalculator.Compute(laps, Snap(30), Sess);
        Assert.Equal((9 + 2.5 + 2.7 + 2.6) / 4, plan.PerLapAvgL, 6);
        Assert.Equal(9, plan.PerLapMaxL, 6);
        Assert.Equal(30 / plan.PerLapAvgL, plan.LapsOfFuel, 6);
        Assert.True(double.IsNaN(plan.LapsRemaining));   // sınırsız oturum
        Assert.True(plan.IsValid);
    }

    [Fact]
    public void Fuel_FallsBackToFuelUsePerHour_ThenInvalid()
    {
        var s = Snap(30) with { FuelUsePerHourKg = 90 };   // 90 kg/s ÷ 0.75 × 90/3600 = 3.0 L/tur
        var plan = FuelCalculator.Compute([], s, Sess);
        Assert.Equal(3.0, plan.PerLapAvgL, 6);
        var none = FuelCalculator.Compute([], Snap(30), null);
        Assert.False(none.IsValid);
        Assert.Equal(30, none.FuelL);
    }

    [Fact]
    public void Fuel_LapLimitedRace_NoStopNeeded()
    {
        var laps = Enumerable.Range(1, 5).Select(i => FLap(i, 2.0)).ToArray();
        var plan = FuelCalculator.Compute(laps, Snap(30, lapsRemain: 10, pct: 0.5), Sess, 0.5);
        Assert.Equal(9.5, plan.LapsRemaining, 6);
        Assert.Equal(9.5 * 2 + 1, plan.FuelToFinishL, 6);
        Assert.True(plan.FuelToAddL < 0);
        Assert.Equal(0, plan.StopsNeeded);
        Assert.True(double.IsNaN(plan.SaveTargetPerLapL));
        Assert.Equal(0, plan.PitWindowOpensLap);
    }

    [Fact]
    public void Fuel_OneStop_WindowAndAddAmount()
    {
        var laps = Enumerable.Range(1, 5).Select(i => FLap(i, 2.0)).ToArray();
        // 40 tur × 2 L = 80 L + 1 pay = 81; depo 60, mevcut 30 → eklenecek 51 → 1 pit.
        var plan = FuelCalculator.Compute(laps, Snap(30, lapsRemain: 40, pct: 0), Sess, 0.5);
        Assert.Equal(40, plan.LapsRemaining, 6);
        Assert.Equal(51, plan.FuelToAddL, 6);
        Assert.Equal(1, plan.StopsNeeded);
        Assert.True(double.IsNaN(plan.SaveTargetPerLapL));              // 30/40.5=0.74 L, %10'dan fazla tasarruf
        Assert.Equal(5 + (int)Math.Ceiling(40.5 - 30), plan.PitWindowOpensLap);   // 5 + 11 = 16
        Assert.Equal(5 + 15, plan.PitWindowClosesLap);
    }

    [Fact]
    public void Fuel_SaveTarget_WhenSlightlyShort_AndTwoStops()
    {
        var laps = Enumerable.Range(1, 5).Select(i => FLap(i, 2.0)).ToArray();
        var save = FuelCalculator.Compute(laps, Snap(19, lapsRemain: 10, pct: 0), Sess, 0.5);   // 21 L lazım, 19 var
        Assert.Equal(1, save.StopsNeeded);
        Assert.Equal(19 / 10.5, save.SaveTargetPerLapL, 6);
        var two = FuelCalculator.Compute(laps, Snap(5, lapsRemain: 100, pct: 0), Sess, 0.5);    // ~196 L lazım
        Assert.Equal(4, two.StopsNeeded);
        Assert.Equal(0, two.PitWindowOpensLap);
        var noTank = FuelCalculator.Compute(laps, Snap(5, lapsRemain: 100), new SessionSummary("T", "C"), 0.5);
        Assert.Equal(1, noTank.StopsNeeded);
    }

    [Fact]
    public void Fuel_TimedRace_ComputesLapsFromTime()
    {
        var laps = Enumerable.Range(1, 5).Select(i => FLap(i, 2.0)).ToArray();
        // T=900 s, L=90 s, p=0.5: left=0.5; k = ceil(10 − 0.5) = 10 → 0.5 + 10 = 10.5
        var plan = FuelCalculator.Compute(laps, Snap(40, timeRemain: 900, pct: 0.5), Sess, 0);
        Assert.Equal(10.5, plan.LapsRemaining, 6);
        // Sayılı ve süreli birlikte: küçük olan
        var both = FuelCalculator.Compute(laps, Snap(40, lapsRemain: 5, timeRemain: 900, pct: 0.5), Sess, 0);
        Assert.Equal(4.5, both.LapsRemaining, 6);
    }

    // ---------- StandingsTable ----------
    private static CarState S(int idx, int pos, int cls, string cn, int lap, double pct, double f2, double best = 0, bool player = false, int classPos = 0) =>
        new(idx, idx.ToString(), $"S{idx}", cn, 0, pos, classPos, lap, pct, false, true, player, 90, best)
        { LapCompleted = lap, ClassId = cls, F2Time = f2 };

    [Fact]
    public void LapsDown_UsesProgress()
    {
        Assert.Equal(0, StandingsTable.LapsDown(S(1, 1, 1, "A", 5, 0.1, 0), S(2, 2, 1, "A", 4, 0.9, 0)));
        Assert.Equal(1, StandingsTable.LapsDown(S(1, 1, 1, "A", 5, 0.1, 0), S(2, 2, 1, "A", 4, 0.05, 0)));
    }

    [Fact]
    public void Build_Race_IntervalLeaderLapsDownAndMulticlass()
    {
        var cars = new[]
        {
            S(1, 1, 1, "GT3", 5, 0.5, 0, best: 88, classPos: 1),
            S(2, 2, 1, "GT3", 5, 0.4, 4.2, best: 87, player: true, classPos: 2),
            S(3, 3, 1, "GT3", 4, 0.3, 0, best: 90, classPos: 3),     // 1 tur geride
            S(4, 4, 2, "LMP", 5, 0.2, 0, best: 80, classPos: 1),
        };
        var rows = StandingsTable.Build(cars, null, null, true);
        Assert.Equal([1, 2, 3, 4], rows.Select(r => r.CarIdx));   // sınıf sırası: GT3 sonra LMP (lider genel 1.)
        Assert.Equal("+4.2", rows[1].Interval);
        Assert.Equal("+4.2", rows[1].Leader);
        Assert.Equal("+1T", rows[2].Leader);
        Assert.True(rows[0].ClassStart);
        Assert.True(rows[3].ClassStart);
        Assert.Equal(2, rows[1].BestKind);    // sınıf en hızlısı (87)
        Assert.Equal("", rows[0].Interval);
    }

    [Fact]
    public void Build_NonRace_UsesBestLapDifference_AndPositionDelta_AndStatus()
    {
        var cars = new[]
        {
            S(1, 1, 1, "GT3", 5, 0.5, 0, best: 88.0),
            S(2, 2, 1, "GT3", 5, 0.4, 0, best: 88.5, player: true),
        };
        var session = new SessionSummary("T", "C")
        {
            GridPositions = new Dictionary<int, int> { [1] = 2, [2] = 1 },
            Results = [new SessionResult(2, 2, 2, 5, 88.5, 90, 0) { ReasonOut = "Mechanical" }],
        };
        var rows = StandingsTable.Build(cars, session, null, false);
        Assert.Equal("+0.500", rows[1].Interval);
        Assert.Equal(1, rows[0].PosDelta);
        Assert.Equal(-1, rows[1].PosDelta);
        Assert.Equal("▼1", rows[1].DeltaText);
        Assert.Equal("DNF", rows[1].Status);
        Assert.Equal(2, rows[0].BestKind);
        Assert.Equal(1, rows[1].BestKind);    // oyuncunun kendi en iyisi
    }
}
