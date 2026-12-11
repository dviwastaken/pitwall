using Microsoft.Data.Sqlite;
using PitWall.Models;

namespace PitWall.Services;

/// <summary>
/// Oturumu takip eder: her turu (geçerli ya da değil) LapRecord olarak çıkarır, sektörleri, yakıtı, olayları, rakiplerin
/// pit/tur istatistiklerini tutar; temiz turların örneklerini LapRecorder ile kaydeder ve tüm turları veritabanına yazar.
/// OnSessionInfo/OnSnapshot telemetri thread'inde çağrılır. Okunan özellikler değişmez nesnelerdir (UI thread'inden güvenle okunur).
/// SÖZLEŞME: genel API değişmez, yalnızca eklenebilir.
/// </summary>
public sealed class SessionTracker
{
    private const int YellowMask = FlagBits.Yellow | FlagBits.YellowWaving | FlagBits.Caution | FlagBits.CautionWaving;
    private const int RacingState = 4;
    private const int CheckeredState = 5;

    private readonly LapDatabaseService? _database;
    private readonly LapRecorder? _recorder;

    // ---------- Telemetri thread'ine ait değişebilir durum ----------
    private (string Track, string Car, int Sub, int Num)? _key;
    private readonly Dictionary<int, int> _savedLapIds = [];   // tur no → Laps.Id (LapRecorder kaydettiyse)
    private LapAccum? _accum;
    private PendingLap? _pending;
    private TelemetrySnapshot? _prev;
    private int _lastPosition;
    private int _lastIncidents;
    private bool _endMetaSaved;
    private readonly Dictionary<int, CarWork> _carWork = [];

    private sealed class LapAccum
    {
        public int LapNumber;
        public bool StartKnown;
        public double StartTime;
        public IReadOnlyList<double> Starts = [];
        public readonly List<double> CrossTimes = [];
        public int NextBoundary = 1;
        public bool Invalid, HasPit, Yellow, PrevOff;
        public int OffTracks, StartIncidents, LastIncidents;
        public double StartFuel = double.NaN, LastFuel = double.NaN;
        public double MaxSpeed, Coast, Full, Brake, Total, TrackTemp, AirTemp;
        public int SectorCount => Starts.Count;
    }

    private sealed record PendingLap(LapAccum Accum, PendingLapTime Time, double EndTime, int Position, int ClassPosition);

    private sealed class CarWork
    {
        public CarStats Stats = null!;
        public bool PrevPit;
        public double PitEntryTime = -1; // bilinmiyorsa -1
        public bool Seen;
    }

    public SessionTracker(LapDatabaseService? database = null)
    {
        _database = database;
        if (database != null)
        {
            _recorder = new LapRecorder(database);
            _recorder.LapSaved += lap =>
            {
                _savedLapIds[lap.LapNumber] = lap.LapId;
                LapSaved?.Invoke(lap);
            };
        }
    }

    /// <summary>Bir tur bitti (telemetri thread'i).</summary>
    public event Action<LapRecord>? LapCompleted;

    /// <summary>Temiz bir tur örnekleriyle kaydedildi (telemetri thread'i).</summary>
    public event Action<LapListItem>? LapSaved;

    /// <summary>Yeni oturum başladı; önceki veriler sıfırlandı (telemetri thread'i).</summary>
    public event Action<SessionSummary>? SessionStarted;

    public SessionSummary? Session { get; private set; }

    /// <summary>Geçerli oturumun veritabanı kimliği (Sessions.Id), yoksa 0.</summary>
    public int DbSessionId { get; private set; }

    /// <summary>Bu oturumda biten turlar, eskiden yeniye.</summary>
    public IReadOnlyList<LapRecord> Laps { get; private set; } = [];

    public LiveLapState Live { get; private set; } = LiveLapState.Empty;

    /// <summary>Oturumdaki en iyi sektör süreleri (geçerli turlardan).</summary>
    public IReadOnlyList<double> BestSectors { get; private set; } = [];

    /// <summary>En iyi sektörlerin toplamı; eksikse NaN.</summary>
    public double OptimalLap { get; private set; } = double.NaN;

    /// <summary>Oturumdaki en iyi geçerli tur; yoksa 0.</summary>
    public double BestLap { get; private set; }

    /// <summary>Oyuncunun başlangıç sırası (bilinmiyorsa 0).</summary>
    public int StartPosition { get; private set; }

    /// <summary>carIdx → istatistik.</summary>
    public IReadOnlyDictionary<int, CarStats> Cars { get; private set; } = new Dictionary<int, CarStats>();

