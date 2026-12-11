using PitWall.Models;

namespace PitWall.Services.Race;

/// <summary>Relative tablosundaki bir satır. Rel: pist üzerinde göreli konum [-0.5, 0.5); GapSeconds: işaretli süre (+ = önde).
/// LapsAhead: ≥1 ise araç bizi turlamış, ≤-1 ise biz onu turladık.</summary>
public sealed record RelativeEntry(CarState Car, double Rel, double GapSeconds, int LapsAhead, bool IsPlayer);

public static class RelativeCalculator
{
    /// <summary>İlk pozitif değeri döndürür (en iyi / son / oturum tahmini / sınıf tahmini); yoksa 0.</summary>
    public static double PickLapRef(params double[] candidates)
    {
        foreach (var c in candidates)
            if (c > 0 && !double.IsNaN(c) && !double.IsInfinity(c)) return c;
        return 0;
    }

    /// <summary>İşaretli süre farkı (+ = rakip önde). EstTime yoksa rel × lapRef. lapRef bilinmiyorsa NaN.</summary>
    public static double Gap(CarState player, CarState car, double lapRef)
    {
        var rel = Standings.RelativePct(player.LapDistPct, car.LapDistPct);
        if (lapRef <= 0) return double.NaN;
        if (player.EstTime > 0 && car.EstTime > 0)
        {
            var d = car.EstTime - player.EstTime;
            if (rel > 0 && d < 0) d += lapRef;
            else if (rel < 0 && d > 0) d -= lapRef;
            return d;
        }
        return rel * lapRef;
    }

    /// <summary>Tam tur farkı: + = rakip en az bir tur önde (bizi turluyor), − = biz onu turladık.</summary>
    public static int LapDifference(CarState player, CarState car)
    {
        var rel = Standings.RelativePct(player.LapDistPct, car.LapDistPct);
        return (int)Math.Round(car.Progress - player.Progress - rel);
    }

    /// <summary>Oyuncunun etrafındaki ±n araç; önde olanlar üstte (en uzak en üstte), oyuncu ortada, arkadakiler altta.</summary>
    public static List<RelativeEntry> Select(IReadOnlyList<CarState> cars, CarState player, int eachSide, double lapRef)
    {
        var ahead = new List<RelativeEntry>();
        var behind = new List<RelativeEntry>();
        foreach (var c in cars)
        {
            if (c.CarIdx == player.CarIdx || c.IsPlayer || !c.OnTrack) continue;
            var rel = Standings.RelativePct(player.LapDistPct, c.LapDistPct);
            var e = new RelativeEntry(c, rel, Gap(player, c, lapRef), LapDifference(player, c), false);
            if (rel > 0) ahead.Add(e); else behind.Add(e);
        }

        ahead.Sort((a, b) => a.Rel.CompareTo(b.Rel));
        behind.Sort((a, b) => b.Rel.CompareTo(a.Rel));
        var n = Math.Max(0, eachSide);
        var result = new List<RelativeEntry>(2 * n + 1);
        for (var i = Math.Min(n, ahead.Count) - 1; i >= 0; i--) result.Add(ahead[i]);
        result.Add(new RelativeEntry(player, 0, 0, 0, true));
        for (var i = 0; i < Math.Min(n, behind.Count); i++) result.Add(behind[i]);
        return result;
    }

    /// <summary>Kısa iRating metni: 2431 → "2.4k".</summary>
    public static string IRatingText(int iRating) =>
        iRating <= 0 ? "" : iRating >= 1000 ? (iRating / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "k" : iRating.ToString();
}
