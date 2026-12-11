using System.Globalization;
using System.Text.RegularExpressions;
using IRSDKSharper;
using PitWall.Models;

namespace PitWall.Services;

public sealed class TelemetryService : ITelemetrySource
{
    private readonly IRacingSdk _sdk;
    private volatile IReadOnlyList<DriverInfo> _drivers = [];
    private IRacingSdkSessionInfo? _info;
    private int _publishedSessionNum = int.MinValue;
    private int _tick;

    // Lastik sıcaklıkları değişiyorsa değerler canlıdır (iRacing çoğunu yalnızca pitte günceller).
    private double _lastTireTempSum;
    private bool _tiresLive;

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<TelemetrySnapshot>? SnapshotReceived;
    public event Action<SessionSummary>? SessionInfoReceived;

    public bool IsConnected => _sdk.IsConnected;

    public TelemetryService()
    {
        _sdk = new IRacingSdk
        {
            // Tam 60Hz sim hızı
            UpdateInterval = 1,
        };

        _sdk.OnConnected += () =>
        {
            _publishedSessionNum = int.MinValue;
            _tiresLive = false;
            Connected?.Invoke();
        };
        _sdk.OnDisconnected += () => Disconnected?.Invoke();
        _sdk.OnSessionInfo += HandleSessionInfo;
        _sdk.OnTelemetryData += HandleTelemetryData;
    }

    public void Start() => _sdk.Start();

    public void Stop() => _sdk.Stop();

    // ---------- Ayrıştırma yardımcıları (birim testli) ----------

    private static readonly Regex NumberRegex = new(@"^\s*(-?[0-9]+(?:[.,][0-9]+)?)\s*([a-zA-Z]*)", RegexOptions.Compiled);

    private static bool TryNumber(string? text, out double value, out string unit)
    {
        value = 0; unit = "";
        var m = NumberRegex.Match(text ?? "");
        if (!m.Success) return false;
        value = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        unit = m.Groups[2].Value.ToLowerInvariant();
        return true;
    }

    /// <summary>"5.89 km" ya da "3.66 mi" biçimindeki pist uzunluğunu metreye çevirir; okunamazsa 0.</summary>
    public static double ParseTrackLength(string? text)
    {
        if (!TryNumber(text, out var v, out var unit)) return 0;
        return unit switch { "mi" => v * 1609.344, "m" => v, _ => v * 1000 };
    }

    /// <summary>"0xFFDA59" gibi sınıf rengini RGB int'e çevirir; olmazsa gri.</summary>
    public static int ParseColor(string? hex)
    {
        var t = (hex ?? "").Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        else if (t.StartsWith('#')) t = t[1..];
        return int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v & 0xFFFFFF : 0x9A9A94;
    }

    /// <summary>"60.00 kph" ya da "37.28 mph" pit hız sınırını km/s'e çevirir; okunamazsa 0.</summary>
    public static double ParsePitSpeedKph(string? text)
    {
        if (!TryNumber(text, out var v, out var unit)) return 0;
        return unit == "mph" ? v * 1.609344 : v;
    }

    /// <summary>"1800.0000 sec" → 1800; "unlimited" ya da okunamayan → -1.</summary>
    public static double ParseSeconds(string? text)
    {
        if (!TryNumber(text, out var v, out var unit)) return -1;
        return unit switch { "min" => v * 60, "hr" => v * 3600, _ => v };
    }

    /// <summary>"30", "30 laps" → 30; "unlimited" ya da okunamayan → -1.</summary>
    public static int ParseLimit(string? text) => TryNumber(text, out var v, out _) ? (int)Math.Round(v) : -1;

    /// <summary>"20 C" / "68 F" gibi sıcaklık metnini °C'ye çevirir; okunamazsa 0.</summary>
    public static double ParseTempC(string? text)
    {
        if (!TryNumber(text, out var v, out var unit)) return 0;
        return unit == "f" ? (v - 32) * 5 / 9 : v;
    }

    // ---------- Oturum bilgisi ----------

    private void HandleSessionInfo()
    {
        var info = _sdk.Data.SessionInfo;
        if (info?.WeekendInfo == null) return;
        _info = info;
        Publish(info, ReadSessionNum(info));
    }