    /// <summary>iRating listesinden Strength of Field: 1600/ln2 · ln(N / Σ exp(−iR/(1600/ln2))). iRating ≤ 0 sayılmaz; yoksa 0.</summary>
    public static int CalcSof(IEnumerable<int> iRatings)
    {
        var list = iRatings.Where(r => r > 0).ToList();
        if (list.Count == 0) return 0;
        var c = 1600.0 / Math.Log(2);
        var sum = list.Sum(r => Math.Exp(-r / c));
        return (int)Math.Round(c * Math.Log(list.Count / sum));
    }

    public void OnSessionInfo(SessionSummary session)
    {
        var key = (session.TrackName, session.CarName, session.SubSessionId, session.SessionNum);
        if (_key != null && _key.Value == key)
        {
            // Aynı oturum: yalnızca özet (sonuçlar, sürücüler) güncellenir.
            Session = session;
            return;
        }

        // Eski oturumu kapat.
        if (_key != null && DbSessionId != 0) SaveMeta();

        _key = key;
        Session = session;
        _savedLapIds.Clear();
        _accum = null; _pending = null; _prev = null;
        _lastPosition = 0; _lastIncidents = 0; _endMetaSaved = false;
        _carWork.Clear();

        DbSessionId = 0;
        if (_database != null)
        {
            try
            {
                DbSessionId = _database.CreateSession(session.TrackName, session.CarName, BuildMeta());
                _recorder?.UseSession(DbSessionId, session);
            }
            catch (SqliteException) { /* DB yazılamıyor: takip veritabanısız sürer */ }
        }

        Laps = []; Live = LiveLapState.Empty; BestSectors = []; OptimalLap = double.NaN;
        BestLap = 0; StartPosition = 0; Cars = new Dictionary<int, CarStats>();
        SessionStarted?.Invoke(session);
    }

    public void OnSnapshot(TelemetrySnapshot s)
    {
        if (Session == null || s.IsReplayPlaying) return;

        // Önce kaydedici: aynı karede LapSaved tetiklenip LapId bilinsin.
        _recorder?.OnSnapshot(s);

        if (_pending != null && _pending.Time.TryResolve(s, out var resolved)) FinishLap(resolved);

        if (s.PlayerPosition > 0) _lastPosition = s.PlayerPosition;
        _lastIncidents = s.Incidents;
        UpdateStartPosition(s);
        TrackLap(s);
        if (s.Cars != null) UpdateCars(s, s.Cars);

        if (!_endMetaSaved && s.SessionState >= CheckeredState && DbSessionId != 0)
        {
            _endMetaSaved = true;
            SaveMeta();
        }
        _prev = s;
    }

    // ---------- Oyuncu turları ----------

    private void UpdateStartPosition(TelemetrySnapshot s)
    {
        if (StartPosition != 0 || s.PlayerPosition <= 0) return;
        if (Session!.IsRace && s.SessionState < RacingState) return;
        StartPosition = s.PlayerPosition;
    }

    private LapAccum NewAccum(TelemetrySnapshot s, bool atCrossing, double crossTime)
    {
        var starts = Session!.SectorStarts.Count >= 2 ? Session.SectorStarts : [0, 1.0 / 3, 2.0 / 3];
        var a = new LapAccum
        {
            LapNumber = s.Lap,
            Starts = starts,
            StartIncidents = s.Incidents,
            LastIncidents = s.Incidents,
            StartFuel = s.FuelLevelL > 0 ? s.FuelLevelL : double.NaN,
            LastFuel = s.FuelLevelL > 0 ? s.FuelLevelL : double.NaN,
        };
        if (atCrossing)
        {
            a.StartKnown = true;
            a.StartTime = crossTime;
        }
        else if (s.LapDistPct <= 0.02 && s.LapCurrentTime >= 0)
        {
            a.StartKnown = true;
            a.StartTime = s.SessionTime - s.LapCurrentTime;
        }
        if (!a.StartKnown) a.Invalid = true; // yarım tur (ortadan başlandı)
        return a;
    }

    private void TrackLap(TelemetrySnapshot s)
    {
        if (_accum == null)
        {
            _accum = NewAccum(s, false, 0);
        }
        else if (s.Lap != _accum.LapNumber)
        {
            if (s.Lap > _accum.LapNumber && _prev != null)
            {
                // Turu bitir: S/F geçiş zamanını önceki-şimdiki kare arasında enterpole et.
                var crossTime = InterpolateFinish(_prev, s);
                if (_pending != null) FinishLap(_pending.Time.Fallback);
                _pending = new PendingLap(_accum, new PendingLapTime(s.SessionTime, _prev.LapLastTime, _prev.LapCurrentTime, _prev.LapDistPct),
                    crossTime, s.PlayerPosition, s.PlayerClassPosition);
                _accum = NewAccum(s, true, crossTime);

                if (_pending.Time.TryResolve(s, out var resolved)) FinishLap(resolved);
            }
            else
            {
                // Tur numarası geri gitti (sıfırlama/geri sarma): yarım tur.
                _accum = NewAccum(s, false, 0);
            }
        }
        else if (_prev != null)
        {
            CrossSectors(_accum, _prev, s);
        }

        var a = _accum!;
        Accumulate(a, s);
        Live = BuildLive(a, s);
    }

