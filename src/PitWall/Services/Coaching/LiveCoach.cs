using System.Globalization;
using System.Windows.Threading;
using PitWall.Models;

namespace PitWall.Services.Coaching;

/// <summary>Saf karar mantığı (zamanlayıcı/olay bağı yok); sahte saatle test edilir.</summary>
public sealed class LiveCoachEngine
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private const int YellowMask = FlagBits.Yellow | FlagBits.YellowWaving | FlagBits.Caution | FlagBits.CautionWaving;
    public const double TipDistanceM = 150;
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(4);

    private readonly AppSettings _settings;
    private readonly Action<CoachCue> _emit;
    private readonly Func<DateTime> _now;

    private DateTime _lastCueAt = DateTime.MinValue;
    private int? _lastFlags;
    private bool _yellowSeen;
    private int _lastLeftRight;
    private int? _lastIncidents;
    private bool _wasOnPitRoad;
    private bool _limiterWarned;
    private bool _fuel2, _fuel1;
    private double _bestLap = double.NaN;
    private readonly Dictionary<string, int> _tipLap = [];

    private CoachReport? _report;
    private IReadOnlyList<Corner> _corners = [];

    public LiveCoachEngine(AppSettings settings, Action<CoachCue> emit, Func<DateTime>? clock = null)
    {
        _settings = settings;
        _emit = emit;
        _now = clock ?? (() => DateTime.UtcNow);
    }

    public void SetReport(CoachReport? report) => _report = report;
    public void SetCorners(IReadOnlyList<Corner> corners) => _corners = corners;

    /// <summary>Yeni oturum: durumu sıfırla.</summary>
    public void Reset()
    {
        _lastFlags = null; _yellowSeen = false; _lastLeftRight = 0; _lastIncidents = null;
        _wasOnPitRoad = false; _limiterWarned = false; _fuel2 = _fuel1 = false; _bestLap = double.NaN;
        _tipLap.Clear();
    }

    private bool TryEmit(string text, CueKind kind)
    {
        var now = _now();
        var bypass = kind is CueKind.Critical or CueKind.Spotter;
        if (!bypass && now - _lastCueAt < MinGap) return false;
        if (kind != CueKind.Spotter) _lastCueAt = now;
        _emit(new CoachCue(text, kind) { At = now });
        return true;
    }

    public void OnFrame(TelemetrySnapshot s, SessionSummary? session, double lapsOfFuel = double.NaN)
    {
        Spotter(s);
        Incidents(s);
        Flags(s);
        Fuel(lapsOfFuel);
        PitLimiter(s, session);
        if (_settings.CoachCues) CornerTips(s, session);
    }

    private void Spotter(TelemetrySnapshot s)
    {
        var v = s.CarLeftRight;
        if (v == _lastLeftRight) return;
        var prev = _lastLeftRight;
        _lastLeftRight = v;
        if (!_settings.SpotterVoice) return;
        string? text = v switch
        {
            2 => "Solda",
            3 => "Sağda",
            4 => "İki yanda",
            5 => "Solda iki",
            6 => "Sağda iki",
            1 when prev >= 2 => "Temiz",
            _ => null,
        };
        if (text != null) TryEmit(text, CueKind.Spotter);
    }

    private void Incidents(TelemetrySnapshot s)
    {
        if (_lastIncidents is not { } last) { _lastIncidents = s.Incidents; return; }
        if (s.Incidents > last)
        {
            if (TryEmit($"+{s.Incidents - last}x · toplam {s.Incidents}x", CueKind.Warning)) _lastIncidents = s.Incidents;
        }
        else _lastIncidents = s.Incidents;
    }

    private void Flags(TelemetrySnapshot s)
    {
        var f = s.SessionFlags;
        if (_lastFlags is not { } prev) { _lastFlags = f; _yellowSeen = (f & YellowMask) != 0; return; }
        if (f == prev) return;

        string? text = null; var kind = CueKind.Warning;
        bool Rose(int mask) => (f & mask) != 0 && (prev & mask) == 0;
        var yellowNow = (f & YellowMask) != 0;

        if (Rose(FlagBits.Black)) { text = "Siyah bayrak!"; kind = CueKind.Critical; }
        else if (Rose(FlagBits.Checkered)) { text = "Dama bayrağı"; kind = CueKind.Info; }
        else if (Rose(FlagBits.White)) { text = "Son tur"; kind = CueKind.Info; }
        else if (yellowNow && (prev & YellowMask) == 0) text = "Sarı bayrak";
        else if (Rose(FlagBits.Blue)) text = "Mavi bayrak";
        else if (!yellowNow && _yellowSeen && (f & FlagBits.Green) != 0) { text = "Yeşil"; kind = CueKind.Good; }

        if (text == null) { _lastFlags = f; _yellowSeen = yellowNow || (_yellowSeen && (f & FlagBits.Green) == 0); return; }
        if (TryEmit(text, kind))
        {
            _lastFlags = f;
            _yellowSeen = yellowNow;
        }
    }

    private void Fuel(double laps)
    {
        if (double.IsNaN(laps)) return;
        if (laps >= 2.5) { _fuel2 = _fuel1 = false; return; }
        if (laps < 1 && !_fuel1)
        {
            if (TryEmit("Yakıt 1 tur", CueKind.Critical)) _fuel1 = _fuel2 = true;
        }
        else if (laps < 2 && !_fuel2)
        {
            if (TryEmit("Yakıt 2 tur", CueKind.Warning)) _fuel2 = true;
        }
    }

    private void PitLimiter(TelemetrySnapshot s, SessionSummary? session)
    {
        if (!s.OnPitRoad) { _wasOnPitRoad = false; _limiterWarned = false; return; }
        _wasOnPitRoad = true;
        var limit = session?.PitSpeedLimitKph ?? 0;
        if (limit <= 0 || _limiterWarned || s.PitLimiterOn || s.SpeedKph <= limit + 5) return;
        if (TryEmit("Limitör!", CueKind.Critical)) _limiterWarned = true;
    }

    private void CornerTips(TelemetrySnapshot s, SessionSummary? session)
    {
        var report = _report;
        var len = session?.TrackLengthM ?? 0;
        if (report == null || len <= 0 || !s.IsOnTrack || s.OnPitRoad) return;

        foreach (var a in report.Areas.Where(a => a.CornerLabel != null).Take(6))
        {
            var label = a.CornerLabel!;
            if (_tipLap.TryGetValue(label, out var l) && l == s.Lap) continue;
            var text = a.Category switch
            {
                ImprovementCategory.Braking => $"{label}: geç fren",
                ImprovementCategory.CornerSpeed => $"{label}: hızı taşı",
                ImprovementCategory.Throttle => $"{label}: erken gaz",
                ImprovementCategory.Coasting => $"{label}: boşta kalma",
                ImprovementCategory.Consistency => $"{label}: aynı nokta",
                _ => null,
            };
            if (text == null) continue;

            double? pct = _corners.FirstOrDefault(c => c.Label.Equals(label, StringComparison.OrdinalIgnoreCase)) is { } c
                ? c.BrakePct ?? c.ApexPct
                : a.CornerPct;
            if (pct is not { } target) continue;

            var ahead = target - s.LapDistPct;
            if (ahead < -0.5) ahead += 1;
            else if (ahead < 0) continue;
            var meters = ahead * len;
            if (meters > TipDistanceM || meters < 0) continue;

            if (TryEmit(text, CueKind.Info)) _tipLap[label] = s.Lap;
            return;
        }
    }

    /// <summary>Tur bitti: yeni en iyi ya da fark mesajı.</summary>
    public void OnLap(LapRecord lap)
    {
        if (!_settings.CoachCues || !lap.IsValid || lap.LapTime <= 0) return;
        if (double.IsNaN(_bestLap))
        {
            if (TryEmit(Short(lap.LapTime), CueKind.Info)) _bestLap = lap.LapTime;
            return;
        }
        if (lap.LapTime < _bestLap)
        {
            if (TryEmit($"En iyi tur! {Short(lap.LapTime)}", CueKind.Good)) _bestLap = lap.LapTime;
            else _bestLap = lap.LapTime;
            return;
        }
        var d = lap.LapTime - _bestLap;
        TryEmit($"{Short(lap.LapTime)} · +{d.ToString("0.0", Tr)}", CueKind.Info);
    }

    private static string Short(double t)
    {
        var m = (int)(t / 60);
        return string.Create(Tr, $"{m}:{t - m * 60:00.0}");
    }
}

