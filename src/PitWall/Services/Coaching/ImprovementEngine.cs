namespace PitWall.Services.Coaching;

/// <summary>Analiz bağlamından sıralı gelişim alanları ve viraj fırsatları üretir.</summary>
internal static class ImprovementEngine
{
    private const int MaxAreas = 10;

    public static List<CornerOpportunity> CornerOpportunities(AnalysisContext c) =>
        c.CornerStats.Select(s => new CornerOpportunity(s.Corner.Label, s.Corner.ApexPct, s.AvgLossS, s.StdDevS, MainIssue(s).Text)
        {
            BrakeDeltaM = s.BrakeDeltaM,
            MinSpeedDeltaKph = s.MinSpeedDeltaKph,
            ThrottleDeltaM = s.ThrottleDeltaM,
        }).ToList();

    public static List<ImprovementArea> Build(AnalysisContext c)
    {
        var areas = new List<ImprovementArea>();
        foreach (var s in c.CornerStats) AddCorner(areas, s);
        AddLapLevel(areas, c);
        if (c.IsRace) AddRace(areas, c);
        return areas
            .OrderByDescending(a => a.EstimatedGainS)
            .ThenByDescending(a => a.Severity)
            .Take(MaxAreas)
            .ToList();
    }

    private sealed record Issue(ImprovementCategory Category, string Text, string Title, string Evidence, string Drill);

    private static Issue MainIssue(CornerStat s)
    {
        var l = s.Corner.Label;
        if (s.AvgLossS < 0.05) return new Issue(ImprovementCategory.Consistency, "—", "", "", "");
        if (s.BrakeDeltaM >= 8)
            return new Issue(ImprovementCategory.Braking, "Fren noktası", $"{l} fren noktası",
                $"Ort. {Tr.Num(s.BrakeDeltaM)} m erken", "5 m'lik adımlarla geç frenle");
        if (s.MinSpeedDeltaKph >= 3)
            return new Issue(ImprovementCategory.CornerSpeed, "Viraj hızı", $"{l} viraj hızı",
                $"Min. hız −{Tr.Num(s.MinSpeedDeltaKph)} km/s", "Freni apex'e doğru bırak");
        if (s.ThrottleDeltaM >= 10)
            return new Issue(ImprovementCategory.Throttle, "Çıkış gazı", $"{l} çıkış gazı",
                $"Gaz {Tr.Num(s.ThrottleDeltaM)} m geç", "Apex'ten sonra erken, kademeli gaz");
        if (s.MeanCoastS >= 0.25)
            return new Issue(ImprovementCategory.Coasting, "Boşta kalma", $"{l} boşta kalma",
                $"Ort. {Tr.Num(s.MeanCoastS, "0.00")} s boşta", "Fren-gaz arası boşluk bırakma");
        if (s.MeanPeakBrake < 0.70 && s.BestPeakBrake >= 0.85)
            return new Issue(ImprovementCategory.Braking, "Fren basıncı", $"{l} fren basıncı",
                $"Tepe %{Tr.Num(s.MeanPeakBrake * 100)} · en iyi %{Tr.Num(s.BestPeakBrake * 100)}", "İlk vuruşta sert bas");
        if (s.StdDevS >= 0.15)
            return new Issue(ImprovementCategory.Consistency, "Tutarlılık", $"{l} tutarlılık",
                $"σ {Tr.Num(s.StdDevS, "0.00")} s", "Aynı nokta, aynı çizgi");
        return new Issue(ImprovementCategory.CornerSpeed, "Viraj süresi", $"{l} viraj süresi",
            $"Ort. {Tr.Signed(s.AvgLossS)}", "En iyi turla karşılaştır");
    }

    private static void AddCorner(List<ImprovementArea> areas, CornerStat s)
    {
        if (s.AvgLossS < 0.05) return;
        var main = MainIssue(s);
        var extras = new List<string>();
        if (main.Text != "Fren noktası" && s.BrakeDeltaM >= 8)
            extras.Add($"Fren {Tr.Num(s.BrakeDeltaM)} m erken");
        if (main.Text != "Viraj hızı" && s.MinSpeedDeltaKph >= 3) extras.Add($"Hız −{Tr.Num(s.MinSpeedDeltaKph)}");
        if (main.Text != "Çıkış gazı" && s.ThrottleDeltaM >= 10) extras.Add($"Gaz {Tr.Num(s.ThrottleDeltaM)} m geç");
        if (main.Text != "Boşta kalma" && s.MeanCoastS >= 0.25) extras.Add("Boşta kalma");
        if (main.Text != "Tutarlılık" && s.StdDevS >= 0.15) extras.Add($"σ {Tr.Num(s.StdDevS, "0.00")} s");
        var evidence = extras.Count > 0 ? main.Evidence + " · " + extras[0] : main.Evidence;
        var sev = s.AvgLossS >= 0.20 ? 3 : s.AvgLossS >= 0.10 ? 2 : 1;
        areas.Add(new ImprovementArea(main.Category, main.Title, evidence, main.Drill, s.AvgLossS, sev)
        {
            CornerLabel = s.Corner.Label,
            CornerPct = s.Corner.ApexPct,
        });
    }

