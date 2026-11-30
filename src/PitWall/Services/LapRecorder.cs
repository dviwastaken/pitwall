using PitWall.Models;

namespace PitWall.Services;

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

    private int? _currentLapNumber;
    private double _lastRecordedLapDistPct = -1;
    private bool _lapDirty;
    private readonly List<LapSamplePoint> _buffer = [];

    public event Action<LapListItem>? LapSaved;

    public LapRecorder(LapDatabaseService database)
    {
        _database = database;
    }

    public void OnSessionInfo(SessionSummary session)
    {
        if (session.TrackName == _sessionTrackName && session.CarName == _sessionCarName) return;

        _sessionTrackName = session.TrackName;
        _sessionCarName = session.CarName;
        _sessionId = _database.CreateSession(session.TrackName, session.CarName);

        // Track/car changed mid-run (or first session) — any in-progress lap belongs to
        // the old context and can no longer be attributed correctly.
        _currentLapNumber = null;
        _buffer.Clear();
        _lastRecordedLapDistPct = -1;
        _lapDirty = false;
    }

    public void OnSnapshot(TelemetrySnapshot snapshot)
    {
        if (_sessionId == null) return;
        if (!snapshot.IsOnTrack || snapshot.OnPitRoad)
        {
            // Pite giriş / çekilme: bu tur tam ve temiz değil.
            _lapDirty = true;
            return;
        }

        if (_currentLapNumber == null)
        {
            _currentLapNumber = snapshot.Lap;
            _buffer.Clear();
            _lastRecordedLapDistPct = -1;
            _lapDirty = false;
        }
        else if (snapshot.Lap != _currentLapNumber)
        {
            FlushCompletedLap(snapshot.LapLastTime);
            _currentLapNumber = snapshot.Lap;
        }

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

    private void FlushCompletedLap(double lapTimeSeconds)
    {
        if (_sessionId == null || _currentLapNumber == null) return;
        var complete = _buffer.Count >= 10 && !_lapDirty
            && _buffer[0].LapDistPct <= MaxLapStartPct
            && _buffer[^1].LapDistPct >= MinLapEndPct;

        if (!complete || lapTimeSeconds <= 0)
        {
            _buffer.Clear();
            _lastRecordedLapDistPct = -1;
            _lapDirty = false;
            return;
        }

        // Tur uçlarını sabitle: delta hesabı 0 ve tur süresiyle bitsin.
        var first = _buffer[0];
        var last = _buffer[^1];
        var samples = new List<LapSamplePoint>(_buffer.Count + 2);
        if (first.LapDistPct > 0) samples.Add(first with { LapDistPct = 0, ElapsedSeconds = 0 });
        samples.AddRange(_buffer);
        if (last.LapDistPct < 1) samples.Add(last with { LapDistPct = 1, ElapsedSeconds = lapTimeSeconds });

        try
        {
            var lapId = _database.SaveLap(_sessionId.Value, _currentLapNumber.Value, lapTimeSeconds, samples);
            LapSaved?.Invoke(new LapListItem(
                lapId, _sessionTrackName!, _sessionCarName!, _currentLapNumber.Value, lapTimeSeconds, DateTime.UtcNow));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // Kayıt başarısız: tur atlanır, kaydedici bir sonraki tura temiz devam eder.
        }

        _buffer.Clear();
        _lastRecordedLapDistPct = -1;
        _lapDirty = false;
    }
}