    private static double InterpolateFinish(TelemetrySnapshot p, TelemetrySnapshot s)
    {
        var p0 = p.LapDistPct;
        var p1 = s.LapDistPct + 1;
        if (p0 < 0.5 || p1 - p0 <= 0 || p1 - p0 > 0.5) return s.SessionTime;
        return p.SessionTime + (1 - p0) / (p1 - p0) * (s.SessionTime - p.SessionTime);
    }

    private static void CrossSectors(LapAccum a, TelemetrySnapshot p, TelemetrySnapshot s)
    {
        var dp = s.LapDistPct - p.LapDistPct;
        if (dp <= 0 || dp > 0.1) return;
        while (a.NextBoundary < a.SectorCount && p.LapDistPct < a.Starts[a.NextBoundary] && s.LapDistPct >= a.Starts[a.NextBoundary])
        {
            var b = a.Starts[a.NextBoundary];
            a.CrossTimes.Add(p.SessionTime + (b - p.LapDistPct) / dp * (s.SessionTime - p.SessionTime));
            a.NextBoundary++;
        }
    }

    private void Accumulate(LapAccum a, TelemetrySnapshot s)
    {
        if (s.OnPitRoad) { a.HasPit = true; a.Invalid = true; }
        if (!s.IsOnTrack || s.PlayerTrackSurface < 0) a.Invalid = true;

        var off = s.PlayerTrackSurface == 0;
        if (off)
        {
            a.Invalid = true;
            if (!a.PrevOff) a.OffTracks++;
        }
        a.PrevOff = off;

        a.LastIncidents = s.Incidents;
        if (s.Incidents > a.StartIncidents) a.Invalid = true;
        if ((s.SessionFlags & YellowMask) != 0) a.Yellow = true;

        if (_prev != null && ReferenceEquals(_prev, s) == false)
        {
            var dp = s.LapDistPct - _prev.LapDistPct;
            if (s.Lap == _prev.Lap && (Math.Abs(dp) > 0.1 || dp < -0.05)) a.Invalid = true; // büyük sıçrama / geri sarma / çekilme
            var dt = s.SessionTime - _prev.SessionTime;
            if (dt > 0 && dt < 0.5)
            {
                a.Total += dt;
                if (s.Throttle < 0.05 && s.Brake < 0.05 && s.SpeedKph > 30) a.Coast += dt;
                if (s.Throttle > 0.95) a.Full += dt;
                if (s.Brake > 0.05) a.Brake += dt;
            }
        }

        if (s.SpeedKph > a.MaxSpeed) a.MaxSpeed = s.SpeedKph;
        if (s.FuelLevelL > 0) a.LastFuel = s.FuelLevelL;
        a.TrackTemp = s.TrackTempC;
        a.AirTemp = s.AirTempC;
    }

    private static LiveLapState BuildLive(LapAccum a, TelemetrySnapshot s)
    {
        var completed = new List<double>();
        var last = a.StartTime;
        if (a.StartKnown)
        {
            foreach (var t in a.CrossTimes) { completed.Add(t - last); last = t; }
        }
        var elapsed = a.StartKnown ? Math.Max(0, s.SessionTime - last) : 0;
        return new LiveLapState(a.LapNumber, a.CrossTimes.Count, completed, elapsed, a.StartFuel);
    }

    private void FinishLap(double lapTime)
    {
        var pending = _pending!;
        _pending = null;
        if (lapTime <= 0) return; // süre bilinemedi (ör. yarım tur): kayıt yok

        var a = pending.Accum;

        IReadOnlyList<double> sectors = [];
        if (a.StartKnown && a.CrossTimes.Count == a.SectorCount - 1)
        {
            var list = new List<double>(a.SectorCount);
            var last = a.StartTime;
            foreach (var t in a.CrossTimes) { list.Add(t - last); last = t; }
            list.Add(pending.EndTime - last);
            sectors = list;
        }

        var fuelUsed = double.NaN;
        if (!double.IsNaN(a.StartFuel) && !double.IsNaN(a.LastFuel) && a.LastFuel <= a.StartFuel) fuelUsed = a.StartFuel - a.LastFuel;

        var rec = new LapRecord(a.LapNumber, lapTime)
        {
            IsValid = !a.Invalid,
            HasPit = a.HasPit,
            UnderYellow = a.Yellow,
            Incidents = Math.Max(0, a.LastIncidents - a.StartIncidents),
            OffTracks = a.OffTracks,
            FuelUsedL = fuelUsed,
            FuelLeftL = a.LastFuel,
            Position = pending.Position,
            ClassPosition = pending.ClassPosition,
            Sectors = sectors,
            MaxSpeedKph = a.MaxSpeed,
            CoastSeconds = a.Coast,
            FullThrottlePct = a.Total > 0 ? a.Full / a.Total : 0,
            BrakingPct = a.Total > 0 ? a.Brake / a.Total : 0,
            TrackTempC = a.TrackTemp,
            AirTempC = a.AirTemp,
            SessionTime = pending.EndTime,
            LapId = _savedLapIds.Remove(a.LapNumber, out var lapId) ? lapId : null,
        };

        Laps = [.. Laps, rec];
        if (rec.IsValid)
        {
            if (BestLap <= 0 || lapTime < BestLap) BestLap = lapTime;
            if (sectors.Count > 0) UpdateBestSectors(sectors);
        }

        if (_database != null && DbSessionId != 0)
        {
            try
            {
                _database.SaveSessionLap(DbSessionId, rec);
                _database.UpdateSessionMeta(DbSessionId, BuildMeta());
            }
            catch (SqliteException) { /* telemetri thread'i çökmesin */ }
        }

        LapCompleted?.Invoke(rec);
    }

