using PitWall.Models;

namespace PitWall.Services;

public sealed record StandingRow(
    int CarIdx,
    int Position,
    string Number,
    string Name,
    string ClassName,
    int ClassColor,
    string GapText,
    string LastText,
    bool OnPitRoad,
    bool IsPlayer)
{
    public string PosText => Position > 0 ? Position.ToString() : "—";
    public string PitText => OnPitRoad ? "PIT" : "";
}

public sealed record Neighbour(CarState Car, double GapSeconds);

public static class Standings
{
    /// <summary>Pist üzerinde <paramref name="from"/>'dan <paramref name="to"/>'ya göreli mesafe, [-0.5, 0.5).</summary>
    public static double RelativePct(double from, double to)
    {
        var d = to - from;
        return d - Math.Floor(d + 0.5);
    }

    /// <summary>Yaklaşık saniye farkı: göreli tur yüzdesi × oyuncunun referans tur süresi. Pozitif = rakip önünde.</summary>
    public static double GapSeconds(double playerPct, double carPct, double refLapSeconds) =>
        RelativePct(playerPct, carPct) * refLapSeconds;

    public static List<StandingRow> Rows(IReadOnlyList<CarState> cars, double refLapSeconds)
    {
        var player = cars.FirstOrDefault(c => c.IsPlayer);

        return cars
            .OrderBy(c => c.Position > 0 ? 0 : 1)
            .ThenBy(c => c.Position)
            .ThenByDescending(c => c.Lap + c.LapDistPct)
            .Select(c => new StandingRow(
                c.CarIdx, c.Position, c.Number, c.Name, c.ClassName, c.ClassColor,
                GapText(c, player, refLapSeconds),
                c.LastLapTime > 0 ? FormatLap(c.LastLapTime) : "—",
                c.OnPitRoad, c.IsPlayer))
            .ToList();
    }

    /// <summary>Pistte (pit yolu hariç) oyuncunun hemen önündeki ve arkasındaki araç.</summary>
    public static (Neighbour? Ahead, Neighbour? Behind) Neighbours(
        IReadOnlyList<CarState> cars, double playerPct, double refLapSeconds)
    {
        Neighbour? ahead = null, behind = null;
        double aheadRel = double.MaxValue, behindRel = double.MinValue;

        foreach (var c in cars)
        {
            if (c.IsPlayer || !c.OnTrack || c.OnPitRoad) continue;
            var rel = RelativePct(playerPct, c.LapDistPct);
            if (rel > 0 && rel < aheadRel) { aheadRel = rel; ahead = new Neighbour(c, rel * refLapSeconds); }
            else if (rel <= 0 && rel > behindRel) { behindRel = rel; behind = new Neighbour(c, rel * refLapSeconds); }
        }

        return (ahead, behind);
    }

    public static string FormatGap(double seconds) =>
        seconds >= 0 ? $"+{seconds:F1}" : $"−{-seconds:F1}";

    public static string FormatLap(double seconds)
    {
        var m = (int)(seconds / 60);
        return $"{m}:{seconds - m * 60:00.000}";
    }

    private static string GapText(CarState c, CarState? player, double refLap)
    {
        if (c.IsPlayer || player == null || refLap <= 0 || !c.OnTrack) return "—";
        return FormatGap(GapSeconds(player.LapDistPct, c.LapDistPct, refLap));
    }
}
