using System.Collections.Concurrent;
using PitWall.Models;

namespace PitWall.Services.Coaching;

public static class SessionAnalyzer
{
    private const double DefaultTrackLengthM = 4000;
    private static readonly ConcurrentDictionary<(int SessionId, int LapCount), CoachReport> Cache = new();

    /// <summary>Veritabanındaki bir oturumu analiz eder (sonuç oturum+tur sayısına göre önbelleğe alınır).</summary>
    public static CoachReport Analyze(LapDatabaseService db, int sessionId)
    {
        var session = db.GetSession(sessionId);
        if (session == null) return new CoachReport { SessionId = sessionId };

        var laps = db.GetSessionLaps(sessionId);
        if (laps.Count == 0)
        {
            // Eski oturum: yalnızca temiz turlar kayıtlı.
            laps = db.GetLapsForSession(sessionId)
                .Select(l => new LapRecord(l.LapNumber, l.LapTimeSeconds) { LapId = l.LapId })
                .ToList();
        }

        var key = (sessionId, laps.Count);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var samples = new Dictionary<int, IReadOnlyList<LapSamplePoint>>();
        foreach (var lap in laps)
            if (lap.LapId is { } id)
            {
                var s = db.GetLapSamples(id);
                if (s.Count > 0) samples[lap.LapNumber] = s;
            }

        var input = new AnalysisInput(session, laps)
        {
            Samples = samples,
            Reference = db.GetBestLapSamples(session.TrackName, session.CarName),
        };
        var report = Analyze(input);
        Cache[key] = report;
        return report;
    }

    /// <summary>Aynı pist+araçtaki oturumların ilerleme noktaları, eskiden yeniye.</summary>
    public static List<TrendPoint> Trend(LapDatabaseService db, string track, string car)
    {
        var result = new List<TrendPoint>();
        foreach (var s in db.GetSessions()
                     .Where(x => x.TrackName == track && x.CarName == car)
                     .OrderBy(x => x.StartedAtUtc))
        {
            var laps = db.GetSessionLaps(s.SessionId);
            var clean = laps.Where(l => l.IsValid && !l.HasPit && l.LapTime > 0).Select(l => l.LapTime).ToList();
            var best = clean.Count > 0 ? clean.Min() : s.BestLap;
            if (best <= 0) continue;
            var valid = clean.Where(t => t <= best * 1.07).ToList();
            var avg = valid.Count > 0 ? valid.Average() : best;
            result.Add(new TrendPoint(s.SessionId, s.StartedAtUtc, best, avg,
                laps.Count > 0 ? laps.Sum(l => l.Incidents) : s.Incidents, laps.Count > 0 ? laps.Count : s.LapCount));
        }
        return result;
    }