    private void UpdateBestSectors(IReadOnlyList<double> sectors)
    {
        var best = new double[sectors.Count];
        for (var i = 0; i < best.Length; i++)
            best[i] = i < BestSectors.Count && BestSectors.Count == sectors.Count ? Math.Min(BestSectors[i], sectors[i]) : sectors[i];
        BestSectors = best;
        OptimalLap = best.Sum();
    }

    private SessionMeta BuildMeta()
    {
        var s = Session!;
        return new SessionMeta
        {
            SessionType = s.SessionType,
            SubSessionId = s.SubSessionId,
            SessionNum = s.SessionNum,
            StartPosition = StartPosition,
            FinishPosition = _lastPosition,
            Incidents = _lastIncidents,
            FieldSize = s.Drivers.Count,
            Sof = CalcSof(s.Drivers.Select(d => d.IRating)),
            TrackLengthM = s.TrackLengthM,
        };
    }

    private void SaveMeta()
    {
        if (_database == null || DbSessionId == 0) return;
        try { _database.UpdateSessionMeta(DbSessionId, BuildMeta()); }
        catch (SqliteException) { }
    }

    // ---------- Rakipler ----------

    private void UpdateCars(TelemetrySnapshot s, IReadOnlyList<CarState> cars)
    {
        var racing = s.SessionState >= RacingState;
        var isRace = Session!.IsRace;

        foreach (var c in cars)
        {
            if (!_carWork.TryGetValue(c.CarIdx, out var w))
            {
                w = new CarWork { Stats = new CarStats(c.CarIdx) };
                _carWork[c.CarIdx] = w;
            }

            var st = w.Stats;
            var recent = st.RecentLaps;
            if (c.LastLapTime > 0 && Math.Abs(c.LastLapTime - st.LastLap) > 1e-6)
            {
                recent = [.. recent, c.LastLapTime];
                if (recent.Count > 10) recent = recent.Skip(recent.Count - 10).ToList();
            }

            var pitStops = st.PitStops;
            var lastPitDuration = st.LastPitDuration;
            if (!w.Seen)
            {
                w.Seen = true;
                if (c.OnPitRoad) w.PitEntryTime = -1; // giriş zamanı bilinmiyor (ör. yarış başı)
            }
            else if (c.OnPitRoad && !w.PrevPit)
            {
                if (racing) pitStops++;
                w.PitEntryTime = s.SessionTime;
            }
            else if (!c.OnPitRoad && w.PrevPit)
            {
                // Yarış başındaki ilk pit çıkışı (giriş zamanı bilinmiyor) süre/pit sayılmaz.
                if (w.PitEntryTime >= 0) lastPitDuration = s.SessionTime - w.PitEntryTime;
                w.PitEntryTime = -1;
            }
            w.PrevPit = c.OnPitRoad;

            var lapsCompleted = c.LapCompleted > 0 ? c.LapCompleted : Math.Max(0, c.Lap - 1);
            var best = c.BestLapTime > 0 ? c.BestLapTime : (recent.Count > 0 ? recent.Min() : 0);
            var start = st.StartPosition;
            if (start == 0 && c.Position > 0 && (!isRace || racing)) start = c.Position;

            w.Stats = st with
            {
                PitStops = pitStops,
                LapsCompleted = lapsCompleted,
                BestLap = best,
                LastLap = c.LastLapTime > 0 ? c.LastLapTime : st.LastLap,
                RecentLaps = recent,
                StartPosition = start,
                LastPitDuration = lastPitDuration,
                InPit = c.OnPitRoad,
            };
        }

        Cars = _carWork.ToDictionary(kv => kv.Key, kv => kv.Value.Stats);
    }
}