/// <summary>Hub'a bağlanan canlı koç + ses. AppServices ile Attach edilir.</summary>
public sealed class LiveCoach : IDisposable
{
    private readonly VoiceService _voice;
    private LiveCoachEngine? _engine;
    private AppServices? _services;
    private int _lapsSinceAnalysis;
    private int _analysisToken;
    private DateTime _lastFuelCalc = DateTime.MinValue;
    private double _lapsOfFuel = double.NaN;

    public LiveCoach(VoiceService voice) => _voice = voice;

    /// <summary>Son analiz raporu (sohbet/UI de kullanır).</summary>
    public CoachReport? Report { get; private set; }

    public void Attach(AppServices services)
    {
        _services = services;
        _engine = new LiveCoachEngine(services.Settings, cue => services.Hub.PostCue(cue));
        _engine.SetCorners(services.Corners);
        services.ReferenceChanged += () => _engine.SetCorners(services.Corners);
        services.Hub.Frame += OnFrame;
        services.Hub.LapCompleted += OnLap;
        services.Hub.SessionChanged += OnSession;
        services.Hub.CueRaised += OnCue;
        if (services.Hub.Session != null) OnSession(services.Hub.Session);
    }

    private void OnCue(CoachCue cue)
    {
        var s = _services!.Settings;
        if (!cue.Speak || !s.VoiceEnabled) return;
        if (cue.Kind == CueKind.Spotter && !s.SpotterVoice) return;
        _voice.Speak(cue.Text, cue.Kind is CueKind.Critical or CueKind.Spotter ? VoicePriority.Critical : VoicePriority.Normal);
    }

