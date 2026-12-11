using PitWall.Models;

namespace PitWall.Services;

/// <summary>
/// Tur biterken iRacing LapLastLapTime'ı 1-2 sn gecikmeyle güncelleyebilir. Bu sınıf geçişte turun süresini
/// "bekleyen" olarak tutar: LapLastTime değişince (ya da 3 sn SessionTime geçince, o zaman kendi ölçümümüzle) kesinleşir.
/// Hem LapRecorder hem SessionTracker aynı kuralı kullanır.
/// </summary>
internal sealed class PendingLapTime
{
    private const double TimeoutSeconds = 3.0;

    private readonly double _crossSessionTime;
    private readonly double _prevLastTime;
    private readonly double _ownMeasurement;

    /// <param name="prevLastTime">Geçişten önceki karedeki LapLastTime.</param>
    /// <param name="prevCurrentTime">Geçişten önceki karedeki LapCurrentTime.</param>
    /// <param name="prevPct">Geçişten önceki karedeki LapDistPct.</param>
    public PendingLapTime(double crossSessionTime, double prevLastTime, double prevCurrentTime, double prevPct)
    {
        _crossSessionTime = crossSessionTime;
        _prevLastTime = prevLastTime;
        // Kendi ölçümümüz: son LapCurrentTime, tur yüzdesi 1.0'a ekstrapole edilir.
        _ownMeasurement = prevPct > 0.5 && prevCurrentTime > 0
            ? prevCurrentTime + (1 - prevPct) * prevCurrentTime / prevPct
            : 0;
    }

    /// <summary>Süre kesinleştiyse true; <paramref name="time"/> 0 ise tur süresi bilinemedi.</summary>
    public bool TryResolve(TelemetrySnapshot s, out double time)
    {
        if (s.LapLastTime > 0 && Math.Abs(s.LapLastTime - _prevLastTime) > 1e-6)
        {
            time = s.LapLastTime;
            return true;
        }
        if (s.SessionTime - _crossSessionTime >= TimeoutSeconds)
        {
            time = _ownMeasurement;
            return true;
        }
        time = 0;
        return false;
    }

    /// <summary>Beklemeden kesinleştir (yeni geçiş geldi).</summary>
    public double Fallback => _ownMeasurement;
}

/// <summary>
/// Bridges live telemetry snapshots into completed-lap records, throttling how densely
/// samples are stored so a lap stays a few hundred rows instead of ~1200 (60Hz * ~20s).
/// </summary>
public sealed class LapRecorder
{
    private const double MinLapDistPctStep = 0.0005;
    private const double MaxLapStartPct = 0.03;
    private const double MinLapEndPct = 0.97;
    private const double MaxSampleGapPct = 0.1;

    private readonly LapDatabaseService _database;

    private int? _sessionId;
    private string? _sessionTrackName;
    private string? _sessionCarName;
    private int _sessionSubId;
    private int _sessionNum;
    private bool _hasKey;

    private int? _currentLapNumber;
    private double _lastRecordedLapDistPct = -1;
    private bool _lapDirty;
    private List<LapSamplePoint> _buffer = [];

    // Önceki on-track karenin değerleri (geçiş anında kendi ölçümümüz için).
    private double _prevLastTime;
    private double _prevCurrentTime;
    private double _prevPct;

    private sealed record Pending(int LapNumber, List<LapSamplePoint> Buffer, bool Dirty, PendingLapTime Time);
    private Pending? _pending;

    public event Action<LapListItem>? LapSaved;

    public LapRecorder(LapDatabaseService database)
    {
        _database = database;
    }

    /// <summary>Kayıtlı oturumun veritabanı kimliği (yoksa null).</summary>
    public int? SessionId => _sessionId;

    /// <summary>Tek başına kullanım: (pist, araç, alt oturum, oturum no) değişince yeni DB oturumu açar.</summary>
    public void OnSessionInfo(SessionSummary session)
    {
        if (_hasKey && session.TrackName == _sessionTrackName && session.CarName == _sessionCarName
            && session.SubSessionId == _sessionSubId && session.SessionNum == _sessionNum) return;

        var id = _database.CreateSession(session.TrackName, session.CarName, new SessionMeta
        {
            SessionType = session.SessionType,
            SubSessionId = session.SubSessionId,
            SessionNum = session.SessionNum,
            TrackLengthM = session.TrackLengthM,
        });
        UseSession(id, session);
    }