    private int ReadSessionNum(IRacingSdkSessionInfo info)
    {
        var data = _sdk.Data;
        if (data.TelemetryDataProperties != null && data.TelemetryDataProperties.TryGetValue("SessionNum", out var d))
        {
            try { return data.GetInt(d, 0); } catch (Exception) { /* kare henüz okunamıyor */ }
        }
        return info.SessionInfo?.CurrentSessionNum ?? 0;
    }

    private void Publish(IRacingSdkSessionInfo info, int sessionNum)
    {
        _publishedSessionNum = sessionNum;
        var summary = BuildSummary(info, sessionNum);
        _drivers = summary.Drivers;
        SessionInfoReceived?.Invoke(summary);
    }

    private static SessionSummary BuildSummary(IRacingSdkSessionInfo info, int sessionNum)
    {
        var weekend = info.WeekendInfo!;
        var di = info.DriverInfo;
        var playerIdx = di?.DriverCarIdx ?? -1;
        var all = di?.Drivers ?? [];
        var player = all.Find(d => d.CarIdx == playerIdx);

        var drivers = all
            .Where(d => d.CarIsPaceCar == 0 && d.IsSpectator == 0)
            .Select(d => new DriverInfo(d.CarIdx, d.CarNumber ?? "", d.UserName ?? "", d.CarClassShortName ?? "",
                ParseColor(d.CarClassColor), d.CarIdx == playerIdx)
            {
                ClassId = d.CarClassID,
                IRating = d.IRating,
                License = d.LicString ?? "",
                LicenseColor = ParseColor(d.LicColor),
                TeamName = d.TeamName ?? "",
                CarName = d.CarScreenName ?? "",
                ClassEstLapTime = d.CarClassEstLapTime,
                IsSpectator = false,
                IsPaceCar = false,
            })
            .ToList();

        var session = info.SessionInfo?.Sessions?.Find(s => s.SessionNum == sessionNum);

        var results = new List<SessionResult>();
        foreach (var r in session?.ResultsPositions ?? [])
        {
            results.Add(new SessionResult(r.CarIdx, r.Position, r.ClassPosition + 1, r.LapsComplete,
                r.FastestTime, r.LastTime, r.Incidents)
            {
                ReasonOut = r.ReasonOutStr ?? "",
                LapsLed = r.LapsLed,
                FastestLap = r.FastestLap,
            });
        }

        var grid = new Dictionary<int, int>();
        var qp = session?.QualifyPositions;
        if (qp is { Count: > 0 })
        {
            foreach (var q in qp) grid[q.CarIdx] = q.Position + 1;
        }
        else
        {
            foreach (var q in info.QualifyResultsInfo?.Results ?? []) grid[q.CarIdx] = q.Position + 1;
        }

        var opts = weekend.WeekendOptions;
        var fuelMax = (di?.DriverCarFuelMaxLtr ?? 0) * (di?.DriverCarMaxFuelPct ?? 1);

        return new SessionSummary(
            weekend.TrackDisplayName ?? "Bilinmeyen Pist",
            player?.CarScreenName ?? "Bilinmeyen Araç",
            ParseTrackLength(weekend.TrackLength))
        {
            SubSessionId = weekend.SubSessionID,
            SessionNum = sessionNum,
            SessionType = session?.SessionType ?? "",
            SessionName = session?.SessionName ?? "",
            SessionLaps = ParseLimit(session?.SessionLaps),
            SessionTimeSeconds = ParseSeconds(session?.SessionTime),
            TrackConfig = weekend.TrackConfigName ?? "",
            TrackCity = weekend.TrackCity ?? "",
            TrackCountry = weekend.TrackCountry ?? "",
            PitSpeedLimitKph = ParsePitSpeedKph(weekend.TrackPitSpeedLimit),
            FuelMaxL = fuelMax,
            FuelKgPerL = di is { DriverCarFuelKgPerLtr: > 0 } ? di.DriverCarFuelKgPerLtr : 0.75,
            ShiftRpmFirst = di?.DriverCarSLFirstRPM ?? 0,
            ShiftRpmShift = di?.DriverCarSLShiftRPM ?? 0,
            ShiftRpmLast = di?.DriverCarSLLastRPM ?? 0,
            ShiftRpmBlink = di?.DriverCarSLBlinkRPM ?? 0,
            RedlineRpm = di?.DriverCarRedLine ?? 0,
            IdleRpm = di?.DriverCarIdleRPM ?? 0,
            CarEstLapTime = di?.DriverCarEstLapTime ?? 0,
            IncidentLimit = ParseLimit(opts?.IncidentLimit),
            FastRepairsLimit = ParseLimit(opts?.FastRepairsLimit),
            PlayerCarIdx = playerIdx,
            Drivers = drivers,
            SectorStarts = (info.SplitTimeInfo?.Sectors ?? []).Select(s => (double)s.SectorStartPct).ToList(),
            Results = results,
            GridPositions = grid,
        };
    }