    /// <summary>Saf analiz: bellekteki girdiden rapor üretir. Boş/eksik veride istisna atmaz.</summary>
    public static CoachReport Analyze(AnalysisInput input)
    {
        var session = input.Session;
        var empty = new CoachReport
        {
            SessionId = session.SessionId, TrackName = session.TrackName, CarName = session.CarName,
            SessionType = session.SessionType, StartedAtUtc = session.StartedAtUtc,
        };
        var laps = input.Laps.Where(l => l.LapTime > 0 && !double.IsNaN(l.LapTime)).OrderBy(l => l.LapNumber).ToList();
        if (laps.Count == 0) return empty;

        var c = new AnalysisContext { Input = input, Laps = laps };
        c.Valid = SelectValid(laps);
        c.BestLap = c.Valid.Count > 0 ? c.Valid.Min(l => l.LapTime) : 0;
        var times = c.Valid.Select(l => l.LapTime).ToList();
        c.AverageLap = times.Count > 0 ? times.Average() : 0;
        c.StdDev = Stats.StdDev(times);
        if (c.Valid.Count >= 6)
            c.Slope = Stats.Slope(c.Valid.Select(l => (double)l.LapNumber).ToList(), times);

        DetermineTrackLength(c);
        PrepareTraces(c);
        BuildCorners(c);
        ComputeLapMetrics(c);
        c.CornerStats = c.CornerRows.Select((rows, i) => CornerStat.Compute(c.Corners[i], rows)).OfType<CornerStat>().ToList();
        ComputeOptimal(c);
        ComputeRaceFacts(c);

        var areas = ImprovementEngine.Build(c);
        var corners = ImprovementEngine.CornerOpportunities(c);
        var refBest = input.Reference is { Count: > 1 } r && LapMath.HasTiming(r) ? r[^1].ElapsedSeconds : (double?)null;
        var scores = SkillScoring.Compute(c, refBest);

        return empty with
        {
            LapCount = laps.Count,
            ValidLapCount = c.Valid.Count,
            BestLap = c.BestLap,
            OptimalLap = c.Optimal > 0 ? c.Optimal : c.BestLap,
            AverageLap = c.AverageLap,
            StdDev = c.StdDev,
            StartPosition = session.StartPosition,
            FinishPosition = session.FinishPosition,
            Incidents = laps.Sum(l => l.Incidents),
            OffTracks = laps.Sum(l => l.OffTracks),
            Scores = scores,
            Areas = areas,
            Corners = corners,
            LapTimes = laps.Select(l => l.LapTime).ToList(),
            Summary = BuildSummary(c, areas),
            TrackLengthM = c.TrackLengthM,
            DistancesApproximate = c.Approx,
            PitStops = c.PitStops,
            Lap1PositionChange = c.Lap1PositionChange,
            DegradationSlopeS = c.Slope,
            ConsistencyPct = c.AverageLap > 0 && c.Valid.Count >= 2 ? Math.Max(0, 100 - c.StdDev / c.AverageLap * 100) : 0,
        };
    }

    /// <summary>Geçerli tur: temiz, pitsiz ve en iyinin %7'si içinde.</summary>
    private static List<LapRecord> SelectValid(List<LapRecord> laps)
    {
        var clean = laps.Where(l => l.IsValid && !l.HasPit).ToList();
        if (clean.Count == 0) return [];
        var best = clean.Min(l => l.LapTime);
        return clean.Where(l => l.LapTime <= best * 1.07).ToList();
    }

    private static void DetermineTrackLength(AnalysisContext c)
    {
        if (c.Session.TrackLengthM > 0) { c.TrackLengthM = c.Session.TrackLengthM; return; }
        var pts = c.Input.Reference ?? c.Input.Samples.Values.FirstOrDefault();
        if (pts is { Count: > 10 } && pts.Any(p => p.HasPosition))
        {
            var geo = pts.Where(p => p.HasPosition).OrderBy(p => p.LapDistPct).ToList();
            double sum = 0;
            for (var i = 1; i < geo.Count; i++) sum += Haversine(geo[i - 1], geo[i]);
            sum += Haversine(geo[^1], geo[0]);
            if (sum > 500) { c.TrackLengthM = sum; return; }
        }
        c.TrackLengthM = DefaultTrackLengthM;
        c.Approx = true;
    }

