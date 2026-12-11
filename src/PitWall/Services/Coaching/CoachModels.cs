namespace PitWall.Services.Coaching;

/// <summary>Gelişim alanı kategorisi. SÖZLEŞME: yalnızca eklenebilir.</summary>
public enum ImprovementCategory { Braking, CornerSpeed, Throttle, Coasting, Consistency, Shifting, Steering, Safety, Racecraft, Strategy, Tires }

/// <summary>Sürücünün geliştirebileceği bir yön. Başlık 2-5 kelime, kanıt ve alıştırma kısa.</summary>
public sealed record ImprovementArea(
    ImprovementCategory Category,
    string Title,
    string Evidence,
    string Drill,
    double EstimatedGainS,
    int Severity)
{
    /// <summary>"V3" gibi; viraja bağlı değilse null.</summary>
    public string? CornerLabel { get; init; }
    /// <summary>Virajın apex tur yüzdesi (canlı koç için).</summary>
    public double? CornerPct { get; init; }
}

/// <summary>0..100 beceri puanı.</summary>
public sealed record SkillScore(string Name, int Score);

/// <summary>Bir virajdaki fırsat: ortalama kayıp (en iyi segmente göre) ve ana sebep.</summary>
public sealed record CornerOpportunity(string Label, double ApexPct, double AvgLossS, double StdDevS, string MainIssue)
{
    /// <summary>+ = en iyiye göre daha erken fren (m).</summary>
    public double BrakeDeltaM { get; init; }
    /// <summary>+ = en iyiye göre daha düşük minimum hız (km/s).</summary>
    public double MinSpeedDeltaKph { get; init; }
    /// <summary>+ = en iyiye göre daha geç gaz (m).</summary>
    public double ThrottleDeltaM { get; init; }
}

/// <summary>Bir oturumun koç raporu. SÖZLEŞME: yalnızca eklenebilir.</summary>
public sealed record CoachReport
{
    public int SessionId { get; init; }
    public string TrackName { get; init; } = "";
    public string CarName { get; init; } = "";
    public string SessionType { get; init; } = "";
    public DateTime StartedAtUtc { get; init; }
    public int LapCount { get; init; }
    public int ValidLapCount { get; init; }
    public double BestLap { get; init; }
    public double OptimalLap { get; init; }
    public double AverageLap { get; init; }
    public double StdDev { get; init; }
    public int StartPosition { get; init; }
    public int FinishPosition { get; init; }
    public int Incidents { get; init; }
    public int OffTracks { get; init; }
    public IReadOnlyList<SkillScore> Scores { get; init; } = [];
    public IReadOnlyList<ImprovementArea> Areas { get; init; } = [];
    public IReadOnlyList<CornerOpportunity> Corners { get; init; } = [];
    /// <summary>Tüm tur süreleri (geçersizler dahil), tur sırasıyla.</summary>
    public IReadOnlyList<double> LapTimes { get; init; } = [];
    /// <summary>Tek satırlık özet.</summary>
    public string Summary { get; init; } = "";
    public bool IsEmpty => LapCount == 0;
    // Ek alanlar (yalnızca eklenir)
    public double TrackLengthM { get; init; }
    /// <summary>Pist uzunluğu tahmin edildiyse metre değerleri yaklaşıktır.</summary>
    public bool DistancesApproximate { get; init; }
    public int PitStops { get; init; }
    /// <summary>Yarışta 1. tur sonunda kazanılan (+) / kaybedilen (-) sıra.</summary>
    public int Lap1PositionChange { get; init; }
    /// <summary>Tur başına süre eğimi (s/tur), yetersiz veride 0.</summary>
    public double DegradationSlopeS { get; init; }
    /// <summary>Tutarlılık yüzdesi (100 - std sapma/ortalama*100).</summary>
    public double ConsistencyPct { get; init; }
}
