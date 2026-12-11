using PitWall.Models;
using PitWall.Services;
using Xunit;

namespace PitWall.Tests;

public class SessionTrackerTests
{
    private const double Step = 0.005;

    private static TelemetrySnapshot Snap(int lap, double pct, double sessionTime, double lapLast = 0, double curTime = 0) =>
        new(100, 5000, 3, 0.5, 0, 0, 0, 0, 0, lap, pct, curTime, lapLast, 0, 50, 0, 0, true, sessionTime)
        {
            FuelLevelL = 50, PlayerPosition = 3, PlayerClassPosition = 3, Incidents = 0,
        };

    private static SessionSummary Summary(string type = "Practice", int sub = 1, int num = 0) =>
        new("Spa", "GT3") { SessionType = type, SubSessionId = sub, SessionNum = num, SectorStarts = [0, 0.25, 0.75] };

    /// <summary>Bir turu sürer (pct 0..~1). lastTimeAt: tur başından geçen süreye göre LapLastTime. Dönüş: turun bitiş zamanı.</summary>
    private static double DriveLap(SessionTracker t, int lap, double t0, double lapTime, Func<double, double> lastTimeAt,
        Func<TelemetrySnapshot, TelemetrySnapshot>? mod = null)
    {
        for (double pct = 0; pct < 1 - 1e-9; pct += Step)
        {
            var el = pct * lapTime;
            var s = Snap(lap, pct, t0 + el, lastTimeAt(el), el);
            t.OnSnapshot(mod?.Invoke(s) ?? s);
        }
        return t0 + lapTime;
    }

    private static SessionTracker Started(SessionSummary? summary = null, LapDatabaseService? db = null)
    {
        var t = new SessionTracker(db);
        t.OnSessionInfo(summary ?? Summary());
        return t;
    }

    /// <summary>Sonraki turun birkaç karesi (önceki turu kesinleştirmek için).</summary>
    private static void Tail(SessionTracker t, int lap, double t0, double lastTime, int frames = 5)
    {
        for (var i = 0; i < frames; i++)
            t.OnSnapshot(Snap(lap, i * Step, t0 + i * 0.1, lastTime, i * 0.1));
    }

    [Fact]
    public void Lap_IsDetected_WithSectorsAndOptimal()
    {
        var t = Started();
        var done = new List<LapRecord>();
        t.LapCompleted += done.Add;

        var e = DriveLap(t, 1, 1000, 100, _ => 0);
        e = DriveLap(t, 2, e, 99, el => el < 0.5 ? 100 : 100);   // tur 1 süresi başta zaten güncel
        Tail(t, 3, e, 99);

        Assert.Equal(2, t.Laps.Count);
        Assert.Equal(100, t.Laps[0].LapTime, 6);
        Assert.Equal([25.0, 50.0, 25.0], t.Laps[0].Sectors.Select(x => Math.Round(x, 1)).ToArray());
        Assert.Equal(99, t.Laps[1].LapTime, 6);
        Assert.Equal(2, done.Count);
        Assert.Equal(99, t.BestLap, 6);
        Assert.Equal(3, t.BestSectors.Count);
        Assert.Equal(t.BestSectors.Sum(), t.OptimalLap, 6);
    }

    [Fact]
    public void OptimalLap_IsSumOfBestSectors()
    {
        var t = Started(Summary() with { SectorStarts = [0, 0.5] });
        var e = DriveLap(t, 1, 0, 100, _ => 0, null);                // 50 / 50
        e = DriveLap(t, 2, e, 100, _ => 100);
        // Tur 3: ilk yarı hızlı (40), ikinci yarı yavaş (70) ⇒ süre 110 ile geçerli ama sektör ayrı
        for (double pct = 0; pct < 1 - 1e-9; pct += Step)
        {
            var el = pct < 0.5 ? pct / 0.5 * 40 : 40 + (pct - 0.5) / 0.5 * 70;
            t.OnSnapshot(Snap(3, pct, e + el, 100, el));
        }
        Tail(t, 4, e + 110, 110);

        Assert.Equal(3, t.Laps.Count);
        Assert.Equal(40, t.BestSectors[0], 1);
        Assert.Equal(50, t.BestSectors[1], 1);
        Assert.Equal(90, t.OptimalLap, 1);
    }

