using System.IO;
using Microsoft.Data.Sqlite;
using PitWall.Models;
using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public sealed class TempDb : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pitwall-test-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { Path, Path + "-wal", Path + "-shm", Path + "-journal" })
        {
            try { File.Delete(f); } catch (IOException) { }
        }
    }
}

public class LapRecorderTests
{
    private static TelemetrySnapshot Snap(int lap, double pct, double time, double lastTime = 0, bool onTrack = true) =>
        new(100, 5000, 3, 1, 0, 0, 0, 0, 0, lap, pct, time, lastTime, 0, 50, 0, 0, onTrack, 0);

    private static void DriveLap(LapRecorder rec, int lap, double lapTime, double from = 0, double to = 1.0)
    {
        for (var pct = from; pct <= to + 1e-9; pct += 0.005)
            rec.OnSnapshot(Snap(lap, pct, pct * lapTime));
    }

    private static (LapRecorder Rec, LapDatabaseService Db, List<LapListItem> Saved) Setup(TempDb tmp)
    {
        var db = new LapDatabaseService(tmp.Path);
        var rec = new LapRecorder(db);
        var saved = new List<LapListItem>();
        rec.LapSaved += saved.Add;
        rec.OnSessionInfo(new SessionSummary("Spa", "GT3"));
        return (rec, db, saved);
    }

    [Fact]
    public void CompleteLap_IsSavedWithTiming()
    {
        using var tmp = new TempDb();
        var (rec, db, saved) = Setup(tmp);

        DriveLap(rec, 1, 90);
        rec.OnSnapshot(Snap(2, 0.001, 0.1, lastTime: 90));

        var lap = Assert.Single(saved);
        Assert.Equal(90, lap.LapTimeSeconds);
        var samples = db.GetLapSamples(lap.LapId);
        Assert.True(LapMath.HasTiming(samples));
    }

    [Fact]
    public void PartialLap_StartedMidLap_IsDiscarded()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        DriveLap(rec, 1, 90, from: 0.4);
        rec.OnSnapshot(Snap(2, 0.001, 0.1, lastTime: 90));

        Assert.Empty(saved);
    }

    [Fact]
    public void PitEntry_MakesLapDirty()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        DriveLap(rec, 1, 90, to: 0.5);
        rec.OnSnapshot(Snap(1, 0.5, 45, onTrack: false));
        DriveLap(rec, 1, 90, from: 0.5);
        rec.OnSnapshot(Snap(2, 0.001, 0.1, lastTime: 90));

        Assert.Empty(saved);
    }

    [Fact]
    public void PitRoad_MakesLapDirty()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        DriveLap(rec, 1, 90, to: 0.5);
        rec.OnSnapshot(Snap(1, 0.5, 45) with { OnPitRoad = true });
        DriveLap(rec, 1, 90, from: 0.5);
        rec.OnSnapshot(Snap(2, 0.001, 0.1, lastTime: 90));

        Assert.Empty(saved);
    }

    [Fact]
    public void SavedLap_EndsAtZeroAndFullLapTime()
    {
        using var tmp = new TempDb();
        var (rec, db, saved) = Setup(tmp);

        DriveLap(rec, 1, 90, from: 0.02, to: 0.98);
        rec.OnSnapshot(Snap(2, 0.001, 0.1, lastTime: 90));

        var samples = db.GetLapSamples(Assert.Single(saved).LapId);
        Assert.Equal(0, samples[0].LapDistPct);
        Assert.Equal(0, samples[0].ElapsedSeconds);
        Assert.Equal(1, samples[^1].LapDistPct);
        Assert.Equal(90, samples[^1].ElapsedSeconds, 6);
    }

    [Fact]
    public void BigGap_MakesLapDirty()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        DriveLap(rec, 1, 90, to: 0.3);
        DriveLap(rec, 1, 90, from: 0.6);
        rec.OnSnapshot(Snap(2, 0.001, 0.1, lastTime: 90));

        Assert.Empty(saved);
    }

    [Fact]
    public void NextLapStillRecorded_AfterDiscardedLap()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        DriveLap(rec, 1, 90, from: 0.4);
        DriveLap(rec, 2, 88);
        rec.OnSnapshot(Snap(3, 0.001, 0.1, lastTime: 88));

        var lap = Assert.Single(saved);
        Assert.Equal(88, lap.LapTimeSeconds);
    }
}

public class LapDatabaseTests
{
    private static List<LapSamplePoint> Samples(double lapTime) =>
        Enumerable.Range(0, 50).Select(i => new LapSamplePoint(i / 49.0, 100, 1, 0, 5000, 3, 0, lapTime * i / 49.0)).ToList();

