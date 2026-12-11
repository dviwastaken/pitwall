using PitWall.Models;

namespace PitWall.Services.Race;

/// <summary>Şimdi pite girersek: tahmini sınıf sırası ve pitten çıkışta etrafımızdaki araçlar.</summary>
public sealed record PitPrediction(
    double PitLoss,
    int CurrentClassPosition,
    int PredictedClassPosition,
    int CarsPassing,
    CarState? AheadAfter,
    double AheadAfterGap,
    CarState? BehindAfter,
    double BehindAfterGap);

public static class PitPredictor
{
    /// <summary>Rakibin bize göre arkada kaldığı süre (+ = arkada). Yarışta F2Time farkı, yoksa tur ilerlemesi × lapRef.</summary>
    public static double RaceGapBehind(CarState player, CarState car, bool useF2Time, double lapRef)
    {
        if (useF2Time && player.F2Time > 0 && car.F2Time > 0) return car.F2Time - player.F2Time;
        return (player.Progress - car.Progress) * lapRef;
    }

    /// <summary>Aynı sınıftaki araçlarla pit sonrası konumu tahmin eder. Pit kaybından daha yakın arkadaki araçlar geçer.</summary>
    public static PitPrediction Predict(IReadOnlyList<CarState> cars, CarState player, double pitLoss, double lapRef, bool useF2Time)
    {
        var same = cars.Where(c => c.CarIdx != player.CarIdx && c.ClassId == player.ClassId && c.ClassName == player.ClassName).ToList();

        var behind = same.Where(c => IsBehind(c, player)).Select(c => (car: c, gap: RaceGapBehind(player, c, useF2Time, lapRef)))
            .OrderBy(x => x.gap).ToList();
        var aheadCars = same.Where(c => !IsBehind(c, player)).Select(c => (car: c, gap: -RaceGapBehind(player, c, useF2Time, lapRef)))
            .OrderBy(x => x.gap).ToList();

        var passing = behind.Where(x => x.gap < pitLoss).ToList();
        var notPassing = behind.Where(x => x.gap >= pitLoss).ToList();

        CarState? aheadAfter; double aheadGap;
        if (passing.Count > 0)
        {
            var last = passing[^1];
            aheadAfter = last.car;
            aheadGap = pitLoss - last.gap;
        }
        else if (aheadCars.Count > 0)
        {
            aheadAfter = aheadCars[0].car;
            aheadGap = aheadCars[0].gap + pitLoss;
        }
        else { aheadAfter = null; aheadGap = double.NaN; }

        var behindAfter = notPassing.Count > 0 ? notPassing[0].car : null;
        var behindGap = notPassing.Count > 0 ? notPassing[0].gap - pitLoss : double.NaN;

        var current = player.ClassPosition > 0 ? player.ClassPosition : aheadCars.Count + 1;
        return new PitPrediction(pitLoss, current, current + passing.Count, passing.Count, aheadAfter, aheadGap, behindAfter, behindGap);
    }

    private static bool IsBehind(CarState c, CarState player)
    {
        if (c.ClassPosition > 0 && player.ClassPosition > 0) return c.ClassPosition > player.ClassPosition;
        return c.Progress < player.Progress;
    }

    /// <summary>Ölçülmüş pit süresi varsa (+servis payı) onu, yoksa ayardaki varsayılanı kullanır.</summary>
    public static double PitLoss(double measuredPitDuration, double serviceSeconds, double fallback) =>
        measuredPitDuration > 1 ? measuredPitDuration + Math.Max(0, serviceSeconds) : fallback;
}
