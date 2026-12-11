namespace PitWall.Models;

/// <summary>
/// Oturumdaki bir turun özeti (geçerli ya da değil). SessionTracker üretir, SessionLaps tablosunda saklanır.
/// Örnekler (LapSamples) yalnızca temiz turlarda vardır; o zaman <see cref="LapId"/> doludur.
/// </summary>
public sealed record LapRecord(int LapNumber, double LapTime)
{
    /// <summary>Temiz tur: pist dışı, olay, pit, geri sarma yok.</summary>
    public bool IsValid { get; init; } = true;
    /// <summary>Tur içinde pit yoluna girildi (giriş/çıkış turu).</summary>
    public bool HasPit { get; init; }
    /// <summary>Tur sırasında sarı bayrak/caution vardı.</summary>
    public bool UnderYellow { get; init; }
    /// <summary>Tur içinde alınan olay puanı.</summary>
    public int Incidents { get; init; }
    public int OffTracks { get; init; }
    /// <summary>Litre; bilinmiyorsa ya da yakıt eklendiyse NaN.</summary>
    public double FuelUsedL { get; init; } = double.NaN;
    public double FuelLeftL { get; init; } = double.NaN;
    public int Position { get; init; }
    public int ClassPosition { get; init; }
    /// <summary>Sektör süreleri (s); eksik turda boş.</summary>
    public IReadOnlyList<double> Sectors { get; init; } = [];
    public double MaxSpeedKph { get; init; }
    /// <summary>Ne gaz ne fren (her ikisi &lt; %5) geçen süre.</summary>
    public double CoastSeconds { get; init; }
    /// <summary>Tam gazda (&gt; %95) geçen süre oranı, 0..1.</summary>
    public double FullThrottlePct { get; init; }
    /// <summary>Frende (&gt; %5) geçen süre oranı, 0..1.</summary>
    public double BrakingPct { get; init; }
    public double TrackTempC { get; init; }
    public double AirTempC { get; init; }
    /// <summary>Tur bittiğindeki SessionTime.</summary>
    public double SessionTime { get; init; }
    /// <summary>Örnekleri kaydedildiyse Laps.Id.</summary>
    public int? LapId { get; init; }
}

/// <summary>Şu an sürülen turun canlı durumu (sektörler). Her karede yeni nesne; UI thread'inden güvenle okunur.</summary>
public sealed record LiveLapState(int Lap, int SectorIndex, IReadOnlyList<double> CompletedSectors, double CurrentSectorElapsed, double FuelAtLapStartL)
{
    public static readonly LiveLapState Empty = new(0, 0, [], 0, double.NaN);
}

/// <summary>Bir rakibin oturum içi istatistikleri (SessionTracker tutar).</summary>
public sealed record CarStats(int CarIdx)
{
    public int PitStops { get; init; }
    public int LapsCompleted { get; init; }
    public double BestLap { get; init; }
    public double LastLap { get; init; }
    /// <summary>Son en fazla 10 tur süresi, eskiden yeniye.</summary>
    public IReadOnlyList<double> RecentLaps { get; init; } = [];
    /// <summary>Yeşil bayraktaki (ya da ilk görülen) sıra; bilinmiyorsa 0.</summary>
    public int StartPosition { get; init; }
    /// <summary>Son pit yolunda geçen süre (s).</summary>
    public double LastPitDuration { get; init; }
    public bool InPit { get; init; }
}

/// <summary>Veritabanındaki bir oturum (iRacing oturumu: antrenman, sıralama, yarış...).</summary>
public sealed record SessionListItem(int SessionId, string TrackName, string CarName, DateTime StartedAtUtc)
{
    public string SessionType { get; init; } = "";
    public int SubSessionId { get; init; }
    public int LapCount { get; init; }
    public int ValidLapCount { get; init; }
    /// <summary>En iyi geçerli tur (s), yoksa 0.</summary>
    public double BestLap { get; init; }
    public int StartPosition { get; init; }
    public int FinishPosition { get; init; }
    public int Incidents { get; init; }
    public int FieldSize { get; init; }
    public int Sof { get; init; }
    public double TrackLengthM { get; init; }
    public bool IsRace => SessionType.Contains("Race", StringComparison.OrdinalIgnoreCase);

    public string TypeText => SessionType switch
    {
        var t when t.Contains("Race", StringComparison.OrdinalIgnoreCase) => "Yarış",
        var t when t.Contains("Qual", StringComparison.OrdinalIgnoreCase) => "Sıralama",
        var t when t.Contains("Warm", StringComparison.OrdinalIgnoreCase) => "Isınma",
        var t when t.Contains("Practice", StringComparison.OrdinalIgnoreCase) => "Antrenman",
        "" => "Oturum",
        var t => t,
    };

    public string Display => $"{StartedAtUtc.ToLocalTime():dd.MM HH:mm} · {TrackName} · {TypeText}";
}

/// <summary>Oturum sonu/ara güncellemesi için meta veriler.</summary>
public sealed record SessionMeta
{
    public string SessionType { get; init; } = "";
    public int SubSessionId { get; init; }
    public int SessionNum { get; init; }
    public int StartPosition { get; init; }
    public int FinishPosition { get; init; }
    public int Incidents { get; init; }
    public int FieldSize { get; init; }
    public int Sof { get; init; }
    public double TrackLengthM { get; init; }
}

/// <summary>Koç/spotter mesajı. Ekranda şerit olarak gösterilir, istenirse seslendirilir.</summary>
public sealed record CoachCue(string Text, CueKind Kind = CueKind.Info, bool Speak = true)
{
    public DateTime At { get; init; } = DateTime.Now;
}

public enum CueKind { Info, Good, Warning, Critical, Spotter }