    // ---------- Telemetri ----------

    /// <summary>
    /// Değişkenleri datum üzerinden okur (ada göre arama + istisna yok). Eksik değişken → varsayılan.
    /// Sözlük her karede SDK'dan alınır; bağlantı/değişken kümesi değişince SDK onu yeniler.
    /// </summary>
    private readonly struct Vars(IRacingSdkData data, Dictionary<string, IRacingSdkDatum> props)
    {
        public bool Has(string name) => props.ContainsKey(name);

        public double Num(string name, int index = 0, double def = 0)
        {
            if (!props.TryGetValue(name, out var d) || index < 0 || index >= Math.Max(1, d.Count)) return def;
            return d.VarType switch
            {
                IRacingSdkEnum.VarType.Float => data.GetFloat(d, index),
                IRacingSdkEnum.VarType.Double => data.GetDouble(d, index),
                IRacingSdkEnum.VarType.Int => data.GetInt(d, index),
                IRacingSdkEnum.VarType.BitField => data.GetBitField(d, index),
                IRacingSdkEnum.VarType.Bool => data.GetBool(d, index) ? 1 : 0,
                _ => def,
            };
        }

        public int Int(string name, int index = 0, int def = 0)
        {
            if (!props.TryGetValue(name, out var d) || index < 0 || index >= Math.Max(1, d.Count)) return def;
            return d.VarType switch
            {
                IRacingSdkEnum.VarType.Int => data.GetInt(d, index),
                IRacingSdkEnum.VarType.BitField => unchecked((int)data.GetBitField(d, index)),
                IRacingSdkEnum.VarType.Bool => data.GetBool(d, index) ? 1 : 0,
                IRacingSdkEnum.VarType.Float => (int)data.GetFloat(d, index),
                IRacingSdkEnum.VarType.Double => (int)data.GetDouble(d, index),
                _ => def,
            };
        }

        public bool Bool(string name, int index = 0) => Num(name, index) != 0;
    }

