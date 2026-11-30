namespace PitWall.Models;

public sealed record TelemetrySnapshot(
    double SpeedKph,
    double Rpm,
    int Gear,
    double Throttle,
    double Brake,
    double Clutch,
    double SteeringAngleDeg,
    double SteeringTorqueNm,
    double SteeringPctTorque,
    int Lap,
    double LapDistPct,
    double LapCurrentTime,
    double LapLastTime,
    double LapBestTime,
    double FuelLevelPct,
    double LatAccelG,
    double LongAccelG,
    bool IsOnTrack,
    double SessionTime,
    bool OnPitRoad = false,
    double Lat = 0,
    double Lon = 0,
    IReadOnlyList<CarState>? Cars = null);

public sealed record SessionSummary(string TrackName, string CarName);

/// <summary>Oturumdaki bir aracın anlık durumu. Konum yalnızca tur yüzdesi olarak bilinir.</summary>
public sealed record CarState(
    int CarIdx,
    string Number,
    string Name,
    string ClassName,
    int ClassColor,
    int Position,
    int ClassPosition,
    int Lap,
    double LapDistPct,
    bool OnPitRoad,
    bool OnTrack,
    bool IsPlayer,
    double LastLapTime,
    double BestLapTime);
