using System.Diagnostics;
using PitWall.Models;
using PitWall.Services.Demo;

namespace PitWall.Services;

/// <summary>
/// iRacing olmadan tüm özellikleri gösteren sentetik telemetri (pist, oyuncu, rakipler, bayraklar, hava...). Aynı tohum aynı akışı üretir.
/// Senaryo: 25 turluk yarış; oyuncu yarışın ortasında (10. tur sonrası) bir kez pite girer (lastik + yakıt), yakıt yeterli kalır.
/// </summary>
public sealed class DemoTelemetrySource : ITelemetrySource
{
    private const double Dt = 1.0 / 60;
    private const int Laps = 25;
    private const double ParadeSeconds = 8;
    private const int TableN = 500;
    private const int PlayerPitLap = 10;
    private const double PitServiceSeconds = 14;
    private const double FuelPerLap = 2.9;
    private const double RaceSeconds = 2700;
    private static readonly double[] Ratio = [0, 320, 235, 180, 145, 120, 100.5];

    private enum Phase { Parade, Racing, Finished }

    private readonly int _seed;
    private readonly Random _rng;
    private readonly DemoTrack _track = DemoTrack.Build();
    private readonly DemoDriver _driver;
    private readonly DemoAiCar[] _ai;
    private readonly object _gate = new();
    private readonly double _paceK;
    private readonly int[] _pos = new int[20];
    private readonly int[] _cpos = new int[20];
    private readonly int[] _order = new int[20];
    private readonly double[] _key = new double[20];
    private readonly List<DriverInfo> _drivers = [];

    private Thread? _thread;
    private volatile bool _stop;
    private bool _announced;
    private bool _summaryDirty;

    // ---- oturum ----
    private Phase _phase;
    private double _time, _phaseT, _raceT, _finT;
    private long _frame;
    private int _sessionCounter, _subSessionId, _finishCounter;
    private bool _playerFinished;
    private double _yellowT; private bool _yellowArmed, _blue;
    private SessionSummary? _summary;
    private int _playerGrid;

    // ---- oyuncu ----
    private DemoLapProfile _profile = new();
    private double _dist, _v, _aSm, _lapTimer, _lastLap, _bestLap;
    private int _lapIdx, _incidents, _playerFinishOrder;
    private DemoPit _pit;
    private double _fuel, _fuelAdd, _fuelRate, _steer, _rpm;
    private int _gear; private double _shiftAt;
    private bool _wasStall, _abs; private int _absFrame;
    private double _offT, _offAt; private bool _offDone;
    private double _water, _oil;
    private readonly double[] _tireTemp = new double[12];
    private readonly double[] _tireWear = new double[4];
    private readonly double[] _cur = new double[TableN + 1], _best = new double[TableN + 1], _lastT = new double[TableN + 1],
        _opt = new double[TableN + 1], _sessBest = new double[TableN + 1], _sessOpt = new double[TableN + 1];
    private readonly double[] _secBest = [double.MaxValue, double.MaxValue, double.MaxValue];
    private int _tabK;
    private bool _hasBest;
    private int _carLeftRight = 1;

    public DemoTelemetrySource(int seed = 7)
    {
        _seed = seed;
        _rng = new Random(seed);
        _driver = new DemoDriver(_track);
        _paceK = _driver.IdealLapTime / 104.2;
        _ai = CreateAi();
        BuildDrivers();
        NewSession();
    }

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<TelemetrySnapshot>? SnapshotReceived;
    public event Action<SessionSummary>? SessionInfoReceived;

    public bool IsConnected { get; private set; }

