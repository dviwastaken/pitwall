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

/// <summary>Sıralama tablosunun tam satırı. Yalnızca basit alanlar içerir; kayıt eşitliği ile yerinde güncelleme yapılır.</summary>
public sealed record FullRow(
    int CarIdx, int Position, int ClassPosition, string Number, string Name, string ClassName, int ClassColor,
    int IRating, string License, int LicenseColor,
    string Interval, string Leader, string Last, string Best, int BestKind,
    int Laps, int Pits, int PosDelta, string Status, bool OnPitRoad, bool IsPlayer, bool ClassStart)
{
    public string PosText => Position > 0 ? Position.ToString() : "—";
    public string ClassPosText => ClassPosition > 0 ? ClassPosition.ToString() : "—";
    public string IRText => Race.RelativeCalculator.IRatingText(IRating);
    public string DeltaText => PosDelta > 0 ? $"▲{PosDelta}" : PosDelta < 0 ? $"▼{-PosDelta}" : "";
    public string PitsText => Pits > 0 ? Pits.ToString() : "";
}

public static class StandingsTable
{
    /// <summary>Verilen aracın önündeki araca göre tam tur farkı (0 = turlanmadı).</summary>
    public static int LapsDown(CarState ahead, CarState car) =>
        Math.Max(0, (int)Math.Floor(ahead.Progress - car.Progress + 1e-9));

    /// <summary>Yarışta: turlanmışsa "+nT", değilse F2Time farkı; non-yarışta en iyi tur farkı. Bilinmiyorsa "—".</summary>
    public static string GapText(CarState ahead, CarState car, bool isRace, double carBest, double aheadBest)
    {
        if (ahead.CarIdx == car.CarIdx) return "";
        if (isRace)
        {
            var down = LapsDown(ahead, car);
            if (down > 0) return $"+{down}T";
            if (car.F2Time > 0 && car.F2Time >= ahead.F2Time) return "+" + (car.F2Time - ahead.F2Time).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
            return "—";
        }
        return carBest > 0 && aheadBest > 0 ? "+" + (carBest - aheadBest).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) : "—";
    }

    public static string StatusText(CarState car, SessionResult? result)
    {
        var reason = result?.ReasonOut ?? "";
        if (reason.Length > 0 && !reason.Equals("Running", StringComparison.OrdinalIgnoreCase))
            return reason.Contains("Disconnect", StringComparison.OrdinalIgnoreCase) ? "ÇIKIŞ" : "DNF";
        if (car.OnPitRoad) return "PIT";
        return car.TrackSurface == -1 && car.Lap <= 0 ? "ÇIKIŞ" : "";
    }

    public static List<FullRow> Build(IReadOnlyList<CarState> cars, SessionSummary? session,
        IReadOnlyDictionary<int, CarStats>? stats, bool isRace)
    {
        var results = new Dictionary<int, SessionResult>();
        if (session != null) foreach (var r in session.Results) results[r.CarIdx] = r;
        var hidden = new HashSet<int>();
        if (session != null) foreach (var d in session.Drivers) if (d.IsPaceCar || d.IsSpectator) hidden.Add(d.CarIdx);

        var list = cars.Where(c => !hidden.Contains(c.CarIdx) && (c.Position > 0 || c.Lap > 0 || c.IsPlayer)).ToList();
        var multi = list.Select(c => c.ClassId).Distinct().Count() > 1;

        // Sınıf içi sıra (ClassPosition yoksa genel sıraya göre).
        var classPos = new Dictionary<int, int>();
        foreach (var g in list.GroupBy(c => c.ClassId))
        {
            var ordered = g.OrderBy(c => c.Position > 0 ? 0 : 1).ThenBy(c => c.Position).ThenByDescending(c => c.Progress).ToList();
            var i = 0;
            foreach (var c in ordered) classPos[c.CarIdx] = c.ClassPosition > 0 ? c.ClassPosition : ++i;
        }

        double BestOf(CarState c) =>
            c.BestLapTime > 0 ? c.BestLapTime
            : stats != null && stats.TryGetValue(c.CarIdx, out var s) && s.BestLap > 0 ? s.BestLap
            : results.TryGetValue(c.CarIdx, out var r) && r.FastestTime > 0 ? r.FastestTime : 0;

        var classOrder = list.GroupBy(c => c.ClassId)
            .OrderBy(g => g.Min(c => c.Position > 0 ? c.Position : int.MaxValue)).Select(g => g.Key).ToList();
        var sorted = (multi
            ? list.OrderBy(c => classOrder.IndexOf(c.ClassId)).ThenBy(c => classPos[c.CarIdx])
            : list.OrderBy(c => c.Position > 0 ? 0 : 1).ThenBy(c => c.Position).ThenByDescending(c => c.Progress)).ToList();

        var leaders = new Dictionary<int, CarState>();
        var classBest = new Dictionary<int, double>();
        foreach (var c in sorted)
        {
            if (!leaders.ContainsKey(c.ClassId)) leaders[c.ClassId] = c;
            var b = BestOf(c);
            if (b > 0 && (!classBest.TryGetValue(c.ClassId, out var cb) || b < cb)) classBest[c.ClassId] = b;
        }

        var rows = new List<FullRow>(sorted.Count);
        CarState? prev = null;
        foreach (var c in sorted)
        {
            var classStart = prev == null || (multi && prev.ClassId != c.ClassId);
            var ahead = classStart ? c : prev!;
            var leader = leaders[c.ClassId];
            var best = BestOf(c);
            var aheadBest = BestOf(ahead);
            var leaderBest = BestOf(leader);

            var bestKind = 0;
            if (best > 0 && classBest.TryGetValue(c.ClassId, out var cbest) && Math.Abs(best - cbest) < 1e-6) bestKind = 2;
            else if (c.IsPlayer && best > 0) bestKind = 1;

            stats ??= new Dictionary<int, CarStats>();
            stats.TryGetValue(c.CarIdx, out var st);
            var start = st is { StartPosition: > 0 } ? st.StartPosition
                : session != null && session.GridPositions.TryGetValue(c.CarIdx, out var gp) ? gp : 0;
            var delta = start > 0 && c.Position > 0 ? start - c.Position : 0;
            results.TryGetValue(c.CarIdx, out var res);
            var last = c.LastLapTime > 0 ? c.LastLapTime : st?.LastLap > 0 ? st.LastLap : 0;

            rows.Add(new FullRow(
                c.CarIdx, c.Position, classPos[c.CarIdx], c.Number, c.Name, c.ClassName, c.ClassColor,
                c.IRating, c.License, c.LicenseColor,
                classStart ? "" : GapText(ahead, c, isRace, best, aheadBest),
                classStart ? "" : GapText(leader, c, isRace, best, leaderBest),
                last > 0 ? Standings.FormatLap(last) : "—",
                best > 0 ? Standings.FormatLap(best) : "—",
                bestKind,
                c.LapCompleted > 0 ? c.LapCompleted : Math.Max(0, c.Lap - 1),
                st?.PitStops ?? 0, delta, StatusText(c, res), c.OnPitRoad, c.IsPlayer, classStart && multi));
            prev = c;
        }
        return rows;
    }
}