    [Fact]
    public void OptimalLap_IsNaN_WithoutValidLaps()
    {
        var t = Started();
        Assert.True(double.IsNaN(t.OptimalLap));
        Assert.Equal(0, t.BestLap);
    }

    [Fact]
    public void LapTime_UsesDelayedLapLastTime()
    {
        var t = Started();
        // Tur 1: bitiş zamanı 1100; LapLastTime 1,5 sn sonra 100,0 olur (önceden 88,0 = eski tur).
        var e = DriveLap(t, 1, 1000, 100, _ => 88);
        var done = new List<LapRecord>();
        t.LapCompleted += done.Add;
        for (var i = 0; i < 30; i++)
        {
            var el = i * 0.1;
            t.OnSnapshot(Snap(2, i * 0.0005, e + el, el < 1.5 ? 88 : 100, el));
        }

        var lap = Assert.Single(done);
        Assert.Equal(100, lap.LapTime, 6);
    }

    [Fact]
    public void LapTime_FallsBackToOwnMeasurement_After3Seconds()
    {
        var t = Started();
        var e = DriveLap(t, 1, 1000, 100, _ => 0);
        var done = new List<LapRecord>();
        t.LapCompleted += done.Add;
        for (var i = 0; i < 40; i++)
        {
            var el = i * 0.1;
            t.OnSnapshot(Snap(2, i * 0.0005, e + el, 0, el));
        }

        var lap = Assert.Single(done);
        Assert.Equal(100, lap.LapTime, 0);
        Assert.True(lap.SessionTime >= 1099);
    }

    [Fact]
    public void CleanLap_IsValid_WithFuelAndTelemetryStats()
    {
        var t = Started();
        var e = DriveLap(t, 1, 0, 100, _ => 0, s => s with { FuelLevelL = 50 - 2 * s.LapDistPct });
        Tail(t, 2, e, 100);

        var lap = Assert.Single(t.Laps);
        Assert.True(lap.IsValid);
        Assert.False(lap.HasPit);
        Assert.Equal(2, lap.FuelUsedL, 1);
        Assert.Equal(48, lap.FuelLeftL, 1);
        Assert.Equal(100, lap.MaxSpeedKph, 6);
        Assert.Equal(3, lap.Position);
    }

    [Fact]
    public void OffTrack_MakesLapInvalid_AndCounts()
    {
        var t = Started();
        var e = DriveLap(t, 1, 0, 100, _ => 0,
            s => s.LapDistPct is >= 0.4 and < 0.45 ? s with { PlayerTrackSurface = 0 } : s);
        Tail(t, 2, e, 100);

        var lap = Assert.Single(t.Laps);
        Assert.False(lap.IsValid);
        Assert.Equal(1, lap.OffTracks);
        Assert.Equal(0, t.BestLap);
    }

    [Fact]
    public void IncidentIncrease_MakesLapInvalid()
    {
        var t = Started();
        var e = DriveLap(t, 1, 0, 100, _ => 0, s => s.LapDistPct > 0.5 ? s with { Incidents = 2 } : s);
        Tail(t, 2, e, 100);

        var lap = Assert.Single(t.Laps);
        Assert.False(lap.IsValid);
        Assert.Equal(2, lap.Incidents);
    }

    [Fact]
    public void PitRoad_MakesLapInvalid_AndMarksPit()
    {
        var t = Started();
        var e = DriveLap(t, 1, 0, 100, _ => 0, s => s.LapDistPct > 0.9 ? s with { OnPitRoad = true } : s);
        Tail(t, 2, e, 100);

        var lap = Assert.Single(t.Laps);
        Assert.False(lap.IsValid);
        Assert.True(lap.HasPit);
    }

    [Fact]
    public void YellowFlag_IsMarked_ButLapStaysValid()
    {
        var t = Started();
        var e = DriveLap(t, 1, 0, 100, _ => 0, s => s with { SessionFlags = FlagBits.Yellow });
        Tail(t, 2, e, 100);

        var lap = Assert.Single(t.Laps);
        Assert.True(lap.UnderYellow);
        Assert.True(lap.IsValid);
    }

