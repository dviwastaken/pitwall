namespace PitWall.Models;

public sealed record LapSamplePoint(
    double LapDistPct,
    double SpeedKph,
    double Throttle,
    double Brake,
    double Rpm,
    int Gear,
    double SteeringAngleDeg,
    double ElapsedSeconds = 0,
    double Lat = 0,
    double Lon = 0)
{
    public bool HasPosition => Lat != 0 || Lon != 0;
}

public sealed record LapListItem(
    int LapId,
    string TrackName,
    string CarName,
    int LapNumber,
    double LapTimeSeconds,
    DateTime RecordedAtUtc,
    bool IsBest = false)
{
    public string BestMark => IsBest ? "★" : "";
}