    /// <summary>Arka plan thread'inde 60 Hz üretime başlar.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            _stop = false;
            IsConnected = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "DemoTelemetry" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? t;
        lock (_gate) { t = _thread; _thread = null; _stop = true; }
        if (t != null && t != Thread.CurrentThread) t.Join(2000);
        if (!IsConnected) return;
        IsConnected = false;
        _announced = false;
        Disconnected?.Invoke();
    }

    /// <summary>Senkron üretim: <paramref name="frames"/> kare (1/60 s sim zamanı) üretir ve olayları çağıranın thread'inde tetikler.</summary>
    public void Pump(int frames)
    {
        IsConnected = true;
        Announce();
        for (var i = 0; i < frames; i++) EmitFrame();
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ iş parçacığı

    private void Run()
    {
        var sw = Stopwatch.StartNew();
        long done = 0;
        try { Announce(); } catch { /* dinleyici hatası kaynağı durdurmasın */ }
        while (!_stop)
        {
            var target = (long)(sw.Elapsed.TotalSeconds * 60);
            var n = 0;
            while (done < target && n < 8 && !_stop)
            {
                try { EmitFrame(); } catch { /* dinleyici hatası kaynağı durdurmasın */ }
                done++; n++;
            }
            if (target - done > 30) done = target; // geride kalındıysa yetişmeye çalışıp spiral yapma
            Thread.Sleep(1);
        }
    }

    private void Announce()
    {
        if (_announced) return;
        _announced = true;
        Connected?.Invoke();
        SessionSummary s;
        lock (_gate) { s = _summary!; _summaryDirty = false; }
        SessionInfoReceived?.Invoke(s);
    }

    private void EmitFrame()
    {
        TelemetrySnapshot snap;
        SessionSummary? info = null;
        lock (_gate)
        {
            snap = Step();
            if (_summaryDirty) { _summary = MakeSummary(); info = _summary; _summaryDirty = false; }
        }
        if (info != null) SessionInfoReceived?.Invoke(info);
        SnapshotReceived?.Invoke(snap);
    }

    // ------------------------------------------------------------------ kurulum

    private DemoAiCar[] CreateAi()
    {
        string[] teams = ["Ege Yarış", "Marmara Sport", "Anadolu GT", "Karadeniz Motor", "Toros Racing", "Akdeniz Takımı", "Kızılırmak GT", "Boğaz Sport"];
        var list = new List<DemoAiCar>();
        for (var i = 1; i < 20; i++)
        {
            var gt3 = i <= 11;
            var ir = 1100 + _rng.Next(2700);
            var (lc, lcol) = ir > 3200 ? ("A", 0x0153DB) : ir > 2500 ? ("B", 0x00C702) : ir > 1800 ? ("C", 0xFEEC04) : ir > 1400 ? ("D", 0xFC8A27) : ("R", 0xFC0706);
            var no = 10 + i * 3 + i % 4;
            list.Add(new DemoAiCar
            {
                Idx = i,
                Number = no.ToString(),
                Name = $"Sürücü {no}",
                ClassName = gt3 ? "GT3" : "GT4",
                CarName = gt3 ? "Demo GT3" : "Demo GT4",
                ClassColor = gt3 ? 0xFFDA59 : 0x33CEFF,
                ClassId = gt3 ? 4011 : 4012,
                ClassEst = gt3 ? 105 : 114,
                IRating = ir,
                License = $"{lc} {1 + _rng.NextDouble() * 3.98:0.00}",
                LicenseColor = lcol,
                Team = teams[i % teams.Length],
                BasePace = gt3 ? 104 + _rng.NextDouble() * 4 : 112 + _rng.NextDouble() * 4,
                PitLap = 8 + i % 7,
            });
        }
        return [.. list];
    }

    private void BuildDrivers()
    {
        _drivers.Add(new DriverInfo(0, "7", "Sen", "GT3", 0xFFDA59, true)
        {
            ClassId = 4011, IRating = 2450, License = "B 3.12", LicenseColor = 0x00C702, TeamName = "Demo Takımı",
            CarName = "Demo GT3", ClassEstLapTime = 105,
        });
        foreach (var c in _ai)
            _drivers.Add(new DriverInfo(c.Idx, c.Number, c.Name, c.ClassName, c.ClassColor, false)
            {
                ClassId = c.ClassId, IRating = c.IRating, License = c.License, LicenseColor = c.LicenseColor,
                TeamName = c.Team, CarName = c.CarName, ClassEstLapTime = c.ClassEst,
            });
    }

    private void NewSession()
    {
        _sessionCounter++;
        _subSessionId = 990000 + _seed + _sessionCounter - 1;
        _phase = Phase.Parade; _phaseT = 0; _raceT = 0; _finT = 0;
        _finishCounter = 0; _playerFinished = false; _playerFinishOrder = 0;
        _yellowT = 0; _yellowArmed = false; _blue = false;

        // Izgara: GT3'ler önde (oyuncu 2. sırada), GT4'ler arkada.
        var gt3 = _ai.Where(a => a.ClassId == 4011).OrderBy(a => a.BasePace + (_rng.NextDouble() - 0.5) * 1.5).ToList();
        var gt4 = _ai.Where(a => a.ClassId != 4011).OrderBy(a => a.BasePace + (_rng.NextDouble() - 0.5) * 1.5).ToList();
        for (var i = 0; i < gt3.Count; i++) gt3[i].Grid = i < 1 ? i + 1 : i + 2;
        for (var i = 0; i < gt4.Count; i++) gt4[i].Grid = gt3.Count + 2 + i;
        _playerGrid = 2;

        _dist = -(6 + 8 * (_playerGrid - 1)); _v = 0; _aSm = 0; _lapIdx = -1; _lapTimer = 0;
        _lastLap = 0; _bestLap = 0; _hasBest = false; _incidents = 0; _tabK = 0;
        Array.Fill(_secBest, double.MaxValue);
        _pit.Reset(); _fuel = 70; _fuelAdd = 0; _fuelRate = 0; _wasStall = false;
        _gear = 1; _shiftAt = 7500; _rpm = 1000; _steer = 0;
        _offT = 0; _offAt = -1; _offDone = true;
        _water = 88; _oil = 100;
        for (var i = 0; i < 4; i++) _tireWear[i] = 1;
        for (var i = 0; i < 12; i++) _tireTemp[i] = 72;
        _profile = _driver.BuildLap(_rng, 0, _paceK);

        foreach (var c in _ai)
        {
            c.Dist = -(6 + 8 * (c.Grid - 1)); c.V = 0; c.LapIdx = -1; c.LapTimer = 0; c.Last = 0; c.Best = 0; c.BestLap = 0;
            c.Incidents = 0; c.Finished = false; c.FinishOrder = 0; c.Pit.Reset(); c.InRange = false;
            c.K = _driver.IdealLapTime / c.BasePace;
        }
        Rank();
        _summary = MakeSummary();
        _summaryDirty = true;
    }

    private SessionSummary MakeSummary()
    {
        var results = new List<SessionResult>(20);
        for (var i = 0; i < 20; i++)
        {
            if (i == 0)
                results.Add(new SessionResult(0, _pos[0], _cpos[0], Math.Clamp(_lapIdx, 0, Laps), _bestLap > 0 ? _bestLap : -1, _lastLap > 0 ? _lastLap : -1, _incidents));
            else
            {
                var c = _ai[i - 1];
                results.Add(new SessionResult(i, _pos[i], _cpos[i], Math.Clamp(c.LapIdx, 0, Laps), c.Best > 0 ? c.Best : -1, c.Last > 0 ? c.Last : -1, c.Incidents) { FastestLap = c.BestLap });
            }
        }
        results.Sort((a, b) => a.Position.CompareTo(b.Position));
        var grid = new Dictionary<int, int> { [0] = _playerGrid };
        foreach (var c in _ai) grid[c.Idx] = c.Grid;

        return new SessionSummary("Demo Pist", "Demo GT3", _track.Length)
        {
            SubSessionId = _subSessionId,
            SessionNum = 2,
            SessionType = "Race",
            SessionName = "RACE",
            SessionLaps = Laps,
            SessionTimeSeconds = RaceSeconds,
            TrackConfig = "Grand Prix",
            TrackCity = "Demo Şehir",
            TrackCountry = "Türkiye",
            PitSpeedLimitKph = 60,
            FuelMaxL = 110,
            FuelKgPerL = 0.75,
            ShiftRpmFirst = 6500, ShiftRpmShift = 7500, ShiftRpmLast = 7800, ShiftRpmBlink = 7900,
            RedlineRpm = 8000, IdleRpm = 1000,
            CarEstLapTime = 105,
            IncidentLimit = 17,
            PlayerCarIdx = 0,
            Drivers = _drivers,
            SectorStarts = [0, 0.33, 0.66],
            Results = results,
            GridPositions = grid,
        };
    }

    // ------------------------------------------------------------------ yardımcılar

    private static double Lerp(double[] a, int i0, int i1, double f) => a[i0] + (a[i1] - a[i0]) * f;

    private static double Mod(double d, double len) => d - Math.Floor(d / len) * len;

    private static double TableAt(double[] tab, double pct)
    {
        var x = Math.Clamp(pct, 0, 1) * TableN;
        var i = Math.Min((int)x, TableN - 1);
        return tab[i] + (tab[i + 1] - tab[i]) * (x - i);
    }

    private static double Smooth(double cur, double target, double dt, double tau) => cur + (target - cur) * Math.Min(1, dt / tau);

    private static int GearFor(double v)
    {
        for (var g = 1; g < 6; g++) if (v * Ratio[g] <= 7400) return g;
        return 6;
    }

    /// <summary>Toplam mesafeye (bitirenler en üstte, bitiş sırasıyla) göre genel ve sınıf sıralaması.</summary>
    private void Rank()
    {
        _key[0] = _playerFinishOrder > 0 ? 1e9 - _playerFinishOrder : _dist;
        for (var i = 1; i < 20; i++) { var c = _ai[i - 1]; _key[i] = c.Finished ? 1e9 - c.FinishOrder : c.Dist; }
        for (var i = 0; i < 20; i++)
        {
            var j = i;
            while (j > 0 && _key[_order[j - 1]] < _key[i]) { _order[j] = _order[j - 1]; j--; }
            _order[j] = i;
        }
        var gt3 = 0; var gt4 = 0;
        for (var r = 0; r < 20; r++)
        {
            var car = _order[r];
            _pos[car] = r + 1;
            var isGt3 = car == 0 || _ai[car - 1].ClassId == 4011;
            _cpos[car] = isGt3 ? ++gt3 : ++gt4;
        }
    }

    // ------------------------------------------------------------------ bir kare

    private TelemetrySnapshot Step()
    {
        const double dt = Dt;
        _frame++;
        _time += dt;
        var len = _track.Length;

        switch (_phase)
        {
            case Phase.Parade:
                _phaseT += dt;
                if (_phaseT >= ParadeSeconds) { _phase = Phase.Racing; _raceT = 0; }
                break;
            case Phase.Racing: _raceT += dt; break;
            case Phase.Finished:
                _raceT += dt;
                if (_playerFinished)
                {
                    _finT += dt;
                    if (_finT >= 20) NewSession();
                }
                break;
        }
        var moving = _phase != Phase.Parade;

        // ---------------- oyuncu ----------------
        var sLap = Mod(_dist, len);
        var idxF = sLap / _track.Ds;
        var i0 = Math.Min((int)idxF, _track.N - 1);
        var i1 = i0 + 1 == _track.N ? 0 : i0 + 1;
        var fr = idxF - i0;
        var kap = Lerp(_track.Kappa, i0, i1, fr);
        var vProfile = Lerp(_profile.V, i0, i1, fr);
        var apexV = _profile.ApexAhead[i0];

        // Pist dışına çıkış (yaklaşık 8 turda 1).
        if (_offT > 0) _offT -= dt;
        else if (!_offDone && _lapIdx >= 1 && sLap >= _offAt && sLap < _offAt + 40)
        {
            _offDone = true; _offT = 1.5;
            _incidents += 1 + _rng.Next(2);
        }
        var off = _offT > 0;
        var vT = off ? vProfile * 0.82 : vProfile;

        var vOld = _v;
        double vNew = 0;
        var wantsPit = _lapIdx == PlayerPitLap && _phase == Phase.Racing;
        if (moving)
        {
            vT = _pit.Apply(wantsPit, _dist, sLap, len, _lapIdx, vT, dt, PitServiceSeconds);
            vNew = Math.Min(vT, vOld + DemoDynamics.MaxAccel(vOld) * dt);
            if (vNew < 0) vNew = 0;
        }
        var stall = _pit.InStall;
        if (stall && !_wasStall)
        {
            var needed = (Laps - _lapIdx) * FuelPerLap + 1.5;
            _fuelAdd = Math.Clamp(needed - _fuel, 0, 110 - _fuel);
        }
        if (stall) _fuel += _fuelAdd * dt / PitServiceSeconds;
        if (_wasStall && !stall) { for (var i = 0; i < 4; i++) _tireWear[i] = 1; _fuelAdd = 0; }
        _wasStall = stall;

        var aLong = (vNew - vOld) / dt;
        _aSm += (aLong - _aSm) * 0.3;
        _dist += 0.5 * (vOld + vNew) * dt;
        _v = vNew;

        // Çizgi geçişi.
        var newIdx = (int)Math.Floor(_dist / len);
        if (newIdx > _lapIdx) OnPlayerCross(newIdx, len);
        else if (moving) _lapTimer += dt;

        if (_lapIdx >= 0 && moving)
        {
            var kk = Math.Min((int)(Mod(_dist, len) / len * TableN), TableN);
            while (_tabK < kk) { _tabK++; _cur[_tabK] = _lapTimer; }
        }

        // ---------------- yarış akışı ----------------
        StepAi(dt, len, moving);
        if (_frame % 3 == 0) Rank();
        UpdateFlagsState(dt, len);
        UpdateContact();

        // ---------------- girişler ----------------
        var v = _v;
        var brake = 0.0; var thr = 0.0;
        if (moving && !stall)
        {
            // Profil, zaman ölçeklemesiyle (k) üretildi; fiziksel oranları profil uzayında hesapla.
            var vu = v / _paceK; var au = _aSm / (_paceK * _paceK);
            if (au < -3.2)
            {
                var r = Math.Clamp(-au / DemoDynamics.BrakeDecel(vu), 0, 1);
                var trail = Math.Clamp((v - apexV) / (0.15 * v + 2), 0.18, 1);
                brake = Math.Clamp(0.95 * Math.Pow(r, 0.8) * trail + DemoDriver.Gauss(_rng) * 0.01, 0, 0.97);
            }
            if (brake < 0.02 && au >= -0.8)
                thr = vT - v > 1.5 ? 1 : Math.Clamp((au + DemoDynamics.Drag(vu)) / DemoDynamics.Thrust(vu), 0, 1);
            if (thr > 0.02 && thr < 0.98) thr = Math.Clamp(thr + DemoDriver.Gauss(_rng) * 0.008, 0, 1);
        }

        _absFrame++;
        if (_absFrame % 8 == 0) _abs = brake > 0.85 && v > 30 && _rng.NextDouble() < 0.55;
        if (brake <= 0.85) _abs = false;

        // Vites / devir.
        if (v < 0.5) { _gear = 1; _shiftAt = 7500; }
        else
        {
            while (_gear < 6 && v * Ratio[_gear] >= _shiftAt) { _gear++; _shiftAt = _rng.NextDouble() < 0.08 ? 8100 : 7500; }
            while (_gear > 1 && v * Ratio[_gear - 1] < 7000) _gear--;
        }
        var rawRpm = v * Ratio[_gear];
        var limiter = rawRpm >= 8000;
        var rpm = Math.Clamp(rawRpm, 1000, 8000);
        if (v < 6 && thr > 0.5) rpm = Math.Max(rpm, 4200 + 600 * Math.Min(1, v / 6));
        _rpm = Smooth(_rpm, rpm, dt, 0.04);
        var clutch = v < 1.2 ? 1.0 : 0.0;

        // Direksiyon ve ivmeler.
        var steerT = kap * 1925.0;
        _steer += (steerT - _steer) * 0.4 + DemoDriver.Gauss(_rng) * 0.12;
        var latG = Math.Clamp(kap * v * v / DemoDynamics.G, -2.2, 2.2);
        var pctTorque = Math.Clamp(0.55 * latG + DemoDriver.Gauss(_rng) * 0.03, -1, 1);
        var vr = v / DemoDynamics.VTop;
        var vert = 1.0 + 0.3 * vr * vr + DemoDriver.Gauss(_rng) * (off ? 0.22 : 0.015);

        // Konum.
        var px = Lerp(_track.X, i0, i1, fr); var py = Lerp(_track.Y, i0, i1, fr);
        var head = Lerp(_track.Heading, i0, i1, fr);
        _track.ToLatLon(px, py, out var lat, out var lon);
        var yawNorth = head - Math.PI / 2;
        yawNorth = Math.Atan2(Math.Sin(yawNorth), Math.Cos(yawNorth));

        // Yakıt.
        var rate = !moving || stall ? 0 : 0.0298 * (0.2 + thr);
        _fuel = Math.Max(0.2, _fuel - rate * dt);
        _fuelRate = Smooth(_fuelRate, rate, dt, 0.5);

        // Motor sıcaklıkları.
        _water = Smooth(_water, 88 + 8 * Math.Clamp(0.5 * thr + 0.5 * vr, 0, 1), dt, 25);
        _oil = Smooth(_oil, 100 + 12 * Math.Clamp(_rpm / 8000, 0, 1), dt, 35);

        UpdateTires(dt, latG, brake, thr, v);

        // Deltalar.
        var pct = Mod(_dist, len) / len;
        var lapT = _lapIdx >= 0 ? _lapTimer : 0;
        var ok = _hasBest && _lapIdx >= 0;
        var dBest = ok ? lapT - TableAt(_best, pct) : 0;
        var dOpt = ok ? lapT - TableAt(_opt, pct) : 0;
        var dSB = ok ? lapT - TableAt(_sessBest, pct) : 0;
        var dSO = ok ? lapT - TableAt(_sessOpt, pct) : 0;
        var dLast = ok ? lapT - TableAt(_lastT, pct) : 0;

        var engine = (_pit.OnRoad ? 0x10 : 0) | (limiter ? 0x20 : 0);
        var surface = stall ? 1 : _pit.OnRoad ? 2 : off ? 0 : 3;
        var pitReq = _pit.Phase is 1 or 2;
        var lapsRemain = _phase == Phase.Parade ? Laps : Math.Max(0, Laps - Math.Max(0, _lapIdx));

        return new TelemetrySnapshot(
            SpeedKph: v * 3.6,
            Rpm: _rpm,
            Gear: _gear,
            Throttle: thr,
            Brake: brake,
            Clutch: clutch,
            SteeringAngleDeg: _steer,
            SteeringTorqueNm: pctTorque * 30,
            SteeringPctTorque: pctTorque,
            Lap: _lapIdx < 0 ? 0 : _lapIdx + 1,
            LapDistPct: pct,
            LapCurrentTime: lapT,
            LapLastTime: _lastLap,
            LapBestTime: _bestLap,
            FuelLevelPct: _fuel / 110,
            LatAccelG: latG,
            LongAccelG: _aSm / DemoDynamics.G,
            IsOnTrack: true,
            SessionTime: _time,
            OnPitRoad: _pit.OnRoad,
            Lat: lat,
            Lon: lon,
            Cars: _frame % 3 == 0 ? BuildCars(len) : null)
        {
            FuelLevelL = _fuel,
            FuelUsePerHourKg = _fuelRate * 3600 * 0.75,
            WaterTempC = _water,
            OilTempC = _oil,
            OilPressBar = 4.6 + DemoDriver.Gauss(_rng) * 0.03 + 0.2 * (_rpm / 8000 - 0.5),
            FuelPressBar = 3.8 + DemoDriver.Gauss(_rng) * 0.02,
            Voltage = 13.8 + DemoDriver.Gauss(_rng) * 0.02,
            EngineWarnings = engine,
            BrakeBias = 54.5,
            TractionControl = 4,
            AbsSetting = 3,
            AbsActive = _abs,
            SteeringMaxForceNm = 30,
            DrsStatus = 0,
            PushToPassCount = -1,
            PushToPassActive = false,

            SessionNum = 2,
            SessionState = _phase == Phase.Parade ? 3 : _phase == Phase.Racing ? 4 : 5,
            SessionFlags = ComputeFlags(),
            SessionTimeRemain = Math.Max(0, RaceSeconds - _raceT),
            SessionLapsRemain = lapsRemain,
            SessionLapsTotal = Laps,
            SessionTimeTotal = RaceSeconds,
            SessionTimeOfDay = 13 * 3600 + _time,
            LapCompleted = Math.Clamp(_lapIdx, 0, Laps),
            PlayerPosition = _pos[0],
            PlayerClassPosition = _cpos[0],
            Incidents = _incidents,
            TeamIncidents = _incidents,
            PlayerTrackSurface = surface,
            PlayerTrackSurfaceMaterial = off ? 4 : 0,
            CarLeftRight = _carLeftRight,
            InPitStall = stall,
            PitstopActive = stall,
            PitServiceFlags = pitReq ? 0x1F : 0,
            PitServiceFuelL = pitReq ? (stall ? _fuelAdd : Math.Max(0, (Laps - _lapIdx) * FuelPerLap + 1.5 - _fuel)) : 0,
            CamCarIdx = 0,
            DisplayUnits = 1,

            DeltaToBest = dBest, DeltaToBestOk = ok,
            DeltaToOptimal = dOpt, DeltaToOptimalOk = ok,
            DeltaToSessionBest = dSB, DeltaToSessionBestOk = ok,
            DeltaToSessionOptimal = dSO, DeltaToSessionOptimalOk = ok,
            DeltaToSessionLast = dLast, DeltaToSessionLastOk = ok,

            AirTempC = 24 + 0.8 * Math.Sin(_time / 600.0),
            TrackTempC = 38 + 1.5 * Math.Sin(_time / 900.0 + 1),
            RelativeHumidity = 0.55 + 0.02 * Math.Sin(_time / 800.0),
            WindVelMs = 3.2 + 0.4 * Math.Sin(_time / 120.0),
            WindDirRad = 3.8,
            FogLevel = 0, Precipitation = 0, TrackWetness = 1, Skies = 1, DeclaredWet = false,

            VertAccelG = vert,
            YawRate = kap * v,
            YawNorthRad = yawNorth,
            PitchRad = -0.02 * _aSm / DemoDynamics.G,
            RollRad = -0.03 * latG,

            Tires = BuildTires(),

            FrameRate = 120 + DemoDriver.Gauss(_rng) * 2.5,
            CpuUsage = 0.35,
            GpuUsage = 0.62,
            ChanLatency = 0.035,
            ChanQuality = 0.98,
        };
    }

    // ------------------------------------------------------------------ olaylar

    private void OnPlayerCross(int newIdx, double len)
    {
        var overshoot = _dist - newIdx * len;
        var tCross = Math.Clamp(Dt - overshoot / Math.Max(_v, 0.5), 0, Dt);
        if (_lapIdx >= 0)
        {
            var lapTime = _lapTimer + tCross;
            _lastLap = lapTime;
            _cur[TableN] = lapTime;
            Array.Copy(_cur, _lastT, TableN + 1);
            if (_bestLap <= 0 || lapTime < _bestLap)
            {
                _bestLap = lapTime; _hasBest = true;
                Array.Copy(_cur, _best, TableN + 1);
            }
            UpdateOptimal();
            if (newIdx >= Laps)
            {
                _playerFinished = true; _finT = 0;
                if (_playerFinishOrder == 0) _playerFinishOrder = ++_finishCounter;
                _phase = Phase.Finished;
            }
            _summaryDirty = true;
        }
        _lapTimer = Dt - tCross;
        _lapIdx = newIdx;
        _tabK = 0; _cur[0] = 0;
        _profile = _driver.BuildLap(_rng, Math.Max(newIdx, 0), _paceK);

        // Sarı bayrak: her 6 turda bir, turun %40'ında 15 s.
        if (newIdx > 0 && newIdx % 6 == 0) _yellowArmed = true;
        // Pist dışı: ~1/8 tur, rastgele bir viraj çıkışında.
        _offDone = true;
        if (_rng.NextDouble() < 0.125)
        {
            var c = _track.Corners[_rng.Next(_track.Corners.Count)];
            _offAt = Math.Min(c.EndIdx * _track.Ds, len - 60); _offDone = false;
        }
        Rank();
    }

    private void UpdateOptimal()
    {
        int[] b = [0, (int)(0.33 * TableN), (int)(0.66 * TableN), TableN];
        var cum = 0.0;
        for (var j = 0; j < 3; j++)
        {
            var d = _cur[b[j + 1]] - _cur[b[j]];
            if (d > 0 && d < _secBest[j]) _secBest[j] = d;
        }
        for (var j = 0; j < 3; j++)
        {
            var bd = _best[b[j + 1]] - _best[b[j]];
            var scale = bd > 0 ? _secBest[j] / bd : 1;
            for (var k = b[j]; k <= b[j + 1]; k++) _opt[k] = cum + (_best[k] - _best[b[j]]) * scale;
            cum += _secBest[j];
        }
        var aiBest = double.MaxValue;
        foreach (var c in _ai) if (c.Best > 0 && c.Best < aiBest) aiBest = c.Best;
        var sessBest = Math.Min(_bestLap, aiBest);
        var sc = _bestLap > 0 ? sessBest / _bestLap : 1;
        for (var k = 0; k <= TableN; k++) { _sessBest[k] = _best[k] * sc; _sessOpt[k] = _opt[k] * sc * 0.998; }
    }

    private void StepAi(double dt, double len, bool moving)
    {
        if (!moving) return;
        var ds = _track.Ds;
        foreach (var c in _ai)
        {
            var sLap = Mod(c.Dist, len);
            var idxF = sLap / ds;
            var i0 = Math.Min((int)idxF, _track.N - 1);
            var i1 = i0 + 1 == _track.N ? 0 : i0 + 1;
            var vT = Lerp(_driver.BaseV, i0, i1, idxF - i0) * c.K;
            vT = c.Pit.Apply(c.LapIdx == c.PitLap, c.Dist, sLap, len, c.LapIdx, vT, dt, 30);
            var vNew = Math.Max(0, Math.Min(vT, c.V + DemoDynamics.MaxAccel(c.V) * dt));
            c.Dist += 0.5 * (c.V + vNew) * dt;
            c.V = vNew;

            var ni = (int)Math.Floor(c.Dist / len);
            if (ni > c.LapIdx)
            {
                var over = c.Dist - ni * len;
                var tc = Math.Clamp(dt - over / Math.Max(c.V, 0.5), 0, dt);
                if (c.LapIdx >= 0)
                {
                    var lt = c.LapTimer + tc;
                    c.Last = lt;
                    if (c.Best <= 0 || lt < c.Best) { c.Best = lt; c.BestLap = ni; }
                    if (_rng.NextDouble() < 0.025) c.Incidents++;
                    if (ni >= Laps && !c.Finished)
                    {
                        c.Finished = true; c.FinishOrder = ++_finishCounter;
                        if (_phase == Phase.Racing) _phase = Phase.Finished;
                    }
                }
                c.LapTimer = dt - tc;
                c.LapIdx = ni;
                c.K = _driver.IdealLapTime / (c.BasePace + DemoDriver.Gauss(_rng) * 0.35);
            }
            else c.LapTimer += dt;
        }
    }

    private void UpdateFlagsState(double dt, double len)
    {
        if (_yellowT > 0) _yellowT -= dt;
        var pct = Mod(_dist, len) / len;
        if (_yellowArmed && pct > 0.4 && pct < 0.6 && _phase == Phase.Racing) { _yellowArmed = false; _yellowT = 15; }

        // Mavi bayrak: oyuncuyu bir tur geride bırakmak üzere olan bir araç 2 s arkasında.
        if (_frame % 3 == 0)
        {
            _blue = false;
            foreach (var c in _ai)
            {
                var d = c.Dist - _dist;
                var w = _track.Wrap(d);
                if (d > 0 && w < 0 && w > -2 * Math.Max(_v, 20)) { _blue = true; break; }
            }
        }
    }

    private int ComputeFlags()
    {
        switch (_phase)
        {
            case Phase.Parade:
                return FlagBits.StartReady | (_phaseT > ParadeSeconds - 2 ? FlagBits.StartSet : 0);
            case Phase.Finished:
                return FlagBits.Checkered;
        }
        var f = 0;
        if (_raceT < 10) f |= FlagBits.StartGo | FlagBits.Green;
        if (_yellowT > 0) f |= FlagBits.Yellow | FlagBits.Caution;
        if (_blue) f |= FlagBits.Blue;
        if (_lapIdx >= Laps - 1) f |= FlagBits.White;
        return f;
    }

    /// <summary>Yanımızdaki araçlar (±5 m): taraf, karşılaşma boyunca sabit.</summary>
    private void UpdateContact()
    {
        int left = 0, right = 0;
        foreach (var c in _ai)
        {
            var near = Math.Abs(_track.Wrap(c.Dist - _dist)) < 5 && !c.OnPitRoad && !_pit.OnRoad && _lapIdx >= 0 && c.LapIdx >= 0;
            if (near && !c.InRange) c.Side = _rng.Next(2) == 0 ? 2 : 3;
            c.InRange = near;
            if (!near) continue;
            if (c.Side == 2) left++; else right++;
        }
        _carLeftRight = left + right == 0 ? 1 : left > 0 && right > 0 ? 4 : left >= 2 ? 5 : right >= 2 ? 6 : left == 1 ? 2 : 3;
    }

    // ------------------------------------------------------------------ lastik, araçlar

    private void UpdateTires(double dt, double latG, double brake, double thr, double v)
    {
        var ds = v * dt;
        for (var c = 0; c < 4; c++)
        {
            var leftSide = c % 2 == 0;
            var front = c < 2;
            // Sola viraj (latG +) sağ lastikleri (dış) yükler.
            var load = Math.Clamp((leftSide ? -latG : latG) / 1.8, 0, 1.2);
            var mid = 76 + 17 * load + (front ? 6 * brake : 5 * thr) + 4 * Math.Clamp(v / DemoDynamics.VTop, 0, 1);
            var inner = mid + 4; var outer = mid - 3 + 6 * load;
            // L/M/R: sol lastiklerde iç kenar R, sağ lastiklerde L.
            var tl = leftSide ? outer : inner;
            var tr = leftSide ? inner : outer;
            _tireTemp[c * 3] = Smooth(_tireTemp[c * 3], tl, dt, 6);
            _tireTemp[c * 3 + 1] = Smooth(_tireTemp[c * 3 + 1], mid, dt, 6);
            _tireTemp[c * 3 + 2] = Smooth(_tireTemp[c * 3 + 2], tr, dt, 6);
            var rate = 0.15 / (Laps * _track.Length) * (0.7 + 0.6 * load) * (front ? 1.15 : 0.9);
            _tireWear[c] = Math.Max(0.5, _tireWear[c] - rate * ds);
        }
    }

    private TireSet BuildTires()
    {
        TireCorner Corner(int c)
        {
            var tl = _tireTemp[c * 3]; var tm = _tireTemp[c * 3 + 1]; var tr = _tireTemp[c * 3 + 2];
            var w = _tireWear[c];
            var avg = (tl + tm + tr) / 3;
            return new TireCorner(tl, tm, tr, w + 0.012, w, w - 0.012, 165 + 0.24 * (avg - 60), 165);
        }
        return new TireSet(Corner(0), Corner(1), Corner(2), Corner(3)) { IsLive = true };
    }

    private List<CarState> BuildCars(double len)
    {
        var cars = new List<CarState>(20);
        var pPct = Mod(_dist, len) / len;
        cars.Add(new CarState(0, "7", "Sen", "GT3", 0xFFDA59, _pos[0], _cpos[0], _lapIdx < 0 ? 0 : _lapIdx + 1, pPct,
            _pit.OnRoad, true, true, _lastLap, _bestLap)
        {
            EstTime = pPct * 105, F2Time = LeaderGap(_dist), Gear = _gear, Rpm = _rpm,
            TrackSurface = _pit.InStall ? 1 : _pit.OnRoad ? 2 : _offT > 0 ? 0 : 3,
            LapCompleted = Math.Clamp(_lapIdx, 0, Laps), ClassId = 4011, IRating = 2450, License = "B 3.12", LicenseColor = 0x00C702,
            TeamName = "Demo Takımı", TireCompound = 0, ClassEstLapTime = 105,
        });
        foreach (var c in _ai)
        {
            var pct = Mod(c.Dist, len) / len;
            var g = GearFor(c.V);
            cars.Add(new CarState(c.Idx, c.Number, c.Name, c.ClassName, c.ClassColor, _pos[c.Idx], _cpos[c.Idx],
                c.LapIdx < 0 ? 0 : Math.Min(c.LapIdx + 1, Laps), pct, c.OnPitRoad, true, false,
                c.Last, c.Best)
            {
                EstTime = pct * c.ClassEst, F2Time = LeaderGap(c.Dist), Gear = c.V < 0.5 ? 1 : g,
                Rpm = Math.Clamp(c.V * Ratio[g], 1000, 8000),
                TrackSurface = c.Pit.InStall ? 1 : c.OnPitRoad ? 2 : 3,
                LapCompleted = Math.Clamp(c.LapIdx, 0, Laps), ClassId = c.ClassId, IRating = c.IRating,
                License = c.License, LicenseColor = c.LicenseColor, TeamName = c.Team, TireCompound = 0, ClassEstLapTime = c.ClassEst,
            });
        }
        return cars;
    }

    private double LeaderGap(double dist)
    {
        if (_phase == Phase.Parade) return 0;
        var lead = _dist;
        foreach (var c in _ai) if (c.Dist > lead) lead = c.Dist;
        return Math.Max(0, (lead - dist) / _track.Length * 105);
    }
}