    private void HandleTelemetryData()
    {
        var data = _sdk.Data;
        var props = data.TelemetryDataProperties;
        if (props == null || props.Count == 0) return;
        var v = new Vars(data, props);

        // Oturum numarası değişti (ör. antrenman → yarış) ama YAML henüz aynıysa özeti yeniden yayınla.
        var sessionNum = v.Int("SessionNum");
        if (_info != null && sessionNum != _publishedSessionNum) Publish(_info, sessionNum);

        var onTrack = v.Bool("IsOnTrack");
        var tires = ReadTires(v, onTrack);
        var humidity = v.Num("RelativeHumidity");

        var snapshot = new TelemetrySnapshot(
            SpeedKph: v.Num("Speed") * 3.6,
            Rpm: v.Num("RPM"),
            Gear: v.Int("Gear"),
            Throttle: v.Num("Throttle"),
            Brake: v.Num("Brake"),
            Clutch: v.Num("Clutch"),
            SteeringAngleDeg: v.Num("SteeringWheelAngle") * (180.0 / Math.PI),
            SteeringTorqueNm: v.Num("SteeringWheelTorque"),
            SteeringPctTorque: v.Num("SteeringWheelPctTorque"),
            Lap: v.Int("Lap"),
            LapDistPct: v.Num("LapDistPct"),
            LapCurrentTime: v.Num("LapCurrentLapTime"),
            LapLastTime: v.Num("LapLastLapTime"),
            LapBestTime: v.Num("LapBestLapTime"),
            FuelLevelPct: v.Num("FuelLevelPct"),
            LatAccelG: v.Num("LatAccel") / 9.80665,
            LongAccelG: v.Num("LongAccel") / 9.80665,
            IsOnTrack: onTrack,
            SessionTime: v.Num("SessionTime"),
            OnPitRoad: v.Bool("OnPitRoad"),
            Lat: v.Num("Lat"),
            Lon: v.Num("Lon"),
            Cars: (_tick++ % 3 == 0) ? ReadCars(v) : null)
        {
            FuelLevelL = v.Num("FuelLevel"),
            FuelUsePerHourKg = v.Num("FuelUsePerHour"),
            WaterTempC = v.Num("WaterTemp"),
            OilTempC = v.Num("OilTemp"),
            OilPressBar = v.Num("OilPress"),
            FuelPressBar = v.Num("FuelPress"),
            Voltage = v.Num("Voltage"),
            EngineWarnings = v.Int("EngineWarnings"),
            BrakeBias = v.Num("dcBrakeBias"),
            TractionControl = v.Num("dcTractionControl"),
            AbsSetting = v.Num("dcABS"),
            AbsActive = v.Bool("BrakeABSactive"),
            SteeringMaxForceNm = v.Num("SteeringWheelMaxForceNm"),
            DrsStatus = v.Int("DRS_Status"),
            PushToPassCount = v.Int("P2P_Count", def: -1),
            PushToPassActive = v.Bool("P2P_Status"),

            SessionNum = sessionNum,
            SessionState = v.Int("SessionState"),
            SessionFlags = v.Int("SessionFlags"),
            SessionTimeRemain = v.Num("SessionTimeRemain", def: -1),
            SessionLapsRemain = v.Int("SessionLapsRemainEx", def: 32767),
            SessionLapsTotal = v.Int("SessionLapsTotal", def: 32767),
            SessionTimeTotal = v.Num("SessionTimeTotal", def: -1),
            SessionTimeOfDay = v.Num("SessionTimeOfDay"),
            LapCompleted = v.Int("LapCompleted"),
            PlayerPosition = v.Int("PlayerCarPosition"),
            PlayerClassPosition = v.Int("PlayerCarClassPosition"),
            Incidents = v.Int("PlayerCarMyIncidentCount"),
            TeamIncidents = v.Int("PlayerCarTeamIncidentCount"),
            PlayerTrackSurface = v.Int("PlayerTrackSurface", def: 3),
            PlayerTrackSurfaceMaterial = v.Int("PlayerTrackSurfaceMaterial"),
            CarLeftRight = v.Int("CarLeftRight"),
            InPitStall = v.Bool("PlayerCarInPitStall"),
            PitstopActive = v.Bool("PitstopActive"),
            PitServiceFlags = v.Int("PitSvFlags"),
            PitServiceFuelL = v.Num("PitSvFuel"),
            PitRepairLeftS = v.Num("PitRepairLeft"),
            PitOptRepairLeftS = v.Num("PitOptRepairLeft"),
            FastRepairAvailable = v.Int("FastRepairAvailable"),
            FastRepairUsed = v.Int("FastRepairUsed"),
            IsReplayPlaying = v.Bool("IsReplayPlaying"),
            IsInGarage = v.Bool("IsInGarage"),
            CamCarIdx = v.Int("CamCarIdx", def: -1),
            RadioTransmitCarIdx = v.Int("RadioTransmitCarIdx", def: -1),
            DisplayUnits = v.Int("DisplayUnits", def: 1),

            DeltaToBest = v.Num("LapDeltaToBestLap"),
            DeltaToBestOk = v.Bool("LapDeltaToBestLap_OK"),
            DeltaToOptimal = v.Num("LapDeltaToOptimalLap"),
            DeltaToOptimalOk = v.Bool("LapDeltaToOptimalLap_OK"),
            DeltaToSessionBest = v.Num("LapDeltaToSessionBestLap"),
            DeltaToSessionBestOk = v.Bool("LapDeltaToSessionBestLap_OK"),
            DeltaToSessionOptimal = v.Num("LapDeltaToSessionOptimalLap"),
            DeltaToSessionOptimalOk = v.Bool("LapDeltaToSessionOptimalLap_OK"),
            // iRacing'in kendi yazım hatası: "Lastl".
            DeltaToSessionLast = v.Num("LapDeltaToSessionLastlLap"),
            DeltaToSessionLastOk = v.Bool("LapDeltaToSessionLastlLap_OK"),

            AirTempC = v.Num("AirTemp"),
            TrackTempC = v.Has("TrackTempCrew") ? v.Num("TrackTempCrew") : v.Num("TrackTemp"),
            RelativeHumidity = humidity > 1 ? humidity / 100 : humidity,
            WindVelMs = v.Num("WindVel"),
            WindDirRad = v.Num("WindDir"),
            FogLevel = v.Num("FogLevel"),
            Precipitation = v.Num("Precipitation"),
            TrackWetness = v.Int("TrackWetness"),
            Skies = v.Int("Skies"),
            DeclaredWet = v.Bool("WeatherDeclaredWet"),

            VertAccelG = v.Num("VertAccel") / 9.80665,
            YawRate = v.Num("YawRate"),
            YawNorthRad = v.Num("YawNorth"),
            PitchRad = v.Num("Pitch"),
            RollRad = v.Num("Roll"),

            Tires = tires,

            FrameRate = v.Num("FrameRate"),
            CpuUsage = Fraction(v.Num("CpuUsageFG")),
            GpuUsage = Fraction(v.Num("GpuUsage")),
            ChanLatency = v.Num("ChanLatency"),
            ChanQuality = v.Num("ChanQuality"),
        };

        SnapshotReceived?.Invoke(snapshot);
    }

