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