    private static void AddLapLevel(List<ImprovementArea> areas, AnalysisContext c)
    {
        var n = c.Valid.Count;

        // Genel tutarlılık
        if (n >= 3 && c.AverageLap > 0 && c.StdDev > 0.006 * c.AverageLap)
        {
            var pct = c.StdDev / c.AverageLap * 100;
            var sev = pct >= 1.2 ? 3 : pct >= 0.9 ? 2 : 1;
            areas.Add(new ImprovementArea(ImprovementCategory.Consistency, "Tur tutarlılığı",
                $"σ {Tr.Num(c.StdDev, "0.00")} s · %{Tr.Num(pct, "0.0")}", "Her turda aynı fren noktaları",
                Math.Max(0, (c.AverageLap - c.BestLap) / 2), sev));
        }

        // Güvenlik
        var inc = c.Laps.Sum(l => l.Incidents);
        var off = c.Laps.Sum(l => l.OffTracks);
        if (inc + off > 0 && c.Laps.Count > 0)
        {
            var rate = (inc + 2.0 * off) / c.Laps.Count;
            var sev = rate >= 1 ? 3 : rate >= 0.3 ? 2 : 1;
            areas.Add(new ImprovementArea(ImprovementCategory.Safety, "Temiz sürüş",
                $"{inc} olay · {off} pist dışı", "Limitin %97'sinde kal", 0, sev));
        }

        var withSamples = c.Valid.Where(l => c.LapMetrics.TryGetValue(l.LapNumber, out var m) && m.HasSamples)
            .Select(l => c.LapMetrics[l.LapNumber]).ToList();
        var allMetrics = c.Valid.Where(l => c.LapMetrics.ContainsKey(l.LapNumber)).Select(l => c.LapMetrics[l.LapNumber]).ToList();

        // Boşta kalma toplamı
        if (allMetrics.Count > 0)
        {
            var coast = allMetrics.Average(m => m.CoastS);
            if (coast > 1.5)
                areas.Add(new ImprovementArea(ImprovementCategory.Coasting, "Boşta kalma",
                    $"Ort. {Tr.Num(coast, "0.0")} s/tur boşta", "Gaz ya da fren, boşluk yok",
                    (coast - 1.0) * 0.25, coast > 3 ? 3 : 2));
        }

        // Vites
        if (withSamples.Count > 0 && c.P95Rpm > 0)
        {
            var ups = withSamples.SelectMany(m => m.UpshiftRpms).ToList();
            if (ups.Count >= 5)
            {
                var median = Stats.Percentile(ups.ToList(), 0.5);
                if (median < 0.88 * c.P95Rpm)
                    areas.Add(new ImprovementArea(ImprovementCategory.Shifting, "Erken vites",
                        $"Medyan {Tr.Num(median)} d/dk", "Kırmızıya yakın yükselt", 0.05, 1));
            }
            var touches = withSamples.Average(m => m.LimiterTouches);
            if (touches >= 1.5)
                areas.Add(new ImprovementArea(ImprovementCategory.Shifting, "Rev limiter",
                    $"Ort. {Tr.Num(touches, "0.0")} dokunuş/tur", "Limitten önce vites at",
                    Math.Min(0.15, 0.03 * touches), touches >= 3 ? 2 : 1));
        }

        // Direksiyon
        if (withSamples.Count >= 3)
        {
            var bestLap = c.Valid.MinBy(l => l.LapTime)!;
            if (c.LapMetrics.TryGetValue(bestLap.LapNumber, out var bm) && bm.HasSamples)
            {
                var avg = withSamples.Average(m => m.SteerReversalsPerKm);
                var diff = avg - bm.SteerReversalsPerKm;
                if (avg >= bm.SteerReversalsPerKm * 1.3 && diff >= 1.5)
                    areas.Add(new ImprovementArea(ImprovementCategory.Steering, "Direksiyon düzeltmeleri",
                        $"{Tr.Num(avg, "0.0")}/km · en iyi {Tr.Num(bm.SteerReversalsPerKm, "0.0")}",
                        "Tek akıcı hareketle dön", Math.Min(0.15, 0.02 * diff), diff >= 4 ? 2 : 1));
            }
        }
    }

    private static void AddRace(List<ImprovementArea> areas, AnalysisContext c)
    {
        var s = c.Session;
        if (c.Lap1PositionChange < 0)
        {
            var lost = -c.Lap1PositionChange;
            areas.Add(new ImprovementArea(ImprovementCategory.Racecraft, "Kalkış",
                $"P{s.StartPosition} → P{s.StartPosition + lost} (−{lost})", "Kalkışta dış çizgiden kaçın", 0, Math.Min(3, lost + 1)));
        }

        if (c.Valid.Count >= 8 && c.Slope > 0.05)
        {
            var gain = Math.Min(1.0, c.Slope * c.Valid.Count / 2);
            areas.Add(new ImprovementArea(ImprovementCategory.Tires, "Lastik yönetimi",
                $"+{Tr.Num(c.Slope, "0.00")} s/tur", "Giriş hızını koru, kaymayı azalt",
                gain, c.Slope > 0.12 ? 3 : 2));
        }

        if (s.StartPosition > 0 && s.FinishPosition > 0 && s.FinishPosition - s.StartPosition >= 3)
        {
            var lost = s.FinishPosition - s.StartPosition;
            areas.Add(new ImprovementArea(ImprovementCategory.Racecraft, "Sıra kaybı",
                $"P{s.StartPosition} → P{s.FinishPosition}", "Temiz geçiş, risksiz savunma", 0, lost >= 6 ? 3 : 2));
        }
    }
}
