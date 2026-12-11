using PitWall.Models;

namespace PitWall.Services;

/// <summary>Telemetri kaynağı: gerçek iRacing (TelemetryService) ya da demo (DemoTelemetrySource). Olaylar kaynağın kendi thread'inde gelir.</summary>
public interface ITelemetrySource : IDisposable
{
    event Action? Connected;
    event Action? Disconnected;
    event Action<TelemetrySnapshot>? SnapshotReceived;
    event Action<SessionSummary>? SessionInfoReceived;
    bool IsConnected { get; }
    void Start();
    void Stop();
}