    [Fact]
    public void BigPctJump_MakesLapInvalid()
    {
        var t = Started();
        var e = 0.0;
        for (double pct = 0; pct < 1 - 1e-9; pct += Step)
        {
            if (pct is > 0.4 and < 0.6) continue; // ışınlanma
            t.OnSnapshot(Snap(1, pct, pct * 100, 0, pct * 100));
        }
        e = 100;
        Tail(t, 2, e, 100);

        Assert.False(Assert.Single(t.Laps).IsValid);
    }

    [Fact]
    public void StartPosition_InRace_IsTakenAtGreen()
    {
        var t = Started(Summary("Race"));
        t.OnSnapshot(Snap(1, 0.9, 1) with { SessionState = 3, PlayerPosition = 5 });
        Assert.Equal(0, t.StartPosition);
        t.OnSnapshot(Snap(1, 0.95, 2) with { SessionState = 4, PlayerPosition = 6 });
        t.OnSnapshot(Snap(1, 0.99, 3) with { SessionState = 4, PlayerPosition = 2 });
        Assert.Equal(6, t.StartPosition);
    }

    [Fact]
    public void StartPosition_InPractice_IsFirstNonZero()
    {
        var t = Started();
        t.OnSnapshot(Snap(1, 0.1, 1) with { PlayerPosition = 0 });
        t.OnSnapshot(Snap(1, 0.2, 2) with { PlayerPosition = 4 });
        t.OnSnapshot(Snap(1, 0.3, 3) with { PlayerPosition = 2 });
        Assert.Equal(4, t.StartPosition);
    }

    [Fact]
    public void Live_ReportsSectorProgress()
    {
        var t = Started();
        for (double pct = 0; pct <= 0.6; pct += Step)
            t.OnSnapshot(Snap(1, pct, 500 + pct * 100, 0, pct * 100) with { FuelLevelL = 49 });

        Assert.Equal(1, t.Live.Lap);
        Assert.Equal(1, t.Live.SectorIndex);
        Assert.Single(t.Live.CompletedSectors);
        Assert.Equal(25, t.Live.CompletedSectors[0], 0);
        Assert.InRange(t.Live.CurrentSectorElapsed, 34, 35.1);
        Assert.Equal(49, t.Live.FuelAtLapStartL, 6);
    }

    private static CarState Car(int idx, bool pit, int pos = 1, double lastLap = 0) =>
        new(idx, "1", "X", "GT3", 0, pos, pos, 1, 0.5, pit, true, false, lastLap, 0);

    [Fact]
    public void Cars_CountPitStops_IgnoringFirstExit_AndRecordDuration()
    {
        var t = Started(Summary("Race"));
        TelemetrySnapshot S(double time, int state, bool pit) =>
            Snap(1, 0.5, time) with { SessionState = state, Cars = [Car(7, pit, 3)] };

        t.OnSnapshot(S(1, 3, true));    // gridde pit yolunda
        t.OnSnapshot(S(2, 4, false));   // yarış başlangıcı çıkışı: sayılmaz
        t.OnSnapshot(S(100, 4, true));  // gerçek pit girişi
        t.OnSnapshot(S(125, 4, false)); // çıkış

        var c = t.Cars[7];
        Assert.Equal(1, c.PitStops);
        Assert.Equal(25, c.LastPitDuration, 6);
        Assert.False(c.InPit);
        Assert.Equal(3, c.StartPosition);
    }

    [Fact]
    public void Cars_RecentLaps_AppendOnChange_KeepLast10()
    {
        var t = Started();
        for (var i = 1; i <= 12; i++)
            t.OnSnapshot(Snap(1, 0.5, i) with { Cars = [Car(2, false, 1, 90 + i)] });
        t.OnSnapshot(Snap(1, 0.5, 20) with { Cars = [Car(2, false, 1, 102)] }); // aynı değer: eklenmez

        var c = t.Cars[2];
        Assert.Equal(10, c.RecentLaps.Count);
        Assert.Equal(93, c.RecentLaps[0]);
        Assert.Equal(102, c.RecentLaps[^1]);
        Assert.Equal(102, c.LastLap);
        Assert.Equal(93, c.BestLap, 6);
    }

