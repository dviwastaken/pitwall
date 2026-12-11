using PitWall.Models;

namespace PitWall.Services;

/// <summary>Yakıt planı. NaN = bilinmiyor. SÖZLEŞME: yalnızca eklenebilir.</summary>
public sealed record FuelPlan
{
    /// <summary>Şimdiki yakıt (L).</summary>
    public double FuelL { get; init; } = double.NaN;
    /// <summary>Son temiz yeşil bayrak turlarının ortalaması (L/tur).</summary>
    public double PerLapAvgL { get; init; } = double.NaN;
    public double PerLapMaxL { get; init; } = double.NaN;
    /// <summary>Bu yakıtla kaç tur gidilir.</summary>
    public double LapsOfFuel { get; init; } = double.NaN;
    /// <summary>Oturum sonuna kalan tur (tahmin, içinde bulunulan tur dahil).</summary>
    public double LapsRemaining { get; init; } = double.NaN;
    /// <summary>Bitirmek için gereken toplam yakıt (pay dahil).</summary>
    public double FuelToFinishL { get; init; } = double.NaN;
    /// <summary>Eklenmesi gereken yakıt; ≤ 0 ise gerek yok.</summary>
    public double FuelToAddL { get; init; } = double.NaN;
    public int StopsNeeded { get; init; }
    /// <summary>Pitsiz bitirmek için tur başına hedef tüketim (L).</summary>
    public double SaveTargetPerLapL { get; init; } = double.NaN;
    /// <summary>Tek pitle bitirmek için en erken pit turu (0 = gerek yok / bilinmiyor).</summary>
    public int PitWindowOpensLap { get; init; }
    /// <summary>Pencere kapanmadan en geç pit turu (yakıt bitmeden); 0 = bilinmiyor / gerek yok.</summary>
    public int PitWindowClosesLap { get; init; }
    /// <summary>Tahmini ortalama tur süresi (s); bilinmiyorsa NaN.</summary>
    public double AvgLapTime { get; init; } = double.NaN;
    public bool IsValid => !double.IsNaN(PerLapAvgL);
}

public static class FuelCalculator
{
    private const int SampleLaps = 5;

    /// <summary>
    /// Tur kayıtları ve anlık kareden yakıt planı çıkarır.
    /// Tüketim: pitsiz, sarısız, sonlu FuelUsedL &gt; 0 olan son 5 tur; yoksa FuelUsePerHour ile tahmin.
    /// Kalan tur: sayılı yarışta SessionLapsRemain − LapDistPct (içinde bulunulan tur bitmeyen kısmı kadar sayılır);
    /// süreli yarışta zaman dolunca çizgiyi geçene kadar: (1−p) + max(0, ceil(T/L − (1−p))). İkisi de varsa küçüğü.
    /// Pit penceresi tek pitle bitirilebiliyorsa (StopsNeeded == 1) anlamlıdır: en erken tur, depoya sığacak kadar kalana dek;
    /// en geç tur, mevcut yakıtın yettiği son tur.
    /// </summary>
    public static FuelPlan Compute(IReadOnlyList<LapRecord> laps, TelemetrySnapshot snapshot, SessionSummary? session, double marginLaps = 0.5)
    {
        var fuel = snapshot.FuelLevelL;
        var used = new List<double>(SampleLaps);
        var times = new List<double>(SampleLaps);
        var bestValid = double.NaN;
        for (var i = laps.Count - 1; i >= 0; i--)
        {
            var l = laps[i];
            if (l.IsValid && l.LapTime > 0 && (double.IsNaN(bestValid) || l.LapTime < bestValid)) bestValid = l.LapTime;
            if (used.Count < SampleLaps && !l.HasPit && !l.UnderYellow && l.FuelUsedL > 0 && double.IsFinite(l.FuelUsedL))
            {
                used.Add(l.FuelUsedL);
                if (l.LapTime > 0) times.Add(l.LapTime);
            }
        }

        var lapTime = times.Count > 0 ? times.Average() : !double.IsNaN(bestValid) ? bestValid : session?.CarEstLapTime ?? 0;
        double avg, max;
        if (used.Count > 0) { avg = used.Average(); max = used.Max(); }
        else if (snapshot.FuelUsePerHourKg > 0 && lapTime > 0)
        {
            var kgPerL = session is { FuelKgPerL: > 0 } ? session.FuelKgPerL : 0.75;
            avg = max = snapshot.FuelUsePerHourKg / kgPerL * lapTime / 3600.0;
        }
        else return new FuelPlan { FuelL = fuel };

        var p = Math.Clamp(snapshot.LapDistPct, 0, 1);
        var lapsOfFuel = fuel / avg;

        var remaining = double.NaN;
        if (snapshot.SessionLapsRemain is > 0 and < 32767) remaining = Math.Max(0, snapshot.SessionLapsRemain - p);
        if (snapshot.SessionTimeRemain is > 0 and < 1e6 && lapTime > 0)
        {
            var left = 1 - p;
            var byTime = left + Math.Max(0, Math.Ceiling(snapshot.SessionTimeRemain / lapTime - left));
            remaining = double.IsNaN(remaining) ? byTime : Math.Min(remaining, byTime);
        }

        var plan = new FuelPlan
        {
            FuelL = fuel, PerLapAvgL = avg, PerLapMaxL = max, LapsOfFuel = lapsOfFuel, LapsRemaining = remaining,
            AvgLapTime = lapTime > 0 ? lapTime : double.NaN,
        };
        if (double.IsNaN(remaining)) return plan;

        var toFinish = remaining * avg + marginLaps * avg;
        var toAdd = toFinish - fuel;
        var tank = session?.FuelMaxL ?? 0;
        var stops = toAdd <= 0 ? 0 : tank > 0 ? (int)Math.Ceiling(toAdd / tank) : 1;

        var save = double.NaN;
        if (toAdd > 0 && remaining + marginLaps > 0)
        {
            var target = fuel / (remaining + marginLaps);
            if (target >= avg * 0.9) save = target;
        }

        var opens = 0;
        var closes = 0;
        if (stops == 1 && tank > 0)
        {
            var cur = snapshot.LapCompleted + 1;
            opens = cur + Math.Max(0, (int)Math.Ceiling(remaining + marginLaps - tank / avg));
            closes = cur + Math.Max(0, (int)Math.Floor(lapsOfFuel));
            if (opens > closes) opens = closes;
        }

        return plan with
        {
            FuelToFinishL = toFinish, FuelToAddL = toAdd, StopsNeeded = stops,
            SaveTargetPerLapL = save, PitWindowOpensLap = opens, PitWindowClosesLap = closes,
        };
    }
}