    private static double Fraction(double x) => x > 1 ? x / 100 : x;

    private static readonly string[] TirePrefixes = ["LF", "RF", "LR", "RR"];

    private TireSet? ReadTires(in Vars v, bool onTrack)
    {
        if (!v.Has("LFtempCL") && !v.Has("LFwearL")) return null;

        var corners = new TireCorner[4];
        double tempSum = 0;
        for (var i = 0; i < 4; i++)
        {
            var p = TirePrefixes[i];
            var tl = v.Num(p + "tempCL"); var tm = v.Num(p + "tempCM"); var tr = v.Num(p + "tempCR");
            tempSum += tl + tm + tr;
            corners[i] = new TireCorner(tl, tm, tr,
                v.Num(p + "wearL", def: 1), v.Num(p + "wearM", def: 1), v.Num(p + "wearR", def: 1),
                v.Num(p + "pressure"), v.Num(p + "coldPressure"));
        }

        if (!onTrack) _tiresLive = false;
        else if (Math.Abs(tempSum - _lastTireTempSum) > 1e-6) _tiresLive = true;
        _lastTireTempSum = tempSum;

        return new TireSet(corners[0], corners[1], corners[2], corners[3]) { IsLive = _tiresLive };
    }

    /// <summary>Tüm araçların konum/sıralama dizileri (CarIdx...). 20 Hz yeterli, her 3. karede okunur.</summary>
    private List<CarState> ReadCars(in Vars v)
    {
        var drivers = _drivers;
        var cars = new List<CarState>(drivers.Count);
        foreach (var d in drivers)
        {
            var idx = d.CarIdx;
            var surface = v.Int("CarIdxTrackSurface", idx);
            var pct = v.Num("CarIdxLapDistPct", idx);
            if (surface < 0 || pct < 0) continue; // dünyada değil

            cars.Add(new CarState(
                idx, d.Number, d.Name, d.ClassName, d.ClassColor,
                v.Int("CarIdxPosition", idx),
                v.Int("CarIdxClassPosition", idx),
                v.Int("CarIdxLap", idx),
                pct,
                v.Bool("CarIdxOnPitRoad", idx),
                true,
                d.IsPlayer,
                v.Num("CarIdxLastLapTime", idx),
                v.Num("CarIdxBestLapTime", idx))
            {
                EstTime = v.Num("CarIdxEstTime", idx),
                F2Time = v.Num("CarIdxF2Time", idx),
                Gear = v.Int("CarIdxGear", idx),
                Rpm = v.Num("CarIdxRPM", idx),
                TrackSurface = surface,
                LapCompleted = v.Int("CarIdxLapCompleted", idx),
                ClassId = d.ClassId,
                IRating = d.IRating,
                License = d.License,
                LicenseColor = d.LicenseColor,
                TeamName = d.TeamName,
                TireCompound = v.Int("CarIdxTireCompound", idx, -1),
                SessionFlags = v.Int("CarIdxSessionFlags", idx),
                P2PCount = v.Int("CarIdxP2P_Count", idx, -1),
                FastRepairsUsed = v.Int("CarIdxFastRepairsUsed", idx),
                ClassEstLapTime = d.ClassEstLapTime,
            });
        }
        return cars;
    }

    public void Dispose() => _sdk.Stop();
}