    /// <summary>SessionTracker'ın oluşturduğu DB oturumunu kullan ve kaydediciyi sıfırla.</summary>
    public void UseSession(int sessionId, SessionSummary session)
    {
        _sessionId = sessionId;
        _sessionTrackName = session.TrackName;
        _sessionCarName = session.CarName;
        _sessionSubId = session.SubSessionId;
        _sessionNum = session.SessionNum;
        _hasKey = true;

        // Bağlam değişti: sürmekte olan/bekleyen tur artık doğru atfedilemez.
        _currentLapNumber = null;
        _pending = null;
        _buffer = [];
        _lastRecordedLapDistPct = -1;
        _lapDirty = false;
        _prevLastTime = _prevCurrentTime = _prevPct = 0;
    }

    public void OnSnapshot(TelemetrySnapshot snapshot)
    {
        if (_sessionId == null || snapshot.IsReplayPlaying) return;

        if (_pending != null && _pending.Time.TryResolve(snapshot, out var resolved))
            FinalizeLap(_pending, resolved);

        if (!snapshot.IsOnTrack || snapshot.OnPitRoad)
        {
            // Pite giriş / çekilme: bu tur tam ve temiz değil.
            _lapDirty = true;
            return;
        }

        if (_currentLapNumber == null)
        {
            _currentLapNumber = snapshot.Lap;
            _buffer = [];
            _lastRecordedLapDistPct = -1;
            _lapDirty = false;
        }
        else if (snapshot.Lap != _currentLapNumber)
        {
            // Yeni geçiş geldiğinde hâlâ bekleyen tur varsa kendi ölçümümüzle kapat.
            if (_pending != null) FinalizeLap(_pending, _pending.Time.Fallback);

            if (snapshot.Lap > _currentLapNumber)
            {
                _pending = new Pending(_currentLapNumber.Value, _buffer, _lapDirty,
                    new PendingLapTime(snapshot.SessionTime, _prevLastTime, _prevCurrentTime, _prevPct));
            }
            _currentLapNumber = snapshot.Lap;
            _buffer = [];
            _lastRecordedLapDistPct = -1;
            _lapDirty = false;

            // iRacing değeri geçiş karesinde zaten güncellemiş olabilir.
            if (_pending != null && _pending.Time.TryResolve(snapshot, out resolved))
                FinalizeLap(_pending, resolved);
        }

        _prevLastTime = snapshot.LapLastTime;
        _prevCurrentTime = snapshot.LapCurrentTime;
        _prevPct = snapshot.LapDistPct;

        if (_buffer.Count > 0 &&
            Math.Abs(snapshot.LapDistPct - _buffer[^1].LapDistPct) > MaxSampleGapPct)
        {
            _lapDirty = true;
        }

        if (_lastRecordedLapDistPct >= 0 &&
            Math.Abs(snapshot.LapDistPct - _lastRecordedLapDistPct) < MinLapDistPctStep)
        {
            return;
        }

        _lastRecordedLapDistPct = snapshot.LapDistPct;
        _buffer.Add(new LapSamplePoint(
            snapshot.LapDistPct,
            snapshot.SpeedKph,
            snapshot.Throttle,
            snapshot.Brake,
            snapshot.Rpm,
            snapshot.Gear,
            snapshot.SteeringAngleDeg,
            snapshot.LapCurrentTime,
            snapshot.Lat,
            snapshot.Lon));
    }

    private void FinalizeLap(Pending pending, double lapTimeSeconds)
    {
        _pending = null;
        var buffer = pending.Buffer;
        var complete = buffer.Count >= 10 && !pending.Dirty
            && buffer[0].LapDistPct <= MaxLapStartPct
            && buffer[^1].LapDistPct >= MinLapEndPct;

        if (_sessionId == null || !complete || lapTimeSeconds <= 0) return;

        // Tur uçlarını sabitle: delta hesabı 0 ve tur süresiyle bitsin.
        var first = buffer[0];
        var last = buffer[^1];
        var samples = new List<LapSamplePoint>(buffer.Count + 2);
        if (first.LapDistPct > 0) samples.Add(first with { LapDistPct = 0, ElapsedSeconds = 0 });
        samples.AddRange(buffer);
        if (last.LapDistPct < 1) samples.Add(last with { LapDistPct = 1, ElapsedSeconds = lapTimeSeconds });

        try
        {
            var lapId = _database.SaveLap(_sessionId.Value, pending.LapNumber, lapTimeSeconds, samples);
            LapSaved?.Invoke(new LapListItem(
                lapId, _sessionTrackName!, _sessionCarName!, pending.LapNumber, lapTimeSeconds, DateTime.UtcNow));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // Kayıt başarısız: tur atlanır, kaydedici bir sonraki tura temiz devam eder.
        }
    }
}