    private void OnFrame(TelemetrySnapshot snap)
    {
        var sv = _services!;
        var now = DateTime.UtcNow;
        if ((now - _lastFuelCalc).TotalSeconds >= 1)
        {
            _lastFuelCalc = now;
            try
            {
                _lapsOfFuel = FuelCalculator.Compute(sv.Tracker.Laps, snap, sv.Hub.Session, sv.Settings.FuelMarginLaps).LapsOfFuel;
            }
            catch { _lapsOfFuel = double.NaN; }
        }
        _engine!.OnFrame(snap, sv.Hub.Session, _lapsOfFuel);
    }

    private void OnLap(LapRecord lap)
    {
        _engine!.OnLap(lap);
        if (++_lapsSinceAnalysis >= 3) { _lapsSinceAnalysis = 0; RefreshReport(sameSessionOnly: true); }
    }

    private void OnSession(SessionSummary session)
    {
        _engine!.Reset();
        _lapsSinceAnalysis = 0;
        RefreshReport(sameSessionOnly: false);
    }

    private void RefreshReport(bool sameSessionOnly)
    {
        var sv = _services!;
        var token = ++_analysisToken;
        var session = sv.Hub.Session;
        var currentId = sv.Tracker.DbSessionId;
        var db = sv.Database;
        Task.Run(() =>
        {
            try
            {
                var id = currentId;
                if (!sameSessionOnly && session != null)
                {
                    var prev = db.GetSessions().FirstOrDefault(x => x.SessionId != currentId && x.LapCount > 0
                        && x.TrackName == session.TrackName && x.CarName == session.CarName);
                    if (prev != null) id = prev.SessionId;
                }
                if (id <= 0) return null;
                return SessionAnalyzer.Analyze(db, id);
            }
            catch { return null; }
        }).ContinueWith(t =>
        {
            if (t.Result is { IsEmpty: false } r && token == _analysisToken)
            {
                Report = r;
                _engine?.SetReport(r);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void Dispose()
    {
        if (_services == null) return;
        _services.Hub.Frame -= OnFrame;
        _services.Hub.LapCompleted -= OnLap;
        _services.Hub.SessionChanged -= OnSession;
        _services.Hub.CueRaised -= OnCue;
        _services = null;
    }
}
