using IRSDKSharper;
using PitWall.Models;

namespace PitWall.Services;

public sealed class TelemetryService : IDisposable
{
    private readonly IRacingSdk _sdk;
    private volatile List<DriverEntry> _drivers = [];
    private int _tick;

    private sealed record DriverEntry(int CarIdx, string Number, string Name, string ClassName, int ClassColor, bool IsPlayer);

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

        _sdk.OnConnected += () => Connected?.Invoke();
        _sdk.OnDisconnected += () => Disconnected?.Invoke();
        _sdk.OnSessionInfo += HandleSessionInfo;
        _sdk.OnTelemetryData += HandleTelemetryData;
    }

    public void Start() => _sdk.Start();

    public void Stop() => _sdk.Stop();

    private void HandleSessionInfo()
    {
        var sessionInfo = _sdk.Data.SessionInfo;
        if (sessionInfo?.WeekendInfo == null) return;

        var trackName = sessionInfo.WeekendInfo.TrackDisplayName ?? "Bilinmeyen Pist";
        var carName = "Bilinmeyen Araç";

        var driverCarIdx = sessionInfo.DriverInfo?.DriverCarIdx;
        var driver = sessionInfo.DriverInfo?.Drivers?.Find(d => d.CarIdx == driverCarIdx);
        if (driver?.CarScreenName != null) carName = driver.CarScreenName;

        _drivers = (sessionInfo.DriverInfo?.Drivers ?? [])
            .Where(d => d.CarIsPaceCar == 0 && d.IsSpectator == 0)
            .Select(d => new DriverEntry(d.CarIdx, d.CarNumber ?? "", d.UserName ?? "", d.CarClassShortName ?? "",
                ParseColor(d.CarClassColor), d.CarIdx == driverCarIdx))
            .ToList();

        SessionInfoReceived?.Invoke(new SessionSummary(trackName, carName));
    }

    /// <summary>"0xFFDA59" gibi sınıf rengini RGB int'e çevirir; olmazsa gri.</summary>
    public static int ParseColor(string? hex)
    {
        var t = (hex ?? "").Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        else if (t.StartsWith('#')) t = t[1..];
        return int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v & 0xFFFFFF : 0x9A9A94;
    }

    private void HandleTelemetryData()
    {
        var data = _sdk.Data;

        var snapshot = new TelemetrySnapshot(
            SpeedKph: SafeGetFloat(data, "Speed") * 3.6,
            Rpm: SafeGetFloat(data, "RPM"),
            Gear: SafeGetInt(data, "Gear"),
            Throttle: SafeGetFloat(data, "Throttle"),
            Brake: SafeGetFloat(data, "Brake"),
            Clutch: SafeGetFloat(data, "Clutch"),
            SteeringAngleDeg: SafeGetFloat(data, "SteeringWheelAngle") * (180.0 / Math.PI),
            SteeringTorqueNm: SafeGetFloat(data, "SteeringWheelTorque"),
            SteeringPctTorque: SafeGetFloat(data, "SteeringWheelPctTorque"),
            Lap: SafeGetInt(data, "Lap"),
            LapDistPct: SafeGetFloat(data, "LapDistPct"),
            LapCurrentTime: SafeGetFloat(data, "LapCurrentLapTime"),
            LapLastTime: SafeGetFloat(data, "LapLastLapTime"),
            LapBestTime: SafeGetFloat(data, "LapBestLapTime"),
            FuelLevelPct: SafeGetFloat(data, "FuelLevelPct"),
            LatAccelG: SafeGetFloat(data, "LatAccel") / 9.80665,
            LongAccelG: SafeGetFloat(data, "LongAccel") / 9.80665,
            IsOnTrack: SafeGetBool(data, "IsOnTrack"),
            SessionTime: SafeGetDouble(data, "SessionTime"),
            OnPitRoad: SafeGetBool(data, "OnPitRoad"),
            Lat: SafeGetDouble(data, "Lat"),
            Lon: SafeGetDouble(data, "Lon"),
            Cars: (_tick++ % 3 == 0) ? ReadCars(data) : null);

        SnapshotReceived?.Invoke(snapshot);
    }

    /// <summary>Tüm araçların konum/sıralama dizileri (CarIdx...). 20 Hz yeterli, her 3. karede okunur.</summary>
    private List<CarState> ReadCars(IRacingSdkData data)
    {
        var drivers = _drivers;
        var cars = new List<CarState>(drivers.Count);
        foreach (var d in drivers)
        {
            var surface = SafeGetInt(data, "CarIdxTrackSurface", d.CarIdx);
            var pct = SafeGetFloat(data, "CarIdxLapDistPct", d.CarIdx);
            if (surface < 0 || pct < 0) continue; // dünyada değil

            cars.Add(new CarState(
                d.CarIdx, d.Number, d.Name, d.ClassName, d.ClassColor,
                SafeGetInt(data, "CarIdxPosition", d.CarIdx),
                SafeGetInt(data, "CarIdxClassPosition", d.CarIdx),
                SafeGetInt(data, "CarIdxLap", d.CarIdx),
                pct,
                SafeGetBool(data, "CarIdxOnPitRoad", d.CarIdx),
                true,
                d.IsPlayer,
                SafeGetFloat(data, "CarIdxLastLapTime", d.CarIdx),
                SafeGetFloat(data, "CarIdxBestLapTime", d.CarIdx)));
        }
        return cars;
    }

    // The telemetry variable set can vary slightly by car/session (and across SDK updates),
    // so a single unknown name must not take down the whole polling loop.
    private static float SafeGetFloat(IRacingSdkData data, string name)
    {
        try { return data.GetFloat(name); } catch { return 0f; }
    }

    private static float SafeGetFloat(IRacingSdkData data, string name, int index)
    {
        try { return data.GetFloat(name, index); } catch { return 0f; }
    }

    private static int SafeGetInt(IRacingSdkData data, string name, int index)
    {
        try { return data.GetInt(name, index); } catch { return 0; }
    }

    private static bool SafeGetBool(IRacingSdkData data, string name, int index)
    {
        try { return data.GetBool(name, index); } catch { return false; }
    }

    private static int SafeGetInt(IRacingSdkData data, string name)
    {
        try { return data.GetInt(name); } catch { return 0; }
    }

    private static bool SafeGetBool(IRacingSdkData data, string name)
    {
        try { return data.GetBool(name); } catch { return false; }
    }

    private static double SafeGetDouble(IRacingSdkData data, string name)
    {
        try { return data.GetDouble(name); } catch { return 0; }
    }

    public void Dispose() => _sdk.Stop();
}