    private static double Haversine(LapSamplePoint a, LapSamplePoint b)
    {
        const double R = 6371000;
        var la1 = a.Lat * Math.PI / 180; var la2 = b.Lat * Math.PI / 180;
        var dLat = la2 - la1; var dLon = (b.Lon - a.Lon) * Math.PI / 180;
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(la1) * Math.Cos(la2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    private static void PrepareTraces(AnalysisContext c)
    {
        foreach (var lap in c.Laps)
        {
            if (!c.Input.Samples.TryGetValue(lap.LapNumber, out var raw)) continue;
            var t = LapMetrics.Prepare(raw, lap.LapTime, c.TrackLengthM);
            if (t.Count > 0) c.Traces[lap.LapNumber] = t;
        }

        if (c.Input.Reference is { Count: > 0 } reference)
        {
            var t = LapMetrics.Prepare(reference, 0, c.TrackLengthM);
            if (t.Count > 0) c.Ref = t;
        }
        if (c.Ref == null)
        {
            var bestSampled = c.Valid.Where(l => c.Traces.ContainsKey(l.LapNumber)).MinBy(l => l.LapTime);
            if (bestSampled != null) c.Ref = c.Traces[bestSampled.LapNumber];
        }

        var rpms = new List<double>();
        foreach (var t in c.Traces.Values)
            foreach (var p in t) if (p.Gear > 0 && p.Rpm > 0) rpms.Add(p.Rpm);
        c.MaxRpm = rpms.Count > 0 ? rpms.Max() : 0;
        c.P95Rpm = Stats.Percentile(rpms, 0.95);
    }

    private static void BuildCorners(AnalysisContext c)
    {
        if (c.Ref == null) return;
        c.Corners = CornerAnalysis.Detect(c.Ref).OrderBy(x => x.ApexPct).ToList();
        var n = c.Corners.Count;
        for (var i = 0; i < n; i++)
        {
            var apex = c.Corners[i].ApexPct;
            var prev = c.Corners[(i + n - 1) % n].ApexPct;
            var next = c.Corners[(i + 1) % n].ApexPct;
            var gapPrev = n == 1 ? 1 : (apex - prev + 1) % 1;
            var gapNext = n == 1 ? 1 : (next - apex + 1) % 1;
            var a = ((apex - gapPrev / 2) % 1 + 1) % 1;
            var b = (apex + gapNext / 2) % 1;
            if (n == 1) b = a;
            c.Segments.Add((a, b));
            c.CornerRows.Add([]);
        }

        foreach (var lap in c.Valid)
        {
            if (!c.Traces.TryGetValue(lap.LapNumber, out var trace)) continue;
            for (var i = 0; i < n; i++)
            {
                var m = CornerMetrics.Compute(trace, c.Corners[i], c.Segments[i].A, c.Segments[i].B, c.TrackLengthM);
                if (m != null) c.CornerRows[i].Add((lap, m));
            }
        }
    }

    private static void ComputeLapMetrics(AnalysisContext c)
    {
        foreach (var lap in c.Laps)
        {
            c.Traces.TryGetValue(lap.LapNumber, out var t);
            c.LapMetrics[lap.LapNumber] = LapMetrics.From(lap, t, c.TrackLengthM, c.MaxRpm);
        }
    }

    /// <summary>Optimal = en iyi tur + Σ min(0, en iyi segment − en iyi turun segmenti).</summary>
    private static void ComputeOptimal(AnalysisContext c)
    {
        if (c.BestLap <= 0) return;
        var bestSampled = c.Valid.Where(l => c.Traces.ContainsKey(l.LapNumber)).MinBy(l => l.LapTime);
        var gain = 0.0;
        if (bestSampled != null)
        {
            foreach (var rows in c.CornerRows)
            {
                var own = rows.FirstOrDefault(r => r.Lap.LapNumber == bestSampled.LapNumber);
                if (own.M == null || rows.Count < 2) continue;
                gain += Math.Min(0, rows.Min(r => r.M.SegmentS) - own.M.SegmentS);
            }
        }
        var baseTime = bestSampled?.LapTime ?? c.BestLap;
        c.Optimal = Math.Max(0, baseTime + gain);
        if (c.Optimal > c.BestLap) c.Optimal = c.BestLap;
    }

    private static void ComputeRaceFacts(AnalysisContext c)
    {
        var stops = 0; var inPit = false;
        foreach (var l in c.Laps)
        {
            if (l.HasPit && !inPit) stops++;
            inPit = l.HasPit;
        }
        c.PitStops = stops;

        if (c.IsRace && c.Session.StartPosition > 0)
        {
            var first = c.Laps.FirstOrDefault(l => l.Position > 0);
            if (first != null) c.Lap1PositionChange = c.Session.StartPosition - first.Position;
        }
    }

    private static string BuildSummary(AnalysisContext c, IReadOnlyList<ImprovementArea> areas)
    {
        if (c.BestLap <= 0) return $"{c.Laps.Count} tur · geçerli tur yok";
        var parts = new List<string> { $"En iyi {Tr.LapTime(c.BestLap)}" };
        if (c.Optimal > 0 && c.Optimal < c.BestLap - 0.0005)
            parts.Add($"Optimal {Tr.LapTime(c.Optimal)} ({Tr.Signed(c.Optimal - c.BestLap)})");
        var top = areas.FirstOrDefault(a => a.CornerLabel != null) ?? areas.FirstOrDefault();
        if (top != null) parts.Add($"En büyük fırsat {top.CornerLabel ?? top.Title}");
        return string.Join(" · ", parts);
    }
}