    [Fact]
    public void SaveAndLoad_RoundTripsElapsed()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var s = db.CreateSession("Spa", "GT3");
        var id = db.SaveLap(s, 1, 90, Samples(90));

        var loaded = db.GetLapSamples(id);
        Assert.Equal(50, loaded.Count);
        Assert.Equal(90, loaded[^1].ElapsedSeconds, 6);
    }

    [Fact]
    public void GetLaps_MarksFastestPerTrackAndCar()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var s1 = db.CreateSession("Spa", "GT3");
        var s2 = db.CreateSession("Monza", "GT3");
        db.SaveLap(s1, 1, 92, Samples(92));
        db.SaveLap(s1, 2, 90, Samples(90));
        db.SaveLap(s2, 1, 80, Samples(80));

        var laps = db.GetLaps();
        Assert.Equal(2, laps.Count(l => l.IsBest));
        Assert.True(laps.Single(l => l.TrackName == "Spa" && l.LapNumber == 2).IsBest);
        Assert.False(laps.Single(l => l.TrackName == "Spa" && l.LapNumber == 1).IsBest);
        Assert.True(laps.Single(l => l.TrackName == "Monza").IsBest);
    }

    [Fact]
    public void GetBestLapSamples_ReturnsFastest_OrNullWhenNone()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        Assert.Null(db.GetBestLapSamples("Spa", "GT3"));

        var s = db.CreateSession("Spa", "GT3");
        db.SaveLap(s, 1, 92, Samples(92));
        db.SaveLap(s, 2, 90, Samples(90));

        var best = db.GetBestLapSamples("Spa", "GT3");
        Assert.NotNull(best);
        Assert.Equal(90, best![^1].ElapsedSeconds, 6);
    }

    [Fact]
    public void DeleteLap_RemovesLapAndSamples()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var s = db.CreateSession("Spa", "GT3");
        var a = db.SaveLap(s, 1, 92, Samples(92));
        var b = db.SaveLap(s, 2, 90, Samples(90));

        db.DeleteLap(a);

        Assert.Equal([b], db.GetLaps().Select(l => l.LapId).ToArray());
        Assert.Empty(db.GetLapSamples(a));
        Assert.NotEmpty(db.GetLapSamples(b));
    }

    [Fact]
    public void OldSchema_IsMigrated_AndLegacySamplesHaveNoTiming()
    {
        using var tmp = new TempDb();
        using (var c = new SqliteConnection($"Data Source={tmp.Path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Sessions (Id INTEGER PRIMARY KEY AUTOINCREMENT, TrackName TEXT NOT NULL, CarName TEXT NOT NULL, StartedAtUtc TEXT NOT NULL);
                CREATE TABLE Laps (Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, LapNumber INTEGER NOT NULL, LapTimeSeconds REAL NOT NULL, RecordedAtUtc TEXT NOT NULL);
                CREATE TABLE LapSamples (Id INTEGER PRIMARY KEY AUTOINCREMENT, LapId INTEGER NOT NULL, LapDistPct REAL NOT NULL, SpeedKph REAL NOT NULL, Throttle REAL NOT NULL, Brake REAL NOT NULL, Rpm REAL NOT NULL, Gear INTEGER NOT NULL, SteeringAngleDeg REAL NOT NULL);
                INSERT INTO Sessions VALUES (1,'Spa','GT3','2026-01-01T00:00:00Z');
                INSERT INTO Laps VALUES (1,1,1,90,'2026-01-01T00:00:00Z');
                INSERT INTO LapSamples (LapId,LapDistPct,SpeedKph,Throttle,Brake,Rpm,Gear,SteeringAngleDeg) VALUES (1,0,100,1,0,5000,3,0),(1,1,120,1,0,6000,4,0);
                """;
            cmd.ExecuteNonQuery();
        }

        var db = new LapDatabaseService(tmp.Path);
        var samples = db.GetLapSamples(1);

        Assert.Equal(2, samples.Count);
        Assert.False(LapMath.HasTiming(samples));
        Assert.False(samples[0].HasPosition);
        Assert.Single(db.GetLaps());
    }
}

public class LapRecorderDelayedTimeTests
{
    private static TelemetrySnapshot Snap(int lap, double pct, double cur, double sessionTime, double lastTime = 0) =>
        new(100, 5000, 3, 1, 0, 0, 0, 0, 0, lap, pct, cur, lastTime, 0, 50, 0, 0, true, sessionTime);

    private static void Drive(LapRecorder rec, int lap, double t0, double lapTime, double lastTime)
    {
        for (var pct = 0.0; pct < 1 - 1e-9; pct += 0.005)
            rec.OnSnapshot(Snap(lap, pct, pct * lapTime, t0 + pct * lapTime, lastTime));
    }

    private static (LapRecorder Rec, LapDatabaseService Db, List<LapListItem> Saved) Setup(TempDb tmp, SessionSummary? s = null)
    {
        var db = new LapDatabaseService(tmp.Path);
        var rec = new LapRecorder(db);
        var saved = new List<LapListItem>();
        rec.LapSaved += saved.Add;
        rec.OnSessionInfo(s ?? new SessionSummary("Spa", "GT3"));
        return (rec, db, saved);
    }

    [Fact]
    public void LateLapLastTime_IsNotMistakenForPreviousLap()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        Drive(rec, 1, 1000, 90, 80);  // önceki tur 80 sn idi
        for (var i = 0; i < 30; i++)  // 1,5 sn gecikmeyle 90'a güncellenir
            rec.OnSnapshot(Snap(2, i * 0.0005, i * 0.1, 1090 + i * 0.1, i * 0.1 < 1.5 ? 80 : 90));

        var lap = Assert.Single(saved);
        Assert.Equal(90, lap.LapTimeSeconds);
    }

    [Fact]
    public void NoLapLastTimeUpdate_UsesOwnMeasurementAfter3Seconds()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        Drive(rec, 1, 1000, 90, 80);
        for (var i = 0; i < 20; i++)
            rec.OnSnapshot(Snap(2, i * 0.0005, i * 0.1, 1090 + i * 0.1, 80));
        Assert.Empty(saved); // henüz 3 sn dolmadı
        for (var i = 20; i < 40; i++)
            rec.OnSnapshot(Snap(2, i * 0.0005, i * 0.1, 1090 + i * 0.1, 80));

        var lap = Assert.Single(saved);
        Assert.Equal(90, lap.LapTimeSeconds, 0);
    }

    [Fact]
    public void ReplayFrames_AreIgnored()
    {
        using var tmp = new TempDb();
        var (rec, _, saved) = Setup(tmp);

        for (var pct = 0.0; pct < 1; pct += 0.005)
            rec.OnSnapshot(Snap(1, pct, pct * 90, pct * 90) with { IsReplayPlaying = true });
        rec.OnSnapshot(Snap(2, 0.001, 0.1, 90.1, 90) with { IsReplayPlaying = true });

        Assert.Empty(saved);
    }

    [Fact]
    public void NewDbSession_PerSubSessionAndSessionNum()
    {
        using var tmp = new TempDb();
        var (rec, db, _) = Setup(tmp, new SessionSummary("Spa", "GT3") { SubSessionId = 1, SessionNum = 0, SessionType = "Practice" });
        rec.OnSessionInfo(new SessionSummary("Spa", "GT3") { SubSessionId = 1, SessionNum = 0, SessionType = "Practice" });
        Assert.Single(db.GetSessions());

        rec.OnSessionInfo(new SessionSummary("Spa", "GT3") { SubSessionId = 1, SessionNum = 1, SessionType = "Race" });
        rec.OnSessionInfo(new SessionSummary("Spa", "GT3") { SubSessionId = 2, SessionNum = 1, SessionType = "Race" });

        var sessions = db.GetSessions();
        Assert.Equal(3, sessions.Count);
        Assert.Equal(2, sessions[0].SubSessionId);
        Assert.Equal("Race", sessions[0].SessionType);
    }
}

public class SessionHistoryDbTests
{
    [Fact]
    public void OldSchema_GetsHistoryColumnsAndTable_Idempotently()
    {
        using var tmp = new TempDb();
        using (var c = new SqliteConnection($"Data Source={tmp.Path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Sessions (Id INTEGER PRIMARY KEY AUTOINCREMENT, TrackName TEXT NOT NULL, CarName TEXT NOT NULL, StartedAtUtc TEXT NOT NULL);
                CREATE TABLE Laps (Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, LapNumber INTEGER NOT NULL, LapTimeSeconds REAL NOT NULL, RecordedAtUtc TEXT NOT NULL);
                CREATE TABLE LapSamples (Id INTEGER PRIMARY KEY AUTOINCREMENT, LapId INTEGER NOT NULL, LapDistPct REAL NOT NULL, SpeedKph REAL NOT NULL, Throttle REAL NOT NULL, Brake REAL NOT NULL, Rpm REAL NOT NULL, Gear INTEGER NOT NULL, SteeringAngleDeg REAL NOT NULL);
                INSERT INTO Sessions VALUES (1,'Spa','GT3','2026-01-01T00:00:00Z');
                INSERT INTO Sessions VALUES (2,'Monza','GT3','2026-02-01T00:00:00Z');
                INSERT INTO Laps VALUES (1,1,1,92,'2026-01-01T00:00:00Z');
                INSERT INTO Laps VALUES (2,1,2,90,'2026-01-01T00:02:00Z');
                """;
            cmd.ExecuteNonQuery();
        }

        _ = new LapDatabaseService(tmp.Path);
        var db = new LapDatabaseService(tmp.Path); // ikinci açılış zararsız

        var sessions = db.GetSessions();
        Assert.Equal([2, 1], sessions.Select(s => s.SessionId).ToArray()); // yeniden eskiye
        var legacy = sessions[1];
        Assert.Equal(2, legacy.LapCount);
        Assert.Equal(2, legacy.ValidLapCount);
        Assert.Equal(90, legacy.BestLap);
        Assert.Equal("", legacy.SessionType);

        var laps = db.GetSessionLaps(1);
        Assert.Equal([1, 2], laps.Select(l => l.LapNumber).ToArray());
        Assert.All(laps, l => { Assert.True(l.IsValid); Assert.NotNull(l.LapId); });
        Assert.Equal(90, laps[1].LapTime);
        Assert.Equal(0, db.GetSession(2)!.LapCount);
        Assert.Null(db.GetSession(99));
    }

    [Fact]
    public void SessionLap_RoundTrips_WithNaNAsNull_AndMeta()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var id = db.CreateSession("Spa", "GT3", new SessionMeta { SessionType = "Race", SubSessionId = 5, SessionNum = 2, TrackLengthM = 7000 });

        db.SaveSessionLap(id, new LapRecord(1, 91.5)
        {
            IsValid = false, HasPit = true, UnderYellow = true, Incidents = 2, OffTracks = 1,
            FuelUsedL = double.NaN, FuelLeftL = 30.25, Position = 4, ClassPosition = 2,
            Sectors = [30.1, 31.2, 30.2], MaxSpeedKph = 250.5, CoastSeconds = 1.5, FullThrottlePct = 0.6, BrakingPct = 0.1,
            TrackTempC = 35, AirTempC = 25, SessionTime = 1234.5, LapId = null,
        });
        db.SaveSessionLap(id, new LapRecord(2, 90.0) { Sectors = [] });
        db.UpdateSessionMeta(id, new SessionMeta
        {
            SessionType = "Race", SubSessionId = 5, SessionNum = 2, StartPosition = 6, FinishPosition = 3,
            Incidents = 4, FieldSize = 20, Sof = 2500, TrackLengthM = 7000,
        });

        var laps = db.GetSessionLaps(id);
        var a = laps[0];
        Assert.False(a.IsValid); Assert.True(a.HasPit); Assert.True(a.UnderYellow);
        Assert.Equal(2, a.Incidents); Assert.Equal(1, a.OffTracks);
        Assert.True(double.IsNaN(a.FuelUsedL));
        Assert.Equal(30.25, a.FuelLeftL);
        Assert.Equal([30.1, 31.2, 30.2], a.Sectors.ToArray());
        Assert.Equal(1234.5, a.SessionTime);
        Assert.Null(a.LapId);
        Assert.Empty(laps[1].Sectors);

        var s = db.GetSession(id)!;
        Assert.Equal((6, 3, 4, 20, 2500), (s.StartPosition, s.FinishPosition, s.Incidents, s.FieldSize, s.Sof));
        Assert.Equal(2, s.LapCount);
        Assert.Equal(1, s.ValidLapCount);
        Assert.Equal(90.0, s.BestLap);
        Assert.True(s.IsRace);
    }

    [Fact]
    public void DeleteLap_UnlinksSessionLap_AndGetLapsForSessionListsSampledLaps()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var sid = db.CreateSession("Spa", "GT3", new SessionMeta());
        var samples = Enumerable.Range(0, 20).Select(i => new LapSamplePoint(i / 19.0, 100, 1, 0, 5000, 3, 0, i * 4.0)).ToList();
        var lapId = db.SaveLap(sid, 1, 90, samples);
        db.SaveSessionLap(sid, new LapRecord(1, 90) { LapId = lapId });

        Assert.Single(db.GetLapsForSession(sid));
        Assert.Equal(lapId, db.GetSessionLaps(sid)[0].LapId);

        db.DeleteLap(lapId);

        Assert.Empty(db.GetLapsForSession(sid));
        Assert.Null(db.GetSessionLaps(sid)[0].LapId);
    }
}