    [Fact]
    public void NewSessionKey_ResetsEverything_AndRaisesSessionStarted()
    {
        var t = Started();
        var starts = 0;
        t.SessionStarted += _ => starts++;
        var e = DriveLap(t, 1, 0, 100, _ => 0);
        Tail(t, 2, e, 100);
        Assert.Single(t.Laps);

        t.OnSessionInfo(Summary());                 // aynı anahtar: sıfırlanmaz
        Assert.Single(t.Laps);
        Assert.Equal(0, starts);

        t.OnSessionInfo(Summary("Race", sub: 2));   // yeni alt oturum
        Assert.Equal(1, starts);
        Assert.Empty(t.Laps);
        Assert.Equal(0, t.BestLap);
        Assert.Empty(t.Cars);
        Assert.Equal(0, t.StartPosition);
        Assert.True(double.IsNaN(t.OptimalLap));

        t.OnSessionInfo(Summary("Race", sub: 2, num: 1)); // oturum no değişti
        Assert.Equal(2, starts);
    }

    [Fact]
    public void ReplayFrames_AreIgnored()
    {
        var t = Started();
        var e = DriveLap(t, 1, 0, 100, _ => 0, s => s with { IsReplayPlaying = true });
        Tail(t, 2, e, 100);
        Assert.Empty(t.Laps);
    }

    [Fact]
    public void Sof_MatchesFormula()
    {
        Assert.Equal(2000, SessionTracker.CalcSof([2000, 2000, 2000]));
        Assert.Equal(0, SessionTracker.CalcSof([]));
        Assert.Equal(0, SessionTracker.CalcSof([0, -1]));
        var sof = SessionTracker.CalcSof([1000, 3000]);
        Assert.InRange(sof, 1000, 3000);
        Assert.True(sof < 2000); // zayıf araçlar ortalamayı aşağı çeker
    }

    [Fact]
    public void WithDatabase_PersistsSessionLapsAndMeta_LinkingSampledLaps()
    {
        using var tmp = new TempDb();
        var db = new LapDatabaseService(tmp.Path);
        var summary = Summary("Race", sub: 77) with
        {
            TrackLengthM = 7000,
            Drivers = [new DriverInfo(0, "1", "A", "GT3", 0, true) { IRating = 2000 },
                       new DriverInfo(1, "2", "B", "GT3", 0, false) { IRating = 2000 }],
        };
        var t = Started(summary, db);
        var saved = new List<LapListItem>();
        t.LapSaved += saved.Add;

        // tur 1 temiz (örnekli), tur 2 pit (örneksiz)
        var e = DriveLap(t, 1, 0, 100, _ => 0);
        e = DriveLap(t, 2, e, 101, _ => 100, s => s.LapDistPct > 0.5 ? s with { OnPitRoad = true } : s);
        Tail(t, 3, e, 101);

        Assert.NotEqual(0, t.DbSessionId);
        var laps = db.GetSessionLaps(t.DbSessionId);
        Assert.Equal(2, laps.Count);
        Assert.NotNull(laps[0].LapId);
        Assert.Equal(saved.Single().LapId, laps[0].LapId);
        Assert.True(laps[0].IsValid);
        Assert.Equal(3, laps[0].Sectors.Count);
        Assert.Null(laps[1].LapId);
        Assert.False(laps[1].IsValid);

        var s = Assert.Single(db.GetSessions());
        Assert.Equal("Race", s.SessionType);
        Assert.Equal(77, s.SubSessionId);
        Assert.Equal(2, s.LapCount);
        Assert.Equal(1, s.ValidLapCount);
        Assert.Equal(100, s.BestLap, 6);
        Assert.Equal(2, s.FieldSize);
        Assert.Equal(2000, s.Sof);
        Assert.Equal(7000, s.TrackLengthM);
        Assert.Equal(3, s.FinishPosition);
        Assert.Single(db.GetLapsForSession(t.DbSessionId));
    }
}
